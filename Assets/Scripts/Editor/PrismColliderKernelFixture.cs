using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Arg=PrismDistanceKernelFixture.Argument;
using Call=PrismDistanceKernelFixture.Call;

public static class PrismColliderKernelFixture
{
    struct Work
    {
        public AABB aabb;
        public float2 radius;
        public float3x2 oldPos,nextPos;
        public quaternion inverseOldRot,rot;
    }
    static object Box<T>(byte[] raw) where T:unmanaged
    {
        if(raw.Length!=UnsafeUtility.SizeOf<T>()) throw new InvalidDataException("Collider work size differs");
        using var bytes=new NativeArray<byte>(raw,Allocator.Temp);
        return bytes.Reinterpret<T>(1)[0];
    }
    static string Raw<T>(T value) where T:unmanaged => PrismDistanceKernelFixture.RefArg("",value).hex;
    static Arg Ref<T>(string name,T value) where T:unmanaged => PrismDistanceKernelFixture.RefArg(name,value);
    static Arg Float(string name,float value) => new Arg{name=name,kind="float",value=value.ToString("R",CultureInfo.InvariantCulture)};
    public static void Run()
    {
        try
        {
            var output=Environment.GetCommandLineArgs().Single(a=>a.StartsWith("-prismKernelOut=",StringComparison.Ordinal)).Substring("-prismKernelOut=".Length);
            if(File.Exists(output)) throw new IOException("Refusing to overwrite fixture");
            var nativeWork=typeof(ColliderManager).GetNestedType("WorkData",BindingFlags.NonPublic);
            foreach(var field in typeof(Work).GetFields(BindingFlags.Public|BindingFlags.Instance))
                if(UnsafeUtility.GetFieldOffset(field)!=UnsafeUtility.GetFieldOffset(nativeWork.GetField(field.Name)))
                    throw new InvalidDataException("Collider field layout: "+field.Name);
            var calls=new List<Call>();
            foreach(var moving in new[]{false,true})
            foreach(var shape in new[]{"capsule","sphere"})
            foreach(var initial in new[]{new float3(.03f,0,.02f),new float3(.15f,.04f,.01f),new float3(.015f,.15f,.02f)})
            {
                var offset=moving?new float3(.02f,.01f,-.01f):float3.zero;
                var work=new Work{aabb=new AABB(new float3(-1),new float3(1)),radius=new float2(.06f,.04f),
                    oldPos=new float3x2(new float3(0,-.12f,0),new float3(0,.12f,0)),
                    nextPos=new float3x2(new float3(0,-.12f,0)+offset,new float3(0,.12f,0)+offset),
                    inverseOldRot=quaternion.identity,rot=moving?quaternion.RotateY(.26f):quaternion.identity};
                var radius=.01f;
                var bounds=new AABB(initial-new float3(radius*2),initial+new float3(radius*2));
                var workArg=Ref("work",work);
                var raw=Enumerable.Range(0,workArg.hex.Length/2).Select(i=>byte.Parse(workArg.hex.Substring(i*2,2),NumberStyles.HexNumber)).ToArray();
                var boxed=typeof(PrismColliderKernelFixture).GetMethod(nameof(Box),BindingFlags.Static|BindingFlags.NonPublic)
                    .MakeGenericMethod(nativeWork).Invoke(null,new object[]{raw});
                var call=new Call{name=shape,address=shape=="capsule"?"0x183aadb90":"0x183aae210",@case=shape+"/moving="+moving+"/"+initial,compareReturn=true};
                object[] actual;
                if(shape=="capsule")
                {
                    call.arguments=new[]{Ref("nextPos",initial),Float("radius",radius),Ref("aabb",bounds),workArg,Ref("normal",float3.zero)};
                    actual=new object[]{initial,radius,bounds,boxed,float3.zero};
                }
                else
                {
                    call.arguments=new[]{Ref("nextPos",initial),Ref("basePos",initial),Float("radius",radius),Ref("aabb",bounds),workArg,
                        new Arg{name="isSpring",kind="u64",value="0"},Float("maxLength",-1),Ref("normal",float3.zero)};
                    actual=new object[]{initial,initial,radius,bounds,boxed,false,-1f,float3.zero};
                }
                call.expectedReturn=(float)typeof(ColliderCollisionConstraint).GetMethod(shape=="capsule"?"PointCapsuleColliderDetection":"PointSphereColliderDetection",
                    BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,actual);
                call.arguments[0].expectedHex=Raw((float3)actual[0]);
                call.arguments[^1].expectedHex=Raw((float3)actual[^1]);
                calls.Add(call);
            }
            File.WriteAllText(output,JsonUtility.ToJson(new PrismDistanceKernelFixture.Suite{calls=calls.ToArray()}));
            Debug.Log($"[ColliderKernelFixture] PASS cases={calls.Count} workLayout={UnsafeUtility.SizeOf<Work>()} ownBuffersOnly=True");
            EditorApplication.Exit(0);
        }
        catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }
}
