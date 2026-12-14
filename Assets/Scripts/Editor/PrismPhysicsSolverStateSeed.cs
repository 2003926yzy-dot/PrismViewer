using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

// Offline diagnostic only. Writes exclusively to the hidden Editor fixture,
// never the game or shipped Player. Refuses unknown topology/parameter changes.
public sealed class PrismPhysicsSolverStateSeed
{
    [Serializable] public class Blob { public string name,type,hex; public int stride,count; }
    [Serializable] public class TeamSnapshot { public int id; public string name; public Blob team,center,wind,parameters; public Blob[] particles,colliders,mesh; }
    [Serializable] public class Snapshot { public TeamSnapshot[] teams; }
    [Serializable] public class Chunk { public int start,count; }
    [Serializable] public class Indices { public int x,y; }
    [Serializable] public class Binding { public string name,type; public Indices indices; }
    [Serializable] public class TeamSetup { public int id; public string name; public Chunk particles,colliders; public Binding[] bindings; }
    [Serializable] public class OrientationBlob : Blob { public string chunk; }
    [Serializable] public class Reference { public int id; public Blob[] columns; public OrientationBlob[] orientation; }
    [Serializable] public class Ready { public string type; public TeamSetup[] teams; public Reference[] reference; }
    [Serializable] public class FieldRow { public string name,type; public int offset; public bool @static; }
    [Serializable] public class Schema { public string type,name; public FieldRow[] fields; }
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    readonly Dictionary<string,Schema> schemas;
    readonly Ready ready;
    readonly Dictionary<string,int> teams=new();
    readonly Dictionary<string,int[]> colliderMaps=new();
    sealed class Metric { public int count; public double squared; public float max; }
    readonly Dictionary<string,Metric> metrics=new();
    public readonly bool EachFrame;
    public bool IsSelected(string name) => teams.ContainsKey(name);

