using System;
using System.Reflection;
using UnityEngine;

public static class PrismSkirtCollisionRegression
{
    public static void Validate()
    {
        // Compare to Magica ColliderManager's end-cap-inclusive dimensions.
        PrismMagicaColliderGeometry.CapsulePoints(Vector3.zero, Vector3.up, .445f, .078f, .060f, false, out var start, out var end);
        Near(start, Vector3.zero); Near(end, new Vector3(0, -.307f, 0));
        PrismMagicaColliderGeometry.CapsulePoints(Vector3.zero, Vector3.right, .34f, .137f, .137f, true, out start, out end);
        Near(start, new Vector3(.033f, 0, 0)); Near(end, new Vector3(-.033f, 0, 0));
        PrismMagicaColliderGeometry.CapsulePoints(Vector3.one, Vector3.back, .1f, .2f, .2f, true, out start, out end);
        Near(start, Vector3.one); Near(end, Vector3.one);

        var model = new GameObject("__SkirtCollisionRegression");
        try
        {
            Transform Child(string name, Transform parent)
            { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
            SwayBoneCollider Collider(string name, Transform parent)
            { var c = Child(name, parent).gameObject.AddComponent<SwayBoneCollider>(); c.R0 = c.R1 = .05f; c.C1 = Vector3.down * .2f; return c; }
            var hips = Child("Hips", model.transform);
            var leg = Child("LeftUpLeg", hips);
            Collider("Hips_Collider", hips);
            var thigh = Collider("LeftUpLeg_Collider", leg);
            var root = Child("Skirt_L_A0", hips);
            Child("Skirt_L_A1", root).localPosition = Vector3.down * .2f;
            // Deliberately outside skeleton ancestry, matching the game prefab.
            var owner = Child("Controller", model.transform).gameObject.AddComponent<PRISM.SwayString>();
            owner.rootBone = root; owner.swayType = global::SwayString.Type.ClothPointed;
            owner.swaySubType = global::SwayString.Type.ClothSmooth; owner.thighCollide = true;
            var report = PrismRuntimeReconstructor.Reconstruct(model);
            if (report.runtimeSwayStringsCreated != 0 || model.GetComponentsInChildren<PRISM.SwayString>(true).Length != 1)
                throw new Exception("Referenced Sway owner was duplicated.");
            if (owner.colliderParam == null || owner.colliderParam.Length != 1 || owner.colliderParam[0].runtimeMarker != thigh.transform)
                throw new Exception("Thigh-only cloth received a non-thigh collider.");
            foreach (var type in new[] { typeof(PrismRuntimeReconstructor), typeof(SimpleSpringBonePhysics) })
            {
                var key = (string)type.GetMethod("GetColliderClassificationKey", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { thigh.transform });
                if (key.ToLowerInvariant().Contains("hips")) throw new Exception("Collision category leaked from an ancestor.");
            }
            var unresolvedRoot = Child("Skirt_R_A0", hips);
            Child("Skirt_R_A1", unresolvedRoot).localPosition = Vector3.down * .2f;
            var unresolvedOwner = unresolvedRoot.gameObject.AddComponent<PRISM.SwayString>();
            report = PrismRuntimeReconstructor.Reconstruct(model);
            if (report.runtimeSwayStringsCreated != 0 || unresolvedOwner.rootBone != unresolvedRoot || unresolvedRoot.GetComponents<PRISM.SwayString>().Length != 1)
                throw new Exception("Existing owner with a missing root reference was duplicated instead of repaired.");
        }
        finally { UnityEngine.Object.DestroyImmediate(model); }
        Debug.Log("[SkirtCollisionRegression] PASS capsule geometry, referenced ownership, thigh-only contacts, category isolation");
    }
    static void Near(Vector3 actual, Vector3 expected)
    { if ((actual - expected).sqrMagnitude > 1e-10f) throw new Exception($"Capsule geometry mismatch: {actual} != {expected}"); }
}
