using System;
using System.IO;
using System.Linq;
using PRISM.Module.CustomMagicaCloth.SkirtConstraint;
using UnityEngine;

public static class PrismGameSkirtConstraintRegression
{
    [Serializable] public class Header { public string type; }
    [Serializable] public class Root { public int RootBoneIndex, BoneCount; public Vector3 left, right; public bool NotReachLowLegBone; public float LeftRightImbalance; }
    [Serializable] public class Bone { public Vector3 child, position; public Quaternion rotation; }
    [Serializable] public class Pose { public Vector3 position; public Quaternion rotation; }
    [Serializable] public class Axis { public Pose bone; public Vector3 axis; }
    [Serializable] public class Axes { public Axis hipData,leftUpLegData,rightUpLegData,leftLowLegData,rightLowLegData; }
    [Serializable] public class Data
    {
        public Root[] roots; public Bone[] bind; public Axes axes;
        public float weight,borderMinAngle,borderMaxAngle,lowLegToFootLength,heightScale;
        public bool constraintLowLegBone;
        public int leftRightImbalanceType,lowLegConstraintType;
    }
    [Serializable] public class Skirt { public string type; public Data data; public Pose[] before,after; public Quaternion[] results; }
    [Serializable] public class Variant { public string name; public float left, right; public int low, mode, imbalance; public Quaternion[] results; }
    [Serializable] public class Oracle { public string type; public Variant[] variants; }
    [Serializable] public class LegCase { public float weight, angle, angleWeight, length; public Vector3 direction, up, low, position; }
    [Serializable] public class LegOracle { public string type; public LegCase[] cases; }

    // Captured real animated leg/hip inputs are independent of the synthetic
    // native-buffer cases in Validate. This checks the custom pre-pass only,
    // not the later full Magica trajectory or collision state.
    public static void ValidateLiveCapturesBatch()
    {
        try { ValidateLiveCaptures(); UnityEditor.EditorApplication.Exit(0); }
        catch(Exception ex) { Debug.LogException(ex); UnityEditor.EditorApplication.Exit(1); }
    }
    public static void ValidateLiveCaptures()
    {
        var directory=Path.Combine(Application.dataPath,"../reverse_out");
        var files=new[]{"physics_started_20261121_01.jsonl","physics_started_20261121_02.jsonl","physics_manager_20261121_05.jsonl"};
        int samples=0,active=0,comparisons=0; float maxResult=0,maxWritten=0,maxInactive=0;
        foreach(var name in files)
        foreach(var line in File.ReadLines(Path.Combine(directory,name)))
        {
            if(JsonUtility.FromJson<Header>(line).type!="skirt") continue;
            var capture=JsonUtility.FromJson<Skirt>(line); var d=capture.data; var a=d.axes;
            GameSkirtConstraintMath.LegData Leg(Axis upper,Axis lower) => GameSkirtConstraintMath.CalculateLeg(
                d.weight,a.hipData.bone.rotation,a.hipData.axis,upper.bone.rotation,upper.axis,
                lower.bone.position,lower.bone.rotation,lower.axis,d.lowLegToFootLength*d.heightScale,d.borderMinAngle,d.borderMaxAngle);
            var left=Leg(a.leftUpLegData,a.leftLowLegData); var right=Leg(a.rightUpLegData,a.rightLowLegData);
            samples++;
            if(left.AngleWeight<=0 && right.AngleWeight<=0)
            {
                for(var i=0;i<capture.before.Length;++i) maxInactive=Mathf.Max(maxInactive,QuaternionError(capture.before[i].rotation,capture.after[i].rotation));
                continue;
            }
            var roots=d.roots.Select(r=>new RootBoneSerializeData {RootBoneIndex=r.RootBoneIndex,BoneCount=r.BoneCount,
                LeftCenterToRootDirection=r.left,RightCenterToRootDirection=r.right,NotReachLowLegBone=r.NotReachLowLegBone,LeftRightImbalance=r.LeftRightImbalance}).ToArray();
            var bones=d.bind.Select(b=>new BoneSerializeData {InitLocalChildPosition=b.child,InitLocalPosition=b.position,InitLocalRotation=b.rotation}).ToArray();
            var result=new Quaternion[bones.Length];
            GameSkirtConstraintMath.Solve(a.hipData.bone.position,a.hipData.bone.rotation,left,right,
                (SkirtConstraint.LeftRightImbalanceType)d.leftRightImbalanceType,d.constraintLowLegBone,
                (SkirtConstraint.LowLegConstraintType)d.lowLegConstraintType,d.heightScale,roots,bones,result);
            float resultError=0,writtenError=0;
            for(var i=0;i<result.Length;++i)
            {
                resultError=Mathf.Max(resultError,QuaternionError(result[i],capture.results[i]));
                writtenError=Mathf.Max(writtenError,QuaternionError(result[i],capture.after[i].rotation));
            }
            active++; comparisons+=result.Length; maxResult=Mathf.Max(maxResult,resultError); maxWritten=Mathf.Max(maxWritten,writtenError);
            Debug.Log($"[GameSkirtLive] file={name} sample={samples} bones={result.Length} left={left.AngleWeight:R} right={right.AngleWeight:R} nativeResultError={resultError:R} writtenError={writtenError:R}");
        }
        Debug.Log($"[GameSkirtLive] samples={samples} active={active} comparisons={comparisons} maxResult={maxResult:R} maxWritten={maxWritten:R} inactiveChanged={maxInactive:R}");
        if(samples==0 || active==0 || maxResult>.00002f || maxWritten>.00002f || maxInactive>.00002f)
            throw new InvalidOperationException("Real game skirt input/output mismatch; do not publish as trajectory parity.");
        Debug.Log("[GameSkirtLive] PASS customPrePassOnly=True fullMagicaTrajectory=False");
    }
    static float QuaternionError(Quaternion a,Quaternion b)
    {
        var x=new Vector4(a.x,a.y,a.z,a.w); var y=new Vector4(b.x,b.y,b.z,b.w);
        return Mathf.Sqrt(Mathf.Min((x-y).sqrMagnitude,(x+y).sqrMagnitude));
    }