    public PrismPhysicsSolverStateSeed(string capture,string schemaFile,MagicaCloth[] cloths,bool eachFrame)
    {
        EachFrame=eachFrame;
        ready=File.ReadLines(capture).Select(JsonUtility.FromJson<Ready>).Single(r=>r.type=="solver-ready");
        schemas=File.ReadLines(schemaFile).Select(JsonUtility.FromJson<Schema>).Where(r=>r.type=="solver-schema").ToDictionary(r=>r.name);
        if(ready.teams.Length!=2 || ready.reference.Length!=2) throw new InvalidOperationException("Incomplete solver state setup");
        foreach(var t in ready.teams)
        {
            var cloth=cloths.Single(c=>c.name==t.name);
            var controller=cloth.GetComponent<PRISM.Module.CustomMagicaCloth.MagicaClothController>();
            if(controller!=null)
                Debug.Log($"[SolverStateSeed] categoryOrder team={t.name} categories={string.Join(",",controller.CollideCategories)} loaded={string.Join(",",controller.LoadedColliderControllers.Select(c=>c.Collider.name))}");
            teams.Add(t.name,cloth.Process.TeamId);
            ref var local=ref MagicaManager.Team.GetTeamDataRef(cloth.Process.TeamId);
            if(local.particleChunk.dataLength!=t.particles.count || local.colliderChunk.dataLength!=t.colliders.count)
                throw new InvalidOperationException($"Solver allocation shape differs: {t.name}");
            if(t.bindings==null) throw new InvalidDataException("Capture lacks same-frame native collider bindings; do not assume slot order");
            var dict=(IDictionary)typeof(ClothProcess).GetField("colliderDict",Flags).GetValue(cloth.Process);
            if(Environment.GetCommandLineArgs().Contains("-prismMatchNativeColliderOrder"))
            {
                // Controlled experiment in this Editor fixture only. Re-register
                // through the manager so collider and TransformAccess slots stay
                // consistent; never shuffle native buffers independently.
                var ordered=t.bindings.OrderBy(b=>b.indices.x).Select(binding=>
                    dict.Keys.Cast<ColliderComponent>().Single(c=>c.name==binding.name && c.GetType().FullName==binding.type)).ToList();
                MagicaManager.Collider.Exit(cloth.Process);
                cloth.SerializeData.colliderCollisionConstraint.colliderList.Clear();
                cloth.SerializeData.colliderCollisionConstraint.colliderList.AddRange(ordered);
                MagicaManager.Collider.Register(cloth.Process);
                if(local.colliderChunk.dataLength!=t.colliders.count) throw new InvalidDataException("Re-registered collider allocation differs");
                Debug.Log($"[SolverStateSeed] sourceOrderExperiment team={t.name} diagnosticOnly=True");
            }
            var map=Enumerable.Repeat(-1,t.colliders.count).ToArray();
            foreach(var binding in t.bindings)
            {
                var matches=dict.Keys.Cast<ColliderComponent>().Where(c=>c.name==binding.name && c.GetType().FullName==binding.type).ToArray();
                if(matches.Length!=1) throw new InvalidDataException("Ambiguous collider binding: "+binding.name);
                var indices=(int2)dict[matches[0]];
                void Bind(int source,int destination)
                {
                    if(source<0 || source>=map.Length || destination<0 || destination>=map.Length || map[source]>=0) throw new InvalidDataException("Invalid collider slot permutation");
                    map[source]=destination;
                }
                Bind(binding.indices.x,indices.x);
                if(binding.indices.y>0) Bind(binding.indices.y,indices.y);
            }
            if(map.Any(i=>i<0) || map.Distinct().Count()!=map.Length) throw new InvalidDataException("Incomplete collider slot permutation");
            colliderMaps.Add(t.name,map);
            Debug.Log($"[SolverStateSeed] colliderMap team={t.name} sourceToViewer={string.Join(",",map)}");
            foreach(var b in ready.reference.Single(r=>r.id==t.id).columns)
            {
                var mesh=b.name=="attributes" || b.name=="vertexDepths" || b.name=="vertexRootDepths";
                var owner=mesh ? (object)MagicaManager.VMesh : MagicaManager.Simulation.distanceConstraint;
                var chunk=mesh ? local.proxyCommonChunk : b.name=="indexArray" ? local.distanceStartChunk : local.distanceDataChunk;
                var bytes=Buffer(owner,b.name,out var stride);
                CheckBlob(b,stride,chunk.dataLength);
                var source=Decode(b); var start=chunk.startIndex*stride;
                if(b.type=="System.Single")
                {
                    for(var i=0;i<b.count;++i)
                    {
                        var actual=new byte[4]; for(var j=0;j<4;++j) actual[j]=bytes[start+i*4+j];
                        if(Mathf.Abs(BitConverter.ToSingle(source,i*4)-BitConverter.ToSingle(actual,0))>.00001f)
                            throw new InvalidOperationException($"Solver reference differs: {t.name}/{b.name}[{i}]");
                    }
                }
                else for(var i=0;i<source.Length;++i)
                    if(source[i]!=bytes[start+i]) throw new InvalidOperationException($"Solver topology differs: {t.name}/{b.name} byte={i}");
            }
            foreach(var b in ready.reference.Single(r=>r.id==t.id).orientation ?? Array.Empty<OrientationBlob>())
            {
                var chunk=(DataChunk)typeof(TeamManager.TeamData).GetField(b.chunk,Flags).GetValue(local);
                var actual=Buffer(MagicaManager.VMesh,b.name,out var stride); CheckBlob(b,stride,chunk.dataLength);
                var expected=Decode(b); var word=new byte[4]; var max=0f;
                if(b.type=="System.Single" || b.type.StartsWith("Unity.Mathematics.",StringComparison.Ordinal))
                {
                    for(var i=0;i<expected.Length;i+=4)
                    {
                        for(var k=0;k<4;++k) word[k]=actual[chunk.startIndex*stride+i+k];
                        max=Mathf.Max(max,Mathf.Abs(BitConverter.ToSingle(word,0)-BitConverter.ToSingle(expected,i)));
                    }
                    Debug.Log($"[SolverStateSeed] orientationReference team={t.name} column={b.name} maxComponentError={max:R} diagnosticOnly=True");
                }
            }
        }
        Debug.Log($"[SolverStateSeed] reference PASS teams={teams.Count} exactAttributesAndLinks=True depthAndRestLengthTolerance=1e-5 eachFrame={EachFrame} otherTeamsUncontrolled=True");
    }

