using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

public static class PrismGameRootStiffnessRegression
{
    static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidOperationException("Root stiffness regression: "+message);
    }
    static void CheckCurve(float4x4 actual,Func<float,float> expected)
    {
        for(int i=0;i<16;++i)
            Require(Mathf.Abs(actual[i/4][i%4]-expected(i/15f))<1e-6f,"curve sample "+i);
    }
    static void CheckRoots(int[] roots,float[] expected)
    {
        using var mesh=new VirtualMesh();
        mesh.localPositions.AddRange(new float3[roots.Length]);
        mesh.vertexRootIndices=new NativeArray<int>(roots,Allocator.Persistent);
        mesh.EnsureVertexRootDepths();
        for(int i=0;i<roots.Length;++i)
            Require(Mathf.Abs(mesh.vertexRootDepths[i]-expected[i])<1e-6f,"root ordinal "+i);
        // Repeated activation/prebuild upgrade must preserve the existing buffer.
        mesh.EnsureVertexRootDepths();
        Require(mesh.vertexRootDepths.Length==roots.Length,"repeat allocation");
        var bytes=mesh.vertexRootDepths.MC2ToRawBytes();
        using var roundTrip=MagicaCloth2.NativeArrayExtensions.MC2FromRawBytes<float>(bytes);
        for(int i=0;i<roots.Length;++i) Require(roundTrip[i]==mesh.vertexRootDepths[i],"serialized root depth");
    }
    static float SolveWeight(float weight)
    {
        using var attributes=new NativeArray<VertexAttribute>(new[]{VertexAttribute.Fixed,VertexAttribute.Move},Allocator.Temp);
        using var depths=new NativeArray<float>(new[]{0f,1f},Allocator.Temp);
        using var next=new NativeArray<float3>(new[]{float3.zero,new float3(2,0,0)},Allocator.Temp);
        using var basis=new NativeArray<float3>(new[]{float3.zero,new float3(1,0,0)},Allocator.Temp);
        using var velocity=new NativeArray<float3>(2,Allocator.Temp);
        using var friction=new NativeArray<float>(2,Allocator.Temp);
        using var indices=new NativeArray<uint>(new[]{0u,1u<<20},Allocator.Temp);
        using var links=new NativeArray<ushort>(new ushort[]{0},Allocator.Temp);
        using var lengths=new NativeArray<float>(new[]{1f},Allocator.Temp);
        var team=new TeamManager.TeamData {particleChunk=new DataChunk(0,2),proxyCommonChunk=new DataChunk(0,2),
            distanceStartChunk=new DataChunk(0,2),distanceDataChunk=new DataChunk(0,1),initScale=new float3(1),scaleRatio=1};
        var parameters=new ClothParameters {distanceConstraint=new DistanceConstraint.DistanceConstraintParams {
            restorationStiffness=1f,restorationStiffnessRootWeight=weight,velocityAttenuation=.3f}};
        var method=typeof(DistanceConstraint).GetMethod("SolverConstraint",BindingFlags.Static|BindingFlags.NonPublic);
        method.Invoke(null,new object[]{new DataChunk(0,2),new float4(1),team,parameters,attributes,depths,next,basis,velocity,friction,indices,links,lengths,depths});
        return next[1].x;
    }
    public static void Validate()
    {
        Require(Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<DistanceConstraint.DistanceConstraintParams>()==132,"native parameter layout");
        Require(Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<ClothParameters>()==872,"compiled cloth parameter layout");
        var neutral=SolveWeight(1); var disabled=SolveWeight(0); var half=SolveWeight(.5f);
        Require(Mathf.Abs(disabled-2)<1e-6f && neutral<1.1f && Mathf.Abs(half-(neutral+disabled)*.5f)<1e-6f,"solver applies root weight");
        var data=new DistanceConstraint.SerializeData();
        var parameters=new DistanceConstraint.DistanceConstraintParams();
        data.stiffnessRootWeight=AnimationCurve.Linear(0,.2f,1,.8f);
        data.stiffness.useCurve=false;
        parameters.Convert(data,ClothProcess.ClothType.BoneCloth);
        CheckCurve(parameters.restorationStiffnessRootWeight,_=>1);
        data.stiffness.useCurve=true;
        parameters.Convert(data,ClothProcess.ClothType.BoneCloth);
        CheckCurve(parameters.restorationStiffnessRootWeight,t=>data.stiffnessRootWeight.Evaluate(t));
        var clone=data.Clone();
        Require(!ReferenceEquals(clone.stiffnessRootWeight,data.stiffnessRootWeight),"curve clone ownership");
        clone.stiffnessRootWeight.keys=AnimationCurve.Linear(0,0,1,0).keys;
        Require(data.stiffnessRootWeight.Evaluate(0)==.2f,"clone isolation");
        parameters.Convert(data,ClothProcess.ClothType.BoneSpring);
        CheckCurve(parameters.restorationStiffnessRootWeight,_=>1);
        CheckRoots(new[]{-1,0,0,-1,3,3},new[]{0f,0,0,1,1,1});
        CheckRoots(new[]{-1,0,-1,2,2,-1,5,-1,7,7},new[]{0f,0,1f/3,1f/3,1f/3,2f/3,2f/3,1,1,1});
        CheckRoots(new[]{-1,0,0},new[]{0f,0,0});
        // Compare against the actual game buffers, not an invented chain-depth rule.
        var path=Path.GetFullPath(Path.Combine(Application.dataPath,"../reverse_out/physics_solver_state_20261121_06.jsonl"));
        var gameBuffersChecked=File.Exists(path);
        if(gameBuffersChecked)
        {
            var ready=File.ReadLines(path).Select(JsonUtility.FromJson<PrismPhysicsSolverStateSeed.Ready>).Single(r=>r.type=="solver-ready");
            foreach(var reference in ready.reference)
            {
                byte[] Decode(PrismPhysicsSolverStateSeed.Blob b) => Enumerable.Range(0,b.hex.Length/2)
                    .Select(i=>byte.Parse(b.hex.Substring(i*2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture)).ToArray();
                var roots=Decode(reference.orientation.Single(b=>b.name=="vertexRootIndices"));
                var depths=Decode(reference.columns.Single(b=>b.name=="vertexRootDepths"));
                CheckRoots(Enumerable.Range(0,roots.Length/4).Select(i=>BitConverter.ToInt32(roots,i*4)).ToArray(),
                    Enumerable.Range(0,depths.Length/4).Select(i=>BitConverter.ToSingle(depths,i*4)).ToArray());
            }
        }
        Debug.Log($"[GameRootStiffnessRegression] PASS nativeLayout=132 curveGate=True rootOrdinals=True gameBuffers={gameBuffersChecked} serialization=True");
    }
}
