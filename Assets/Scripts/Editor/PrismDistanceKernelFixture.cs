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

// Pure kernel fixture: no Play mode, character loading, desktop or game writes.
public static class PrismDistanceKernelFixture
{
    [Serializable] public class Argument
    {
        public string name,kind,value,hex,expectedHex;
        public int count,stride;
    }
    [Serializable] public class Call
    {
        public string name="distance",address="0x183abbce0",@case;
        public Argument[] arguments;
        public bool compareReturn;
        public float expectedReturn;
        public AngleTrace[] angleTrace;
    }
    [Serializable] public class AngleTrace { public int vertex,iteration; public float3 from,to; public float stiffness; }
    [Serializable] public class Suite { public Call[] calls; }
    static byte[] Decode(PrismPhysicsSolverStateSeed.Blob blob) => Enumerable.Range(0,blob.hex.Length/2)
        .Select(i=>byte.Parse(blob.hex.Substring(i*2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture)).ToArray();
    internal static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-","").ToLowerInvariant();
    internal static byte[] Bytes<T>(NativeArray<T> data) where T:unmanaged => data.Reinterpret<byte>(UnsafeUtility.SizeOf<T>()).ToArray();
    internal static T Read<T>(PrismPhysicsSolverStateSeed.Blob blob) where T:unmanaged
    {
        if(blob.stride!=UnsafeUtility.SizeOf<T>() || blob.count!=1) throw new InvalidDataException("Struct shape: "+typeof(T));
        using var bytes=new NativeArray<byte>(Decode(blob),Allocator.Temp);
        return bytes.Reinterpret<T>(1)[0];
    }
    static NativeArray<T> Column<T>(PrismPhysicsSolverStateSeed.Blob blob,int offset) where T:unmanaged
    {
        if(offset<0 || offset+blob.count>4096 || blob.stride!=UnsafeUtility.SizeOf<T>()) throw new InvalidDataException("Column shape: "+blob.name);
        var result=new NativeArray<T>(offset+blob.count,Allocator.Persistent);
        var bytes=result.Reinterpret<byte>(UnsafeUtility.SizeOf<T>()); var source=Decode(blob);
        for(int i=0;i<source.Length;++i) bytes[offset*blob.stride+i]=source[i];
        return result;
    }
    internal static Argument ArrayArg<T>(string name,NativeArray<T> array) where T:unmanaged => new Argument
    {name=name,kind="array",count=array.Length,stride=UnsafeUtility.SizeOf<T>(),hex=Hex(Bytes(array))};
    internal static Argument RefArg<T>(string name,T value) where T:unmanaged
    {
        using var array=new NativeArray<T>(new[]{value},Allocator.Temp);
        return new Argument{name=name,kind="ref",hex=Hex(Bytes(array))};
    }
    static void Layout<T>(PrismPhysicsSolverStateSeed.Schema schema) where T:unmanaged
    {
        foreach(var field in schema.fields.Where(f=>!f.@static))
        {
            var local=typeof(T).GetField(field.name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            if(local==null || UnsafeUtility.GetFieldOffset(local)!=field.offset-16)
                throw new InvalidDataException("Layout differs: "+typeof(T)+"/"+field.name);
        }
    }
    public static void Run()
    {
        try
        {
            var root=Path.GetFullPath(Path.Combine(Application.dataPath,"../reverse_out"));
            var output=Environment.GetCommandLineArgs().Single(a=>a.StartsWith("-prismKernelOut=",StringComparison.Ordinal)).Substring("-prismKernelOut=".Length);
            if(File.Exists(output)) throw new IOException("Refusing to overwrite kernel fixture");
            var schemas=File.ReadLines(Path.Combine(root,"physics_solver_schema_20261121_11.jsonl")).Select(JsonUtility.FromJson<PrismPhysicsSolverStateSeed.Schema>)
                .Where(s=>s.type=="solver-schema").ToDictionary(s=>s.name);
            Layout<ClothParameters>(schemas["MagicaCloth2.ClothParameters"]);
            Layout<TeamManager.TeamData>(schemas["MagicaCloth2.TeamManager.TeamData"]);
            var calls=new List<Call>();
            foreach(var file in new[]{"physics_solver_state_20261121_04.jsonl","physics_solver_state_20261121_06.jsonl"})
            {
                var rows=File.ReadAllLines(Path.Combine(root,file));
                var ready=rows.Select(JsonUtility.FromJson<PrismPhysicsSolverStateSeed.Ready>).Single(r=>r.type=="solver-ready");
                var frame=rows.Select(JsonUtility.FromJson<PrismGamePhysicsMotionReplayObservation.Frame>).First(f=>f.type=="motion-frame");
                foreach(var captured in frame.solverBefore.teams)
                {
                    var reference=ready.reference.Single(r=>r.id==captured.id);
                    var team=Read<TeamManager.TeamData>(captured.team);
                    var parameters=Read<ClothParameters>(captured.parameters);
                    var p=team.particleChunk.startIndex; var v=team.proxyCommonChunk.startIndex;
                    using var attributes=Column<VertexAttribute>(reference.columns.Single(b=>b.name=="attributes"),v);
                    using var depths=Column<float>(reference.columns.Single(b=>b.name=="vertexDepths"),v);
                    using var roots=Column<float>(reference.columns.Single(b=>b.name=="vertexRootDepths"),v);
                    using var next=Column<float3>(captured.particles.Single(b=>b.name=="nextPosArray"),p);
                    using var basis=Column<float3>(captured.particles.Single(b=>b.name=="basePosArray"),p);
                    using var velocity=Column<float3>(captured.particles.Single(b=>b.name=="velocityPosArray"),p);
                    using var friction=Column<float>(captured.particles.Single(b=>b.name=="frictionArray"),p);
                    using var indices=Column<uint>(reference.columns.Single(b=>b.name=="indexArray"),team.distanceStartChunk.startIndex);
                    using var links=Column<ushort>(reference.columns.Single(b=>b.name=="dataArray"),team.distanceDataChunk.startIndex);
                    using var lengths=Column<float>(reference.columns.Single(b=>b.name=="distanceArray"),team.distanceDataChunk.startIndex);
                    var power=new float4(.75f,.75f,.75f,Mathf.Pow(.75f,1.8f));
                    var chunk=new DataChunk(0,team.particleChunk.dataLength);
                    var call=new Call{@case=file+"/"+captured.name,arguments=new[]{
                        new Argument{name="chunk",kind="u64",value=((ulong)(uint)chunk.startIndex|((ulong)(uint)chunk.dataLength<<32)).ToString(CultureInfo.InvariantCulture)},
                        RefArg("simulationPower",power),RefArg("team",team),RefArg("parameters",parameters),
                        ArrayArg("attributes",attributes),ArrayArg("depths",depths),ArrayArg("nextPos",next),ArrayArg("basePos",basis),
                        ArrayArg("velocityPos",velocity),ArrayArg("friction",friction),ArrayArg("indices",indices),ArrayArg("links",links),
                        ArrayArg("restLengths",lengths),ArrayArg("rootDepths",roots)}};
                    typeof(DistanceConstraint).GetMethod("SolverConstraint",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,
                        new object[]{chunk,power,team,parameters,attributes,depths,next,basis,velocity,friction,indices,links,lengths,roots});
                    call.arguments[6].expectedHex=Hex(Bytes(next));
                    call.arguments[8].expectedHex=Hex(Bytes(velocity));
                    calls.Add(call);
                }
            }
            File.WriteAllText(output,JsonUtility.ToJson(new Suite{calls=calls.ToArray()}));
            Debug.Log($"[DistanceKernelFixture] PASS cases={calls.Count} layoutsVerified=True ownBuffersOnly=True output={output}");
            EditorApplication.Exit(0);
        }
        catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }
}