    static NativeArray<byte> Buffer(object owner,string name,out int stride)
    {
        var wrapper=owner.GetType().GetField(name,Flags)?.GetValue(owner) ?? throw new MissingFieldException(owner.GetType().FullName,name);
        var method=typeof(PrismPhysicsSolverStateSeed).GetMethod(nameof(ReinterpretBytes),BindingFlags.NonPublic|BindingFlags.Static);
        var bytes=(NativeArray<byte>)method.MakeGenericMethod(wrapper.GetType().GetGenericArguments()[0]).Invoke(null,new[]{wrapper});
        var count=(int)wrapper.GetType().GetProperty("Length").GetValue(wrapper);
        if(count<=0 || bytes.Length%count!=0) throw new InvalidOperationException("Invalid local native array: "+name);
        stride=bytes.Length/count;
        return bytes;
    }
    static NativeArray<byte> ReinterpretBytes<T>(object wrapper) where T:unmanaged =>
        ((ExNativeArray<T>)wrapper).GetNativeArray().Reinterpret<byte>(UnsafeUtility.SizeOf<T>());
    static byte[] Decode(Blob b)
    {
        if(b.stride<=0 || b.stride>2048 || b.count<0 || b.count>2048 || b.hex==null || b.hex.Length!=b.stride*b.count*2)
            throw new InvalidDataException("Invalid solver blob: "+b.name);
        var bytes=new byte[b.hex.Length/2];
        for(var i=0;i<bytes.Length;++i) bytes[i]=byte.Parse(b.hex.Substring(i*2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
        return bytes;
    }
    static void CheckBlob(Blob b,int stride,int count)
    {
        if(b.stride!=stride || b.count!=count) throw new InvalidDataException($"Solver array shape differs: {b.name} source={b.count}x{b.stride} viewer={count}x{stride}");
    }
    static void Copy(object owner,string field,DataChunk chunk,Blob b)
    {
        var destination=Buffer(owner,field,out var stride); CheckBlob(b,stride,chunk.dataLength);
        var source=Decode(b); var start=chunk.startIndex*stride;
        if(start<0 || start+source.Length>destination.Length) throw new InvalidDataException("Solver destination out of bounds");
        for(var i=0;i<source.Length;++i) destination[start+i]=source[i];
    }
    static string TypeName(Type t) => t.IsGenericType
        ? t.GetGenericTypeDefinition().FullName.Split('`')[0].Replace('+','.')+"<"+string.Join(",",t.GetGenericArguments().Select(TypeName))+">"
        : t.FullName.Replace('+','.');
    object Read(Type target,string sourceType,byte[] bytes,int offset)
    {
        if(target.IsEnum) return Enum.ToObject(target,Read(Enum.GetUnderlyingType(target),sourceType,bytes,offset));
        if(target==typeof(float)) return BitConverter.ToSingle(bytes,offset);
        if(target==typeof(int)) return BitConverter.ToInt32(bytes,offset);
        if(target==typeof(uint)) return BitConverter.ToUInt32(bytes,offset);
        if(target==typeof(ulong)) return BitConverter.ToUInt64(bytes,offset);
        if(target==typeof(short)) return BitConverter.ToInt16(bytes,offset);
        if(target==typeof(ushort)) return BitConverter.ToUInt16(bytes,offset);
        if(target==typeof(byte)) return bytes[offset];
        if(target==typeof(bool)) return bytes[offset]!=0;
        if(target==typeof(float2)) return new float2(BitConverter.ToSingle(bytes,offset),BitConverter.ToSingle(bytes,offset+4));
        if(target==typeof(float3)) return new float3(BitConverter.ToSingle(bytes,offset),BitConverter.ToSingle(bytes,offset+4),BitConverter.ToSingle(bytes,offset+8));
        if(target==typeof(float4)) return new float4(BitConverter.ToSingle(bytes,offset),BitConverter.ToSingle(bytes,offset+4),BitConverter.ToSingle(bytes,offset+8),BitConverter.ToSingle(bytes,offset+12));
        if(target==typeof(float4x4)) return new float4x4((float4)Read(typeof(float4),"",bytes,offset),(float4)Read(typeof(float4),"",bytes,offset+16),
            (float4)Read(typeof(float4),"",bytes,offset+32),(float4)Read(typeof(float4),"",bytes,offset+48));
        var value=Activator.CreateInstance(target);
        foreach(var f in schemas[sourceType].fields.Where(f=>!f.@static))
        {
            var local=target.GetField(f.name,Flags);
            if(local==null) throw new MissingFieldException(target.FullName,f.name);
            local.SetValue(value,Read(local.FieldType,f.type,bytes,offset+f.offset-16));
        }
        return value;
    }
    void VerifyParameters(object local,string sourceType,byte[] source,int offset,string prefix)
    {
        foreach(var f in schemas[sourceType].fields.Where(f=>!f.@static))
        {
            var fi=local.GetType().GetField(f.name,Flags); var address=offset+f.offset-16;
            if(fi==null) throw new MissingFieldException(local.GetType().FullName,f.name);
            var actual=fi.GetValue(local);
            if(fi.FieldType.IsPrimitive || fi.FieldType.IsEnum)
            {
                var expected=Read(fi.FieldType,f.type,source,address);
                var equal=actual is float a && expected is float b ? Mathf.Abs(a-b)<.00001f : actual.Equals(expected);
                if(!equal) throw new InvalidOperationException($"Compiled solver parameter differs: {prefix}.{f.name} game={expected} viewer={actual}");
            }
            else VerifyParameters(actual,f.type,source,address,prefix+"."+f.name);
        }
    }
    public void Apply(Snapshot snapshot)
    {
        if(snapshot?.teams==null || snapshot.teams.Length!=teams.Count) throw new InvalidDataException("Missing solver state frame");
        foreach(var s in snapshot.teams)
        {
            var id=teams[s.name]; ref var td=ref MagicaManager.Team.GetTeamDataRef(id);
            // This is topology, not captured simulation history. The game line
            // job checks baseLineChunk directly; this newer solver additionally
            // requires a flag absent from the game's TeamData. Importing the
            // raw flags must not silently disable the local rotation job.
            var hasProxyLines=td.flag.IsSet(TeamManager.Flag_ProxyMeshLine);
            VerifyParameters(MagicaManager.Team.parameterArray[id],s.parameters.type,Decode(s.parameters),0,s.name);
            object history=td; var raw=Decode(s.team); var fields=schemas[s.team.type].fields;
            foreach(var name in new[]{"flag","frameDeltaTime","time","oldTime","nowUpdateTime","oldUpdateTime","frameUpdateTime","frameOldTime",
                "timeScale","nowTimeScale","updateCount","skipCount","frameInterpolation","gravityRatio","gravityDot","scaleRatio",
                "negativeScaleSign","negativeScaleDirection","negativeScaleChange","negativeScaleTriangleSign","negativeScaleQuaternionValue",
                "animationPoseRatio","velocityWeight","distanceWeight","blendWeight","forceMode","impactForce"})
            {
                var src=fields.Single(f=>f.name==name); var dst=history.GetType().GetField(name,Flags);
                dst.SetValue(history,Read(dst.FieldType,src.type,raw,src.offset-16));
            }
            td=(TeamManager.TeamData)history;
            td.flag.SetBits(TeamManager.Flag_ProxyMeshLine,hasProxyLines);
            var centerIndex=MagicaManager.Team.centerDataArray[id].centerTransformIndex;
            Copy(MagicaManager.Team,"centerDataArray",new DataChunk(id),s.center);
            MagicaManager.Team.centerDataArray.GetRef(id).centerTransformIndex=centerIndex;
            Copy(MagicaManager.Team,"teamWindArray",new DataChunk(id),s.wind);
            foreach(var b in s.particles.Where(b=>b.name!="teamIdArray")) Copy(MagicaManager.Simulation,b.name,td.particleChunk,b);
            foreach(var b in s.colliders.Where(b=>b.name!="teamIdArray" && b.name!="mainColliderIndices"))
            {
                var destination=Buffer(MagicaManager.Collider,b.name,out var stride); CheckBlob(b,stride,td.colliderChunk.dataLength);
                var source=Decode(b); var map=colliderMaps[s.name];
                for(var i=0;i<map.Length;++i)
                for(var j=0;j<stride;++j) destination[(td.colliderChunk.startIndex+map[i])*stride+j]=source[i*stride+j];
            }
        }
    }
    void Observe(string key,float actual,float expected)
    {
        if(!metrics.TryGetValue(key,out var metric)) metrics[key]=metric=new Metric();
        var error=Mathf.Abs(actual-expected);
        if(float.IsNaN(error) || float.IsInfinity(error)) throw new InvalidDataException("Nonfinite solver comparison: "+key);
        metric.count++; metric.squared+=(double)error*error; metric.max=Mathf.Max(metric.max,error);
    }
    void CompareFloats(string key,object actual,object expected)
    {
        if(actual is float a && expected is float b) { Observe(key,a,b); return; }
        if(!actual.GetType().IsValueType || actual.GetType().IsPrimitive || actual.GetType().IsEnum) return;
        foreach(var f in actual.GetType().GetFields(Flags)) CompareFloats(key+"."+f.Name,f.GetValue(actual),f.GetValue(expected));
    }
    public void CompareOutput(Snapshot snapshot)
    {
        foreach(var s in snapshot.teams)
        {
            var id=teams[s.name]; var td=MagicaManager.Team.GetTeamDataRef(id);
            foreach(var group in new[]{s.particles,s.colliders})
            foreach(var b in group.Where(b=>b.type=="System.Single" || b.type=="Unity.Mathematics.float3" || b.type=="Unity.Mathematics.quaternion"))
            {
                var particle=ReferenceEquals(group,s.particles);
                var bytes=Buffer(particle ? (object)MagicaManager.Simulation : MagicaManager.Collider,b.name,out var stride);
                var chunk=particle ? td.particleChunk : td.colliderChunk; CheckBlob(b,stride,chunk.dataLength);
                var expected=Decode(b); var start=chunk.startIndex*stride; var word=new byte[4];
                for(var j=0;j<expected.Length;j+=4)
                {
                    var targetOffset=particle ? start+j : start+colliderMaps[s.name][j/stride]*stride+j%stride;
                    for(var k=0;k<4;++k) word[k]=bytes[targetOffset+k];
                    Observe(s.name+(particle ? ".particle." : ".collider.")+b.name,BitConverter.ToSingle(word,0),BitConverter.ToSingle(expected,j));
                }
            }
            foreach(var tuple in new[]{(s.team,(object)td),(s.center,(object)MagicaManager.Team.centerDataArray[id])})
            {
                var raw=Decode(tuple.Item1);
                foreach(var f in schemas[tuple.Item1.type].fields.Where(f=>!f.@static && (f.type=="System.Single" || f.type.StartsWith("Unity.Mathematics.",StringComparison.Ordinal))))
                {
                    var local=tuple.Item2.GetType().GetField(f.name,Flags);
                    if(local!=null) CompareFloats(s.name+(tuple.Item1==s.team ? ".team." : ".center.")+f.name,local.GetValue(tuple.Item2),Read(local.FieldType,f.type,raw,f.offset-16));
                }
            }
            foreach(var b in s.mesh ?? Array.Empty<Blob>())
            {
                var actual=Buffer(MagicaManager.VMesh,b.name,out var stride); CheckBlob(b,stride,td.proxyCommonChunk.dataLength);
                var expected=Decode(b); var word=new byte[4]; var start=td.proxyCommonChunk.startIndex*stride;
                for(var i=0;i<expected.Length;i+=4)
                {
                    for(var k=0;k<4;++k) word[k]=actual[start+i+k];
                    Observe(s.name+".mesh."+b.name,BitConverter.ToSingle(word,0),BitConverter.ToSingle(expected,i));
                }
            }
        }
    }
    public void LogComparison()
    {
        foreach(var item in metrics.OrderByDescending(p=>p.Value.max).Take(24))
            Debug.Log($"[SolverStateSeed] output key={item.Key} rms={Math.Sqrt(item.Value.squared/item.Value.count):R} max={item.Value.max:R} samples={item.Value.count}");
        foreach(var item in metrics.Where(p=>p.Key.EndsWith(".nextPosArray",StringComparison.Ordinal) || p.Key.EndsWith(".basePosArray",StringComparison.Ordinal) || p.Key.EndsWith(".dispPosArray",StringComparison.Ordinal)))
            Debug.Log($"[SolverStateSeed] particle key={item.Key} rms={Math.Sqrt(item.Value.squared/item.Value.count):R} max={item.Value.max:R}");
        foreach(var item in metrics.Where(p=>p.Key.Contains(".mesh.")))
            Debug.Log($"[SolverStateSeed] mesh key={item.Key} rms={Math.Sqrt(item.Value.squared/item.Value.count):R} max={item.Value.max:R}");
    }
}
