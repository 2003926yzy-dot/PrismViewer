using System.Collections.Generic;
using UnityEngine;

namespace PRISM.Module.CustomMagicaCloth.SkirtConstraint
{
    // Translation of the game's CalcBoneRotationJob/SkirtConstraintUtility.
    // Validated against original native Execute on private result buffers.
    public static class GameSkirtConstraintMath
    {
        public struct LegData
        {
            public float AngleWeight;
            public Vector3 ForCalcLegWeightDirection, UpLegDirection, LowLegDirection, LowLegPosition;
            public float LowLegToFootLength;
        }

        public static float AngleWeight(Vector3 hip, Vector3 leg, float minAngle, float maxAngle)
        {
            var dot = Vector3.Dot(hip, leg);
            var min = (float)System.Math.Cos(minAngle * Mathf.Deg2Rad);
            if (dot > min) return 0f;
            var max = (float)System.Math.Cos(maxAngle * Mathf.Deg2Rad);
            if (dot < max) return 1f;
            // Native interpolates the cosine/dot domain, not degrees.
            var value = (min - dot) / (min - max);
            return float.IsNaN(value) ? 0f : Mathf.Clamp01(value);
        }

        public static LegData CalculateLeg(float weight, Quaternion hipRotation, Vector3 hipAxis,
            Quaternion upRotation, Vector3 upAxis, Vector3 lowPosition, Quaternion lowRotation,
            Vector3 lowAxis, float lowLength, float minAngle, float maxAngle)
        {
            if (weight <= 0f) return default;
            var hip = hipRotation * hipAxis;
            var up = upRotation * upAxis;
            var angle = AngleWeight(hip, up, minAngle, maxAngle);
            return new LegData
            {
                AngleWeight = angle,
                ForCalcLegWeightDirection = angle > 0f ? (up - hip * Vector3.Dot(up, hip)).normalized : Vector3.zero,
                UpLegDirection = up, LowLegDirection = lowRotation * lowAxis,
                LowLegPosition = lowPosition, LowLegToFootLength = lowLength
            };
        }

        public static float RootWeight(in LegData leg, Vector3 centerToRoot, Quaternion hipRotation) =>
            leg.AngleWeight <= 0f ? 0f : (Vector3.Dot(hipRotation * centerToRoot, leg.ForCalcLegWeightDirection) * .5f + .5f) * leg.AngleWeight;

        static Quaternion Towards(Quaternion basis, Vector3 axis, Vector3 desired, float weight) =>
            Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(axis.normalized, desired.normalized), weight) * basis;

        static Quaternion LowLeg(Quaternion upConstraint, in LegData leg, Vector3 position,
            Quaternion basis, Vector3 child, Vector3 axis, float weight)
        {
            if (weight <= 0f) return upConstraint;
            var projection = Vector3.Dot(position + upConstraint * child - leg.LowLegPosition, leg.UpLegDirection);
            if (projection < 0f) return upConstraint;
            var ratio = projection / leg.LowLegToFootLength;
            // The native min/max sequence maps NaN (including 0/0) to zero.
            ratio = float.IsNaN(ratio) ? 0f : Mathf.Clamp01(ratio);
            return Towards(basis, axis, Vector3.Lerp(leg.UpLegDirection, leg.LowLegDirection, ratio), weight);
        }

        public static void Solve(Vector3 hipPosition, Quaternion hipRotation,
            in LegData left, in LegData right, SkirtConstraint.LeftRightImbalanceType imbalance,
            bool lowLeg, SkirtConstraint.LowLegConstraintType lowMode, float heightScale,
            IReadOnlyList<RootBoneSerializeData> roots, IReadOnlyList<BoneSerializeData> bones, Quaternion[] results)
        {
            foreach (var root in roots)
            {
                var lw = RootWeight(left, root.LeftCenterToRootDirection, hipRotation);
                var rw = RootWeight(right, root.RightCenterToRootDirection, hipRotation);
                var mix = imbalance == SkirtConstraint.LeftRightImbalanceType.PreCalculation
                    ? root.LeftRightImbalance * .5f + .5f : (lw + rw > 0f ? rw / (lw + rw) : 0f);
                var parentRotation = hipRotation;
                var nextPosition = Vector3.zero;
                for (var i = 0; i < root.BoneCount; ++i)
                {
                    var index = root.RootBoneIndex + i;
                    if (index < 0 || index >= bones.Count || index >= results.Length) break;
                    var bone = bones[index];
                    var basis = parentRotation * bone.InitLocalRotation;
                    if (lw <= 0f && rw <= 0f) { results[index] = basis; parentRotation = basis; continue; }
                    var child = bone.InitLocalChildPosition * heightScale;
                    var axis = basis * child;
                    var ld = left.UpLegDirection;
                    var rd = right.UpLegDirection;
                    if (lowLeg && !root.NotReachLowLegBone && lowMode == SkirtConstraint.LowLegConstraintType.SimpleInterp)
                    {
                        var rate = i / (float)(root.BoneCount - 1);
                        ld = Vector3.Lerp(left.UpLegDirection, left.LowLegDirection, rate);
                        rd = Vector3.Lerp(right.UpLegDirection, right.LowLegDirection, rate);
                    }
                    var lq = Towards(basis, axis, ld, lw);
                    var rq = Towards(basis, axis, rd, rw);
                    var result = Quaternion.Slerp(lq, rq, mix);
                    if (lowLeg && lowMode == SkirtConstraint.LowLegConstraintType.UsingBonePosition)
                    {
                        var position = i == 0 ? hipPosition + hipRotation * (bone.InitLocalPosition * heightScale) : nextPosition;
                        // Original Execute advances this tip before low-leg adjustment.
                        nextPosition = position + result * child;
                        if (i > 0)
                        {
                            lq = LowLeg(lq, left, position, basis, child, axis, lw);
                            rq = LowLeg(rq, right, position, basis, child, axis, rw);
                            result = Quaternion.Slerp(lq, rq, mix);
                        }
                    }
                    results[index] = result; // Original WriteBoneRotationJob writes WORLD rotation.
                    parentRotation = result;
                }
            }
        }
    }
}
