using System.Collections.Generic;
using UnityEngine;

namespace PRISM
{
    public sealed class SwayString : MonoBehaviour
    {
        public Transform rootBone;
        public SwayBone swayBone;
        public bool headCollide;
        public bool headZCollide;
        public bool headXCollide;
        public bool shoulderCollide;
        public bool spineCollide;
        public bool chestCollide;
        public bool armCollide;
        public bool thighCollide;
        public bool skirtCollide;
        public bool planeCollide;
        public bool sleeveCollide;
        public bool xzPlaneCollide;
        public bool neckCollide;
        public bool collideBothUpper;
        public int chestConstaint;
        public int angleCap;
        public bool chestMoveCollide;
        // Recovered from PRISM.SwayString.cctor (GameAssembly RVA 0x48E2340).
        // Memory dump of the live module shows the static field writes:
        //   speedToCollideSize=0.6, shoulder=1.0/0.9, elbow=0.8/0.6, hand=0.6/0.7
        public static float speedToCollideSize = 0.6f;
        public static float shoulderCollideSize = 1.0f;
        public static float shoulderCollideShrinkRate = 0.9f;
        public static float elbowCollideSize = 0.8f;
        public static float elbowCollideShrinkRate = 0.6f;
        public static float handCollideSize = 0.6f;
        public static float handCollideShrinkRate = 0.7f;
        [SerializeField] int collideIdx;
        [SerializeField] float collideMinimum;
        [SerializeField] List<Vector3> initialLocalPos;
        [SerializeField] List<int> collideOffset;
        [SerializeField] Vector3 gravityDir;
        [SerializeField] Vector3 gravityLocalDir;
        [SerializeField] float addCollideRoot;
        [SerializeField] float addCollideEnd;
        public global::SwayString.ForceParam[] forceParam;
        public global::SwayString.Type swayType;
        public global::SwayString.Type swaySubType;
        public float subRate;
        public global::SwayString.ColliderParam[] colliderParam;
        public bool isLeft;
        public Vector3 headC0;
        public Vector3 headC1;
        public float headR0;
        public float headR1;
        public bool stopFlag;
        public Matrix4x4 baseMat;
        public bool prevStopFlag;
        public float lastArmLV;
        public float lastArmRV;
        public List<global::SwayString.Point> points;
        public bool addedCalc;
        public global::SwayString.ForceParam currentForceParam;
        public global::SwayString.ColliderParam[] calcedParam;
        public Matrix4x4[] invHitBase;
        public Matrix4x4[] matHitBase;
        public Vector4 hitPlane;

        public int RestoredColliderIndex => collideIdx;
        public float RestoredColliderMinimum => collideMinimum;
        public Vector3 RestoredGravityDirection => gravityDir;
        public Vector3 RestoredLocalGravityDirection => gravityLocalDir;
        public float RestoredAdditionalCollisionRoot => addCollideRoot;
        public float RestoredAdditionalCollisionEnd => addCollideEnd;
        public IReadOnlyList<Vector3> RestoredInitialLocalPositions => initialLocalPos;
        public IReadOnlyList<int> RestoredCollisionOffsets => collideOffset;
        public IReadOnlyList<global::SwayString.Point> RestoredPoints => points;
        public Vector4 RestoredHitPlane => hitPlane;
        public bool HasRestoredHeadCollider => headR0 > 0f || headR1 > 0f;

        public void RuntimeSetCollisionTuning(int colliderIndex, float minimum, float additionalRoot, float additionalEnd)
        {
            collideIdx = colliderIndex;
            collideMinimum = minimum;
            addCollideRoot = additionalRoot;
            addCollideEnd = additionalEnd;
        }

        public void RuntimeSetPoints(List<global::SwayString.Point> values)
        {
            points = values;
        }
    }
}
