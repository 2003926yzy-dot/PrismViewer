using System;
using System.Runtime.InteropServices;
using UnityEngine.Rendering;

// Explicitly opt-in Player diagnostics. The Viewer never loads or injects
// RenderDoc itself; the capture CLI starts this test Player under RenderDoc.
internal sealed class PrismRenderDocFrameProbe : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string export);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int GetApi(int version, out IntPtr table);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void SetPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void StartCapture(IntPtr device, IntPtr window);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate uint EndCapture(IntPtr device, IntPtr window);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate uint GetStatus();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void GetD3D11Device(IntPtr resource, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetD3D12Device(IntPtr resource, in Guid iid, out IntPtr device);

    static readonly Guid D3D12DeviceIid = new("189819f1-1db6-4b57-be54-1821339b85f7");

    readonly SetPath _setPath;
    readonly StartCapture _start;
    readonly EndCapture _end;
    readonly GetStatus _isCapturing;
    readonly GetStatus _count;
    IntPtr _device;

    internal PrismRenderDocFrameProbe(IntPtr targetTexture, GraphicsDeviceType backend)
    {
        var module = GetModuleHandleW("renderdoc.dll");
        var proc = module == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(module, "RENDERDOC_GetAPI");
        if (proc == IntPtr.Zero || Marshal.GetDelegateForFunctionPointer<GetApi>(proc)(10000, out var table) != 1)
            throw new InvalidOperationException("Launch this offscreen diagnostic under renderdoccmd capture");
        // RENDERDOC_API_1_0_0 layout in the installed public renderdoc_app.h.
        _setPath = Function<SetPath>(table, 11);
        _count = Function<GetStatus>(table, 13);
        _start = Function<StartCapture>(table, 19);
        _isCapturing = Function<GetStatus>(table, 20);
        _end = Function<EndCapture>(table, 21);
        if (targetTexture == IntPtr.Zero)
            throw new InvalidOperationException("The Viewer offscreen render target has no native texture");
        // A wildcard device yielded a capture without draws during the
        // video probe. Query the actual device from the resolved URP target.
        var vtable = Marshal.ReadIntPtr(targetTexture);
        switch (backend)
        {
            case GraphicsDeviceType.Direct3D11:
                // ID3D11DeviceChild::GetDevice follows the three IUnknown methods.
                Function<GetD3D11Device>(vtable, 3)(targetTexture, out _device);
                break;
            case GraphicsDeviceType.Direct3D12:
                // ID3D12DeviceChild::GetDevice follows IUnknown and ID3D12Object.
                var status = Function<GetD3D12Device>(vtable, 7)(targetTexture, in D3D12DeviceIid, out _device);
                Marshal.ThrowExceptionForHR(status);
                break;
            default:
                throw new NotSupportedException("The RenderDoc probe supports Direct3D 11 and 12, not " + backend);
        }
        if (_device == IntPtr.Zero)
            throw new InvalidOperationException("Cannot resolve " + backend + " device for the offscreen render target");
    }

    static T Function<T>(IntPtr table, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, index * IntPtr.Size));

    internal void Capture(string basePath, Action render)
    {
        _setPath(basePath);
        var previous = _count();
        _start(_device, IntPtr.Zero);
        if (_isCapturing() == 0)
            throw new InvalidOperationException("RenderDoc did not start an offscreen capture");
        uint result = 0;
        try { render(); }
        finally { result = _end(_device, IntPtr.Zero); }
        if (result != 1 || _count() != previous + 1)
            throw new InvalidOperationException("RenderDoc did not save the offscreen frame: " + basePath);
    }

    public void Dispose()
    {
        if (_device == IntPtr.Zero) return;
        Marshal.Release(_device);
        _device = IntPtr.Zero;
    }
}
