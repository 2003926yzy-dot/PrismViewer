using System.Collections.Generic;
using MagicaCloth2;
using UnityEngine;

namespace PRISM.Module.CustomMagicaCloth.SkirtConstraint
{
    // Original SkirtConstraint._constraint subscribes to OnPreSimulation.
    [DefaultExecutionOrder(500)]
    public sealed class SkirtConstraintRuntime : MonoBehaviour
    {
        sealed class Binding
        {
            public SkirtConstraint constraint;
            public Quaternion[] results;
        }
        readonly List<Binding> bindings = new();
        GameObject boundRoot;
        bool hooked;

        public void Bind(GameObject modelRoot)
        {
            boundRoot = modelRoot != null ? modelRoot : gameObject;
            CacheConstraints();
            EnsureHook();
        }
        void OnEnable() { CacheConstraints(); EnsureHook(); }
        void OnDisable() => ReleaseHook();
        void OnDestroy() => ReleaseHook();

        void EnsureHook()
        {
            if (hooked) return;
            MagicaManager.OnPreSimulation += ApplyAll;
            hooked = true;
        }
        void ReleaseHook()
        {
            if (!hooked) return;
            MagicaManager.OnPreSimulation -= ApplyAll;
            hooked = false;
        }
        void CacheConstraints()
        {
            bindings.Clear();
            var root = boundRoot != null ? boundRoot : gameObject;
            foreach (var c in root.GetComponentsInChildren<SkirtConstraint>(true))
                if (c != null && c.Weight > 0f && c.BoneTransformCount > 0 && HasCompleteData(c))
                    bindings.Add(new Binding { constraint=c, results=new Quaternion[c.BoneTransformCount] });
        }
        static bool HasCompleteData(SkirtConstraint c)
        {
            if (c.RootBoneDataArray.Count==0 || c.BoneDataArray.Count<c.BoneTransformCount) return false;
            var covered=new bool[c.BoneTransformCount];
            foreach(var root in c.RootBoneDataArray)
                for(var i=0;i<root.BoneCount;++i)
                {
                    var index=root.RootBoneIndex+i;
                    if(index<0 || index>=covered.Length || covered[index]) return false;
                    covered[index]=true;
                }
            foreach(var value in covered) if(!value) return false;
            return true;
        }
        static GameSkirtConstraintMath.LegData Leg(SkirtConstraint c, BoneAxisData upper, BoneAxisData lower)
        {
            if (c.HipData?.Bone == null || upper?.Bone == null || lower?.Bone == null) return default;
            return GameSkirtConstraintMath.CalculateLeg(c.Weight,c.HipData.Bone.rotation,c.HipData.Axis,
                upper.Bone.rotation,upper.Axis,lower.Bone.position,lower.Bone.rotation,lower.Axis,
                c.LowLegToFootScaledLength,c.BorderMinAngle,c.BorderMaxAngle);
        }
        void ApplyAll()
        {
            foreach (var b in bindings)
            {
                var c=b.constraint;
                if (c == null || !c.isActiveAndEnabled || c.Weight<=0f || c.HipData?.Bone == null) continue;
                var controller=c.ClothController;
                if (controller == null || !controller.enabled) continue;
                // Unvalidated teams remain explicitly on the fallback solver;
                // do not apply a second, differently-owned constraint to them.
                var cloth=controller.MagicaCloth;
                if (cloth == null || !cloth.enabled || !cloth.IsValid()) continue;
                var left=Leg(c,c.LeftUpLegData,c.LeftLowLegData);
                var right=Leg(c,c.RightUpLegData,c.RightLowLegData);
                if (left.AngleWeight<=0f && right.AngleWeight<=0f) continue;
                GameSkirtConstraintMath.Solve(c.HipData.Bone.position,c.HipData.Bone.rotation,left,right,
                    c.ImbalanceType,c.ConstraintLowLegBone,c.LowLegMode,c.HeightScale,
                    c.RootBoneDataArray,c.BoneDataArray,b.results);
                // Original WriteBoneRotationJob writes TransformAccess.rotation.
                for (var i=0;i<c.BoneTransformCount;++i)
                {
                    var t=c.GetBoneTransform(i);
                    if (t != null) t.rotation=b.results[i];
                }
            }
        }
    }
}
