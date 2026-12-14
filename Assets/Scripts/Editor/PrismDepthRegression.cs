using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismDepthRegression
{
    public static void VerifyAndBuild()
    {
        try
        {
            Run();
            PrismNativeLightingRegression.Run();
            PrismViewerPlayerBuilder.BuildWindowsPlayerBatch();
        }
        catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
    }

    public static void ProbeBatch()
    {
        try { Run(); EditorApplication.Exit(0); }
        catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
    }

    public static void Run()
    {
        var cameraObject = new GameObject("depth_probe");
        var rt = new RenderTexture(64,64,24,RenderTextureFormat.ARGB32);
        var texture = new Texture2D(64,64,TextureFormat.RGBA32,false);
        var mesh = new Mesh();
        var near = new Material(Shader.Find("Hidden/PrismDepthProbe"));
        var far = new Material(near);
        var cmd = new CommandBuffer();
        try
        {
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.nearClipPlane = .1f; camera.farClipPlane = 100;
            mesh.vertices = new[] { new Vector3(-1,-1,0),new Vector3(-1,1,0),new Vector3(1,1,0),new Vector3(1,-1,0) };
            mesh.triangles = new[] {0,1,2,0,2,3};
            near.color = Color.red; far.color = Color.blue;
            rt.Create();
            var type = typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass",BindingFlags.NonPublic);
            var projection = type.GetMethod("GetForceDrawProjection",BindingFlags.Static|BindingFlags.NonPublic);
            foreach (var gpu in new[] {true,false})
            foreach (var nearFirst in new[] {true,false})
            {
                cmd.Clear(); cmd.SetRenderTarget(rt); cmd.ClearRenderTarget(true,true,Color.black);
                cmd.SetViewProjectionMatrices(camera.worldToCameraMatrix, gpu ? GL.GetGPUProjectionMatrix(camera.projectionMatrix,false) : (Matrix4x4)projection.Invoke(null,new object[] {camera}));
                if (nearFirst) cmd.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0,0,2)), near);
                cmd.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0,0,4)), far);
                if (!nearFirst) cmd.DrawMesh(mesh, Matrix4x4.Translate(new Vector3(0,0,2)), near);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active=rt;
                texture.ReadPixels(new Rect(0,0,64,64),0,0); texture.Apply();
                var pixel = texture.GetPixel(32,32);
                Debug.Log($"[DepthRegression] preConvertGPU={gpu} nearFirst={nearFirst} reversedZ={SystemInfo.usesReversedZBuffer} center={pixel} expected=red");
                if (!gpu && (pixel.r < .9f || pixel.b > .1f)) throw new Exception("Production projection failed near-surface occlusion");
            }
        }
        finally { RenderTexture.active=null; cmd.Release(); rt.Release(); UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(texture); UnityEngine.Object.DestroyImmediate(mesh); UnityEngine.Object.DestroyImmediate(near); UnityEngine.Object.DestroyImmediate(far); UnityEngine.Object.DestroyImmediate(cameraObject); }
    }
}