    public static void Validate()
    {
        var file = Path.Combine(Application.dataPath,"../reverse_out/physics_oracle_20261120_2110_complete.jsonl");
        var lines = File.ReadAllLines(file);
        var data = JsonUtility.FromJson<Skirt>(lines.First(l=>JsonUtility.FromJson<Header>(l).type=="skirt")).data;
        var oracle = JsonUtility.FromJson<Oracle>(lines.First(l=>JsonUtility.FromJson<Header>(l).type=="native-oracle"));
        var roots = data.roots.Select(r=>new RootBoneSerializeData { RootBoneIndex=r.RootBoneIndex, BoneCount=r.BoneCount,
            LeftCenterToRootDirection=r.left, RightCenterToRootDirection=r.right, NotReachLowLegBone=r.NotReachLowLegBone, LeftRightImbalance=r.LeftRightImbalance }).ToArray();
        var bones = data.bind.Select(b=>new BoneSerializeData {InitLocalChildPosition=b.child, InitLocalPosition=b.position, InitLocalRotation=b.rotation}).ToArray();
        var result = new Quaternion[bones.Length];
        var legCases = JsonUtility.FromJson<LegOracle>(lines.First(l=>JsonUtility.FromJson<Header>(l).type=="leg-oracle")).cases;
        float maxLegError=0;
        foreach (var c in legCases)
        {
            var leg=GameSkirtConstraintMath.CalculateLeg(c.weight,Quaternion.identity,Vector3.down,
                Quaternion.AngleAxis(c.angle,Vector3.forward),Vector3.down,new Vector3(.2f,.55f,.05f),
                Quaternion.AngleAxis(c.angle+20,Vector3.forward),Vector3.down,.35f,30,90);
            maxLegError=Mathf.Max(maxLegError,Mathf.Abs(leg.AngleWeight-c.angleWeight),
                Vector3.Distance(leg.ForCalcLegWeightDirection,c.direction),Vector3.Distance(leg.UpLegDirection,c.up),
                Vector3.Distance(leg.LowLegDirection,c.low),Vector3.Distance(leg.LowLegPosition,c.position),Mathf.Abs(leg.LowLegToFootLength-c.length));
        }
        if (maxLegError>.00001f) throw new InvalidOperationException($"Original native leg data mismatch: {maxLegError:R}");
        Debug.Log($"[GameSkirtOracle] LEG PASS cases={legCases.Length} maxError={maxLegError:R} cosineInterpolation=True weightIsEnableGate=True");
        float maxError=0;
        foreach (var v in oracle.variants)
        {
            GameSkirtConstraintMath.LegData Leg(float weight, float side) => new()
            {
                AngleWeight=weight, ForCalcLegWeightDirection=new Vector3(0,0,side),
                UpLegDirection=new Vector3(side*.6f,-.8f,0), LowLegDirection=new Vector3(side*.8f,-.6f,0),
                LowLegPosition=new Vector3(side*.2f,.55f,.05f), LowLegToFootLength=.35f
            };
            GameSkirtConstraintMath.Solve(new Vector3(0,1,0),Quaternion.identity,Leg(v.left,1),Leg(v.right,-1),
                (SkirtConstraint.LeftRightImbalanceType)v.imbalance,v.low!=0,(SkirtConstraint.LowLegConstraintType)v.mode,1.05f,roots,bones,result);
            float variantError=0;
            for (var i=0;i<result.Length;++i)
            {
                var a=new Vector4(result[i].x,result[i].y,result[i].z,result[i].w);
                var b=new Vector4(v.results[i].x,v.results[i].y,v.results[i].z,v.results[i].w);
                variantError=Mathf.Max(variantError,Mathf.Sqrt(Mathf.Min((a-b).sqrMagnitude,(a+b).sqrMagnitude)));
            }
            maxError=Mathf.Max(maxError,variantError);
            Debug.Log($"[GameSkirtOracle] variant={v.name} bones={result.Length} quaternionError={variantError:R}");
        }
        if (maxError>.00002f) throw new InvalidOperationException($"Original native skirt job mismatch: {maxError:R}");
        Debug.Log($"[GameSkirtOracle] PASS variants={oracle.variants.Length} bones={bones.Length} comparisons={oracle.variants.Length*bones.Length} maxQuaternionError={maxError:R} privateNativeBuffers=True");
    }
}
