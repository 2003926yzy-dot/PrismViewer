using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEditor;
using UnityEngine;
using Arg=PrismDistanceKernelFixture.Argument;
using Call=PrismDistanceKernelFixture.Call;

public static class PrismColliderStepKernelFixture
{
    internal static object Allocate<T>(PrismPhysicsSolverStateSeed.Blob blob,int offset,int count) where T:unmanaged
    {
        var array=new NativeArray<T>(offset+count,Allocator.Persistent);
        if(blob!=null)
        {
            if(blob.stride!=UnsafeUtility.SizeOf<T>() || blob.count!=count) throw new InvalidDataException("Collider column shape");
            var bytes=array.Reinterpret<byte>(UnsafeUtility.SizeOf<T>());
            for(int i=0;i<blob.hex.Length/2;++i) bytes[offset*blob.stride+i]=byte.Parse(blob.hex.Substring(i*2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
        }
        return array;
    }
    internal static Arg Dump<T>(string name,object array) where T:unmanaged => PrismDistanceKernelFixture.ArrayArg(name,(NativeArray<T>)array);
    public static void Run()
    {
        try
        {
            var root=Path.GetFullPath(Path.Combine(Application.dataPath,"../reverse_out"));
            var output=Environment.GetCommandLineArgs().Single(a=>a.StartsWith("-prismKernelOut=",StringComparison.Ordinal)).Substring("-prismKernelOut=".Length);
            if(File.Exists(output)) throw new IOException("Refusing to overwrite fixture");
            var method=typeof(ColliderManager).GetMethod("SimulationStartStep",BindingFlags.Static|BindingFlags.NonPublic);
            var signature=method.GetParameters();
            var calls=new List<Call>();
            foreach(var file in new[]{"physics_solver_state_20261121_04.jsonl","physics_solver_state_20261121_06.jsonl"})
            {
                var frame=File.ReadLines(Path.Combine(root,file)).Select(JsonUtility.FromJson<PrismGamePhysicsMotionReplayObservation.Frame>).First(f=>f.type=="motion-frame");
                foreach(var captured in frame.solverBefore.teams)
                {
                    var owned=new List<IDisposable>();
                    try
                    {
                        var team=PrismDistanceKernelFixture.Read<TeamManager.TeamData>(captured.team);
                        var center=PrismDistanceKernelFixture.Read<InertiaConstraint.CenterData>(captured.center);
                        var call=new Call{name="colliderStep",address="0x183ad4a10",@case=file+"/"+captured.name,arguments=new Arg[signature.Length]};
                        var actual=new object[signature.Length]; actual[0]=team; actual[1]=center;
                        call.arguments[0]=PrismDistanceKernelFixture.RefArg("team",team);
                        call.arguments[1]=PrismDistanceKernelFixture.RefArg("center",center);
                        for(int i=2;i<signature.Length;++i)
                        {
                            var element=signature[i].ParameterType.GetElementType().GetGenericArguments()[0];
                            var blob=captured.colliders.SingleOrDefault(b=>b.name==signature[i].Name);
                            var array=typeof(PrismColliderStepKernelFixture).GetMethod(nameof(Allocate),BindingFlags.Static|BindingFlags.NonPublic).MakeGenericMethod(element)
                                .Invoke(null,new object[]{blob,team.colliderChunk.startIndex,team.colliderChunk.dataLength});
                            owned.Add((IDisposable)array); actual[i]=array;
                            call.arguments[i]=(Arg)typeof(PrismColliderStepKernelFixture).GetMethod(nameof(Dump),BindingFlags.Static|BindingFlags.NonPublic).MakeGenericMethod(element)
                                .Invoke(null,new object[]{signature[i].Name,array});
                        }
                        method.Invoke(null,actual);
                        for(int i=2;i<signature.Length;++i)
                        {
                            var element=signature[i].ParameterType.GetElementType().GetGenericArguments()[0];
                            var after=(Arg)typeof(PrismColliderStepKernelFixture).GetMethod(nameof(Dump),BindingFlags.Static|BindingFlags.NonPublic).MakeGenericMethod(element)
                                .Invoke(null,new object[]{signature[i].Name,actual[i]});
                            call.arguments[i].expectedHex=after.hex;
                        }
                        calls.Add(call);
                    }
                    finally { foreach(var array in owned) array.Dispose(); }
                }
            }
            File.WriteAllText(output,JsonUtility.ToJson(new PrismDistanceKernelFixture.Suite{calls=calls.ToArray()}));
            Debug.Log($"[ColliderStepKernelFixture] PASS cases={calls.Count} ownBuffersOnly=True");
            EditorApplication.Exit(0);
        }
        catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }
}
