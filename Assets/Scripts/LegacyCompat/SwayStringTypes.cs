using UnityEngine;

// Original PRISM type shape:
// - PRISM.SwayString is the MonoBehaviour component.
// - SwayString.Type / ForceParam / ColliderParam are nested under a global
//   helper type named "SwayString".
public static class SwayString
{
    public enum Type
    {
        Test,
        HairPointed,
        HairSmooth,
        HairBundle,
        HairFront,
        ClothPointed,
        ClothSmooth,
        BreastPointed,
        BreastSmooth,
        AccessoryBundle,
        AccessoryPendulum,
        ClothBundle,
        HairLong,
        Max
    }

    public enum Collide
    {
        Head,
        Shoulder,
        ArmL,
        ArmR,
        ChestL,
        ChestR,
        Spine,
        ThighL,
        ThighR,
        Neck,
        ForeArmL,
        ForeArmR,
        ForeArmLForChest,
        ForeArmRForChest,
        Max
    }

    [System.Serializable]
    public sealed class ForceParam
    {
        public bool notRotate;
        public float bendStrength;
        public float baseGravity;
        public float inertiaMoment;
        public float airResistance;
        public float deformResistance;
    }

    [System.Serializable]
    public sealed class ColliderParam
    {
        public bool on;
        public Vector3 c0;
        public Vector3 c1;
        public float r0;
        public float r1;

        // Runtime-only reconstruction data.  The original game writes collider
        // data into native arrays every frame from bone matrices; a static
        // serialized c0/c1 pair would not follow animation.  These references
        // let the viewer resolve the same ColliderParam shape against the live
        // transform when we synthesize the data locally.
        [System.NonSerialized] public Transform runtimeMarker;
        [System.NonSerialized] public string runtimeKey;
    }

    [System.Serializable]
    public sealed class Point
    {
        public Matrix4x4 matParent;
        public Transform transform;
        public int parentIdx;
        public float lenFromParent;
        public float[] allowRadius;
        public Vector3 pos;
        public Vector3 v;
        public Vector3 feedback;
        public Vector3 initPos;
        public Vector3 zeroPos;
        public Quaternion initRot;
        public Vector3 boneInitPos;
        public int collideOffset;
    }
}
