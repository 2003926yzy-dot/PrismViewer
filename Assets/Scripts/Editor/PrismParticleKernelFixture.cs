using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Arg=PrismDistanceKernelFixture.Argument;
using Blob=PrismPhysicsSolverStateSeed.Blob;
using Call=PrismDistanceKernelFixture.Call;

public static class PrismParticleKernelFixture
{
    const BindingFlags Flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static object Read(Type type,Blob blob) => typeof(PrismDistanceKernelFixture).GetMethod("Read",Flags).MakeGenericMethod(type).Invoke(null,new object[]{blob});
    static Arg Ref(string name,Type type,object value) => (Arg)typeof(PrismDistanceKernelFixture).GetMethod("RefArg",Flags).MakeGenericMethod(type).Invoke(null,new[]{(object)name,value});
    static Arg Dump(string name,Type element,object value) => (Arg)typeof(PrismColliderStepKernelFixture).GetMethod("Dump",Flags).MakeGenericMethod(element).Invoke(null,new[]{(object)name,value});
    static object Array(Type element,Blob blob,int offset,int count) => typeof(PrismColliderStepKernelFixture).GetMethod("Allocate",Flags).MakeGenericMethod(element).Invoke(null,new object[]{blob,offset,count});
    static Blob Packed<T>(string name,T[] data) where T:unmanaged
    {
        using var array=new Unity.Collections.NativeArray<T>(data,Unity.Collections.Allocator.Temp);
        var arg=PrismDistanceKernelFixture.ArrayArg(name,array);
        return new Blob{name=name,count=arg.count,stride=arg.stride,hex=arg.hex};
    }
    static float3[] RestorationReference(object[] actual,ParameterInfo[] signature,List<PrismDistanceKernelFixture.AngleTrace> trace)
    {
        T Get<T>(string name) => (T)actual[System.Array.FindIndex(signature,p=>p.Name==name)];
        var team=Get<TeamManager.TeamData>("tdata"); var param=Get<ClothParameters>("param");
        var next=Get<Unity.Collections.NativeArray<float3>>("nextPosArray").ToArray();
        var friction=Get<Unity.Collections.NativeArray<float>>("frictionArray");
        var basis=Get<Unity.Collections.NativeArray<float3>>("stepBasicPositionBuffer");
        var depths=Get<Unity.Collections.NativeArray<float>>("vertexDepths");
        var parents=Get<Unity.Collections.NativeArray<int>>("vertexParentIndices");
        var attributes=Get<Unity.Collections.NativeArray<VertexAttribute>>("attributes");
        var starts=Get<Unity.Collections.NativeArray<ushort>>("baseLineStartDataIndices");
        var counts=Get<Unity.Collections.NativeArray<ushort>>("baseLineDataCounts");
        var order=Get<Unity.Collections.NativeArray<ushort>>("baseLineData");
        float falloff=math.lerp(1-param.angleConstraint.restorationGravityFalloff,1,team.gravityDot);
        float power=Get<float4>("simulationPower").w;
        for(int b=0;b<starts.Length;++b)
        for(int k=0;k<3;++k)
        for(int j=0;j<counts[b];++j)
        {
            int vertex=order[starts[b]+j],v=team.proxyCommonChunk.startIndex+vertex,p=team.particleChunk.startIndex+vertex;
            if(!attributes[v].IsMove()) continue;
            int pv=team.proxyCommonChunk.startIndex+parents[v],pp=team.particleChunk.startIndex+parents[v];
            var target=basis[p]-basis[pp]; var current=next[p]-next[pp];
            if(math.length(target)<1e-8f || math.length(current)<1e-8f) throw new InvalidDataException("Degenerate restoration fixture");
            float stiffness=math.saturate(param.angleConstraint.restorationStiffness.MC2EvaluateCurveClamp01(depths[v])*power)*falloff;
            var from=current/math.length(current); var to=target/math.length(target);
            trace.Add(new PrismDistanceKernelFixture.AngleTrace{vertex=vertex,iteration=k,from=from,to=to,stiffness=stiffness});
            var restored=math.mul(MathUtility.FromToRotationWithoutNormalize(from,to,stiffness),current);
            float ratio=math.lerp(.1f,.5f,k/2f); var center=next[pp]+current*ratio;
            var child=(center+restored*(1-ratio)-next[p])*MathUtility.CalcInverseMass(friction[pp]);
            var parent=(center-restored*ratio-next[pp])*MathUtility.CalcInverseMass(friction[p]);
            next[p]+=child; if(attributes[pv].IsMove()) next[pp]+=parent;
        }
        return next;
    }
    public static void Run()
    {
        try
        {
            var root=Path.GetFullPath(Path.Combine(Application.dataPath,"../reverse_out"));
            var output=Environment.GetCommandLineArgs().Single(a=>a.StartsWith("-prismKernelOut=",StringComparison.Ordinal)).Substring("-prismKernelOut=".Length);
            if(File.Exists(output)) throw new IOException("Refusing to overwrite fixture");
            var rows=File.ReadAllLines(Path.Combine(root,"physics_solver_state_20261121_06.jsonl"));
            var ready=rows.Select(JsonUtility.FromJson<PrismPhysicsSolverStateSeed.Ready>).Single(r=>r.type=="solver-ready");
            var frame=rows.Select(JsonUtility.FromJson<PrismGamePhysicsMotionReplayObservation.Frame>).First(f=>f.type=="motion-frame");
            var calls=new List<Call>();
            foreach(var kernel in new[]{"angle","particles","particlePost"})
            foreach(var angleMode in kernel=="angle"?new[]{"both","limitOnly","restorationOnly"}:new[]{"both"})
            foreach(var captured in frame.solverBefore.teams)
            {
                var owned=new List<IDisposable>();
                try
                {
                    var reference=ready.reference.Single(r=>r.id==captured.id);
                    var team=PrismDistanceKernelFixture.Read<TeamManager.TeamData>(captured.team);
                    var parameters=PrismDistanceKernelFixture.Read<ClothParameters>(captured.parameters);
                    if(angleMode=="limitOnly") parameters.angleConstraint.useAngleRestoration=false;
                    if(angleMode=="restorationOnly") parameters.angleConstraint.useAngleLimit=false;
                    var wind=PrismDistanceKernelFixture.Read<TeamWindData>(captured.wind);
                    if(wind.ZoneCount!=0) throw new InvalidDataException("Wind-zone data was not captured");
                    var blobMap=reference.columns.Concat(reference.orientation.Cast<Blob>()).Concat(captured.particles).Concat(captured.mesh).ToDictionary(b=>b.name);
                    var parentBytes=reference.orientation.Single(b=>b.name=="vertexParentIndices").hex;
                    var parents=Enumerable.Range(0,parentBytes.Length/8).Select(i=>BitConverter.ToInt32(Enumerable.Range(0,4)
                        .Select(j=>byte.Parse(parentBytes.Substring(i*8+j*2,2),NumberStyles.HexNumber)).ToArray(),0)).ToArray();
                    var attr=reference.columns.Single(b=>b.name=="attributes");
                    var moving=Enumerable.Range(0,attr.count).Select(i=>(byte.Parse(attr.hex.Substring(i*2,2),NumberStyles.HexNumber)&VertexAttribute.Flag_Move)!=0).ToArray();
                    var starts=new List<ushort>(); var counts=new List<ushort>(); var order=new List<ushort>();
                    for(int i=0;i<parents.Length;++i)
                    {
                        if(moving[i] || !Enumerable.Range(0,parents.Length).Any(j=>parents[j]==i && moving[j])) continue;
                        starts.Add((ushort)order.Count); var pending=new Stack<int>(); pending.Push(i);
                        while(pending.Count>0)
                        {
                            var next=pending.Pop(); order.Add((ushort)next);
                            for(int j=parents.Length-1;j>=0;--j) if(parents[j]==next && moving[j]) pending.Push(j);
                        }
                        counts.Add((ushort)(order.Count-starts[^1]));
                    }
                    team.baseLineChunk=new DataChunk(0,starts.Count); team.baseLineDataChunk=new DataChunk(0,order.Count);
                    blobMap["baseLineStartDataIndices"]=Packed("baseLineStartDataIndices",starts.ToArray());
                    blobMap["baseLineDataCounts"]=Packed("baseLineDataCounts",counts.ToArray());
                    blobMap["baseLineData"]=Packed("baseLineData",order.ToArray());
                    blobMap["depthArray"]=blobMap["vertexDepths"];
                    blobMap["stepBasicPositionBuffer"]=blobMap["basePosArray"];
                    blobMap["stepBasicRotationBuffer"]=blobMap["baseRotArray"];
                    var declaring=kernel=="angle"?typeof(AngleConstraint):typeof(SimulationManager);
                    var method=declaring.GetMethod(kernel=="angle"?"SolverConstraint":kernel=="particles"?"SimulationStepUpdateParticles":"SimulationStepPostTeam",Flags);
                    var signature=method.GetParameters(); var actual=new object[signature.Length];
                    var call=new Call{name=kernel,address=kernel=="angle"?"0x183aa1b50":kernel=="particles"?"0x183aedc70":"0x183aecb00",
                        @case=captured.name+"/sameCapturedInput/"+angleMode,arguments=new Arg[signature.Length]};
                    for(int i=0;i<signature.Length;++i)
                    {
                        var parameter=signature[i]; var type=parameter.ParameterType.IsByRef?parameter.ParameterType.GetElementType():parameter.ParameterType;
                        var name=parameter.Name;
                        if(type.IsGenericType && type.GetGenericTypeDefinition()==typeof(Unity.Collections.NativeArray<>))
                        {
                            var element=type.GetGenericArguments()[0]; blobMap.TryGetValue(name,out var blob);
                            if(blob==null && !new[]{"windDataArray","tempVectorBufferA","tempVectorBufferB","tempCountBuffer","tempFloatBufferA",
                                "lengthBufferArray","localPosBufferArray","localRotBufferArray","rotationBufferArray","restorationVectorBufferArray"}.Contains(name))
                                throw new InvalidDataException("Missing captured column: "+name);
                            var common=new[]{"attributes","depthArray","vertexDepths","vertexParentIndices","vertexRootIndices","vertexLocalPositions","vertexLocalRotations","positions","rotations"}.Contains(name);
                            var baseline=name.StartsWith("baseLine",StringComparison.Ordinal);
                            var offset=baseline?0:common?team.proxyCommonChunk.startIndex:team.particleChunk.startIndex;
                            var count=baseline?blob.count:team.particleChunk.dataLength;
                            if(name=="windDataArray") {offset=0;count=1;}
                            actual[i]=Array(element,blob,offset,count); owned.Add((IDisposable)actual[i]);
                            call.arguments[i]=Dump(name,element,actual[i]);
                        }
                        else if(type==typeof(DataChunk))
                        {
                            var chunk=new DataChunk(0,kernel=="angle"?starts.Count:team.particleChunk.dataLength); actual[i]=chunk;
                            call.arguments[i]=new Arg{name=name,kind="u64",value=((ulong)(uint)chunk.dataLength<<32).ToString(CultureInfo.InvariantCulture)};
                        }
                        else if(type==typeof(float))
                        {
                            actual[i]=1f/120; call.arguments[i]=new Arg{name=name,kind="float",value=((float)actual[i]).ToString("R",CultureInfo.InvariantCulture)};
                        }
                        else if(type==typeof(int)) {actual[i]=captured.id;call.arguments[i]=new Arg{name=name,kind="u64",value=captured.id.ToString()};}
                        else
                        {
                            actual[i]=type==typeof(TeamManager.TeamData)?team:type==typeof(ClothParameters)?parameters:
                                type==typeof(float4)?new float4(.75f,.75f,.75f,Mathf.Pow(.75f,1.8f)):
                                Read(type,name=="cdata"?captured.center:captured.wind);
                            call.arguments[i]=Ref(name,type,actual[i]);
                        }
                    }
                    float3[] referenceNext=null;
                    if(kernel=="angle" && angleMode=="restorationOnly")
                    {
                        var trace=new List<PrismDistanceKernelFixture.AngleTrace>();
                        referenceNext=RestorationReference(actual,signature,trace); call.angleTrace=trace.ToArray();
                    }
                    method.Invoke(null,actual);
                    if(referenceNext!=null)
                    {
                        var computed=(Unity.Collections.NativeArray<float3>)actual[System.Array.FindIndex(signature,p=>p.Name=="nextPosArray")];
                        for(int i=0;i<computed.Length;++i) if(math.cmax(math.abs(computed[i]-referenceNext[i]))>1e-7f)
                            throw new InvalidDataException("Managed restoration reference mismatch");
                    }
                    for(int i=0;i<signature.Length;++i)
                    {
                        var type=actual[i].GetType();
                        if(type.IsGenericType && type.GetGenericTypeDefinition()==typeof(Unity.Collections.NativeArray<>))
                            call.arguments[i].expectedHex=Dump(signature[i].Name,type.GetGenericArguments()[0],actual[i]).hex;
                    }
                    calls.Add(call);
                }
                finally { foreach(var array in owned) array.Dispose(); }
            }
            File.WriteAllText(output,JsonUtility.ToJson(new PrismDistanceKernelFixture.Suite{calls=calls.ToArray()}));
            Debug.Log($"[ParticleKernelFixture] PASS cases={calls.Count} ownBuffersOnly=True");
            EditorApplication.Exit(0);
        }
        catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }
}
