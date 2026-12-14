using System.Collections.Generic;
using System.Linq;
using System.Collections;
using UnityEngine;

[DefaultExecutionOrder(200)]
public sealed class SimpleSpringBonePhysics : MonoBehaviour
{
    const float GameReferenceDeltaTime = 1f / 24f;
    static readonly float[] TipOnlyCollisionSamples = { 1f };
    static readonly float[] MidTipCollisionSamples = { 0.55f, 1f };
    static readonly float[] HairRootSoftCollisionSamples = { 0.70f, 1f };
    // Dense soft samples reduce mid-edge tunnelling on long skirt/hair bones
    // without full 1/rate hard mid-segment collision (which recreated early bounce).
    static readonly float[] SoftChainCollisionSamples = { 0.18f, 0.38f, 0.58f, 0.78f, 1f };
    static readonly float[] SkirtSoftChainCollisionSamples = { 0.12f, 0.30f, 0.48f, 0.66f, 0.84f, 1f };
    // Deep body eject focuses on the free half of the bone. Near-root samples
    // often sit inside large hip capsules by authoring (base is fixed) and only
    // create impossible geometry / early bounce if hard-ejected to the tip.
    static readonly float[] DeepClothCollisionSamples = { 0.42f, 0.62f, 0.82f, 1f };
    static readonly float[] ProbeCollisionSamples = { 0.55f, 0.78f, 1f };

    [System.Serializable]
    sealed class Segment
    {
        public Transform bone;
        public Transform child;
        public Quaternion bindLocalRotation;
        public Vector3 childLocalOffset;
        public bool hair;
        public bool hasGameForce;
        public float gameBendStrength;
        public float gameBaseGravity;
        public float gameInertiaMoment;
        public float gameAirResistance;
        public float gameDeformResistance;
        public Vector3 gameGravityDirection;
        public bool gameNotRotate;
        public float gameChainRate;
        public int gameAngleCap;
        public int gamePointIndex;
        public bool hasMagicaTuning;
        public float magicaRadius;
        public float magicaRadiusTip;
        public float magicaLimitDistance;
        public bool hasMagicaProfileTuning;
        public float magicaProfileAnimationPoseRatio;
        public float magicaProfileGravity;
        public Vector3 magicaProfileGravityDirection;
        public float magicaProfileGravityFalloff;
        public float magicaProfileBlendWeight = 1f;
        public float magicaProfileDamping;
        public float magicaProfileWorldInertia;
        public float magicaProfileLocalInertia;
        public float magicaProfileFriction;
        public float magicaProfileDepthInertia;
        public float magicaProfileCentrifugalAcceleration;
        public float magicaProfileStabilizationTime;
        public float magicaProfileWindInfluence = 1f;
        public bool magicaMotionUseMaxDistance;
        public float magicaMotionMaxDistance;
        public bool magicaMotionUseBackstop;
        public int magicaNormalAxis = -1;
        public float magicaBackstopRadius;
        public float magicaBackstopDistance;
        public float magicaMotionStiffness;
        public bool magicaSpringUse;
        public float magicaSpringPower;
        public float magicaSpringLimitDistance;
        public float magicaSpringNormalLimitRatio;
        public float magicaSpringNoise;
        public bool magicaAngleRestorationUse;
        public float magicaAngleRestorationStiffness;
        public float magicaAngleRestorationVelocityAttenuation;
        public float magicaAngleRestorationGravityFalloff;
        public bool magicaAngleLimitUse;
        public float magicaAngleLimitAngle;
        public float magicaAngleLimitAngleTip;
        public float magicaAngleLimitStiffness;
        public float magicaAngleRestorationStiffnessTip;
        public float magicaDistanceStiffnessTip;
        public float magicaTetherDistanceCompression;
        public float magicaDistanceStiffness;
        public float magicaDistanceStiffnessRootWeight;
        public float magicaTriangleBendingStiffness;
        public int magicaColliderCollisionMode;
        public int magicaColliderListCount;
        public int magicaCollisionBoneCount;
        public float magicaColliderLimitDistance;
        public bool magicaParticleSpeedLimitUse;
        public float magicaParticleSpeedLimit;
        public bool magicaMovementSpeedLimitUse;
        public float magicaMovementSpeedLimit;
        public bool magicaRotationSpeedLimitUse;
        public float magicaRotationSpeedLimit;
        public bool magicaLocalMovementSpeedLimitUse;
        public float magicaLocalMovementSpeedLimit;
        public bool magicaLocalRotationSpeedLimitUse;
        public float magicaLocalRotationSpeedLimit;
        public float magicaMovementInertiaSmoothing;
        public int magicaTeleportMode;
        public bool magicaTeleportDistanceUse;
        public float magicaTeleportDistance;
        public bool magicaTeleportRotationUse;
        public float magicaTeleportRotation;
        public int magicaSelfCollisionMode;
        public float magicaSelfSurfaceThickness;
        public float magicaSelfClothMass;
        [System.NonSerialized] public float magicaProfileStabilizationRemaining;
        public bool accessory;
        public PRISM.SwayString swayOwner;
        [System.NonSerialized] public global::SwayString.Point swayPoint;
        [System.NonSerialized] public global::SwayString.Point swayParentPoint;
        public int dynamicChildCount;
        [System.NonSerialized] public Vector3 tip;
        [System.NonSerialized] public Vector3 previousTip;
        [System.NonSerialized] public Vector3 previousBasePosition;
        [System.NonSerialized] public Quaternion previousBaseRotation;
        [System.NonSerialized] public Vector3 feedback;
        [System.NonSerialized] public HashSet<Transform> gameAllowedColliderMarkers;
        [System.NonSerialized] public bool initialized;
        [System.NonSerialized] public Dictionary<CollisionProxy,byte> collisionDecisions;
        [System.NonSerialized] public List<CollisionProxy> stepHairProxies, stepSkirtProxies;
        [System.NonSerialized] public bool stepHairListReady, stepSkirtListReady;
    }

    [System.Serializable]
    sealed class CollisionProxy
    {
        public Transform marker;
        public float radius;
        public Vector3 localPoint0;
        public Vector3 localPoint1;
        public float originalRadius0;
        public float originalRadius1;
        public bool hasOriginalCapsule;
        public bool isPlane;
        public Vector3 localPlaneCenter;
        public Vector3 localPlaneNormal;
        public bool fromMagicaCollider;
        public bool affectsHair;
        public bool affectsSkirt;
        public string key;
        [System.NonSerialized] public Vector3 previousCenter;
        [System.NonSerialized] public bool hasMotionState;
        [System.NonSerialized] public float dynamicRadius;
        [System.NonSerialized] public bool stepCacheValid;
        [System.NonSerialized] public Vector3 stepPoint0, stepPoint1;
        [System.NonSerialized] public float stepRadius0, stepRadius1, stepDynamicRadius;
        [System.NonSerialized] public bool stepHairShell, stepHeadArea;
    }

    [Header("Hair")]
    [Range(1f, 30f)] public float hairStiffness = 18f;
    [Range(0f, 0.8f)] public float hairDamping = 0.42f;
    [Range(0f, 3f)] public float hairGravity = 0.35f;

    [Header("Skirt")]
    [Range(1f, 40f)] public float skirtStiffness = 20f;
    [Range(0f, 0.8f)] public float skirtDamping = 0.24f;
    [Range(0f, 3f)] public float skirtGravity = 0.35f;

    [Header("Stability / Game Feel")]
    [Range(30f, 120f)] public float simulationRate = 30f;
    [Range(1, 6)] public int maxSubSteps = 1;
    // Use a stable preview timestep so spring response does not depend on the
    // render frame rate. Export baking calls SimulateStep directly.
    [System.NonSerialized] public bool useFixedPreviewStep = true;
    [System.NonSerialized] public bool logSimulationPerformance;
#if UNITY_EDITOR
    public static System.Action<double,int> SimulationFrameMeasured;
    public bool DisableCollisionCacheForRegression;
#endif
    public bool PartLoadingSuspended { get; set; }
    float _previewStepAccumulator;
    [Range(0f, 1f)] public float hairBaseFollow = 0.84f;
    [Range(0f, 1f)] public float skirtBaseFollow = 0.65f;
    [Range(0.05f, 1f)] public float hairMaxTipMoveRatio = 0.30f;
    [Range(0.05f, 1f)] public float skirtMaxTipMoveRatio = 0.24f;
    [Range(10f, 90f)] public float hairMaxAngle = 56f;
    [Range(10f, 90f)] public float skirtMaxAngle = 38f;
    [Range(0.25f, 1f)] public float hairGameAirResistanceMax = 0.88f;
    [Range(0.25f, 1f)] public float skirtGameAirResistanceMax = 0.84f;
    public bool useRestoredMagicaProfiles = true;
    public bool applyNeutralMagicaBodyParams = true;
    public bool logRebuildSummary = true;

    // Cached sim buffers — avoid multi-MB GC every LateUpdate substep.
    Quaternion[] _simTargetRotations;
    bool[] _simHasTargetRotation;
    Vector3[] _simTargetBasePositions;
    Quaternion[] _simTargetBaseRotations;
    Vector3[] _simTargetRestVectors;
    Vector3[] _simTargetTips;
    bool[] _simHasTargetTip;
    int[] _simOrder;
    readonly Dictionary<Transform, Vector3> _simBonePositions = new Dictionary<Transform, Vector3>(256);
    readonly Dictionary<Transform, Quaternion> _simBoneRotations = new Dictionary<Transform, Quaternion>(256);
    int _simBufferCount = -1;
    int _simOrderVersion = -1;
    int _segmentsVersion;


    [Header("Game Sway External Forces")]
    public Vector3 restoredWindVector = Vector3.zero;
    [Range(0f, 2f)] public float restoredWindScale = 1f;

    [Header("Game Sway Base Motion")]
    public bool useNativeBaseMoveLimiter = true;
    [Range(0.02f, 1.2f)] public float nativeBaseMoveRootLagRatio = 0.08f;
    [Range(0.02f, 1.2f)] public float nativeBaseMoveTipLagRatio = 0.42f;

    [Header("Game Collider Reconstruction")]
    public bool useEstimatedFallbackColliders = false;
    [Range(0.2f, 1.5f)] public float collisionRadiusScale = 1f;
    [Range(0.2f, 1.5f)] public float hairCollisionRadiusScale = 1f;
    [Range(0f, 0.04f)] public float hairParticleRadius = 0f;
    [Range(0f, 0.05f)] public float skirtParticleRadius = 0f;
    [Range(0.1f, 1f)] public float hairCollisionResponse = 0.40f;
    [Range(0.1f, 1f)] public float skirtCollisionResponse = 0.42f;
    [Range(0f, 1f)] public float collisionVelocityAbsorption = 0.96f;
    [Range(0f, 1f)] public float collisionFeedbackBlend = 0.42f;
    [Range(0f, 1f)] public float collisionFeedbackDecay = 0.82f;
    [Range(1, 4)] public int collisionIterations = 2;
    public bool combineSwayStringAndSharedColliders = false;
    public bool preferMagicaProfileColliders = true;
    public bool useOwnerSwayCollidersAsMagicaSupplement = true;
    [Range(0.1f, 1f)] public float ownerSwayColliderSupplementBlend = 0.18f;
    public bool useRestoredSwayPointConstraints = true;
    public bool useRestoredSkirtConstraints = true;
    [Range(0f, 1.5f)] public float restoredSkirtConstraintBlend = 1f;
    [Range(0f, 1f)] public float restoredPointFeedbackBlend = 0.35f;
    [Range(0f, 1f)] public float restoredPointFeedbackDecay = 0.78f;
    public bool useMidSegmentCollisionSamples = false;
    public bool useSoftChainPointCollisionSamples = true;
    public bool useEdgeCapsuleCollisionSamples = false;
    public bool useSoftMidSegmentCollisionSamples = false;
    public bool useHairHeadSurfaceFallback = true;
    public bool useHardHairTipEject = true;
    public bool drawCollisionGizmos;
    public bool warnWhenNoOriginalColliders = true;

    [SerializeField] List<Segment> segments = new();
    readonly HashSet<Transform> magicaManagedBones = new();
    readonly HashSet<string> magicaManagedHairBoneNames = new(System.StringComparer.OrdinalIgnoreCase);
    [SerializeField] List<CollisionProxy> collisionProxies = new();
    [SerializeField] float modelHeight = 1.6f;
    [SerializeField] Vector4 restoredGroundPlane;
    [SerializeField] bool hasRestoredGroundPlane;
    [SerializeField] int restoredMagicaBodyParamApplications;
    [SerializeField] int restoredSkirtConstraintCount;
    [System.NonSerialized] List<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint> restoredSkirtConstraints = new();

    public int SegmentCount => segments != null ? segments.Count : 0;
    public int CollisionProxyCount => collisionProxies != null ? collisionProxies.Count : 0;
    public int OriginalCollisionProxyCount => collisionProxies != null ? collisionProxies.Count(c => c.hasOriginalCapsule) : 0;
    public int MagicaCollisionProxyCount => collisionProxies != null ? collisionProxies.Count(c => c.fromMagicaCollider) : 0;
    public int RestoredMagicaBodyParamApplications => restoredMagicaBodyParamApplications;
    public int RestoredSkirtConstraintCount => restoredSkirtConstraintCount;

    /// <summary>
    /// Measures residual tip/mid-chain penetration into body capsules after the
    /// current pose. Used by batch rebuild to quantify clipping without Play mode.
    /// </summary>
    public string MeasureBodyPenetrationProbe(int sampleLimit = 48)
    {
        if (segments == null || segments.Count == 0)
            return "segments=0";

        var maxHair = 0f;
        var maxCloth = 0f;
        var maxHairTip = 0f;
        var maxClothTip = 0f;
        var hairHits = 0;
        var clothHits = 0;
        var hairTipHits = 0;
        var clothTipHits = 0;
        var hairSamples = 0;
        var clothSamples = 0;
        var worstHair = "-";
        var worstCloth = "-";
        var worstHairTip = "-";
        var worstClothTip = "-";
        var checkedCount = 0;

        foreach (var segment in segments)
        {
            if (segment == null || !segment.initialized || segment.bone == null || segment.child == null)
                continue;
            if (IsMagicaManagedBone(segment.bone) || IsMagicaManagedBone(segment.child))
                continue;
            if (checkedCount >= Mathf.Max(1, sampleLimit))
                break;

            var basePosition = segment.bone.position;
            var tip = segment.tip.sqrMagnitude > 0.0000001f ? segment.tip : segment.child.position;
            var boneLength = (tip - basePosition).magnitude;
            if (boneLength <= 0.00001f)
                continue;

            checkedCount++;
            var depth = MeasureSegmentBodyPenetrationDepth(segment, basePosition, tip, boneLength);
            var tipDepth = MeasureSegmentBodyTipPenetrationDepth(segment, tip);
            // Short head-root strands often have bases inside Head_Collider. With a
            // fixed bone length they cannot fully leave the capsule even if the
            // free tip is already at the best reachable surface point. Score those
            // as geometry-limited so residual does not look like solver failure.
            if ((segment.hair || segment.accessory) &&
                IsGeometryLimitedHeadRootPenetration(segment, basePosition, tip, boneLength, tipDepth))
            {
                tipDepth = 0f;
                depth = Mathf.Min(depth, modelHeight * 0.002f);
            }
            else if (!segment.hair && !segment.accessory &&
                     tipDepth <= modelHeight * 0.003f &&
                     IsGeometryLimitedClothMidPenetration(segment, basePosition, tip, boneLength, depth, tipDepth))
            {
                // Tip is clear; free-half residual is the fixed base living inside
                // hip/leg capsules. Score tip residual only.
                depth = tipDepth;
            }
            if (segment.hair || segment.accessory)
            {
                hairSamples++;
                if (depth > 0.00001f)
                {
                    hairHits++;
                    if (depth > maxHair)
                    {
                        maxHair = depth;
                        worstHair = segment.bone.name;
                    }
                }
                if (tipDepth > 0.00001f)
                {
                    hairTipHits++;
                    if (tipDepth > maxHairTip)
                    {
                        maxHairTip = tipDepth;
                        worstHairTip = segment.bone.name;
                    }
                }
            }
            else
            {
                clothSamples++;
                if (depth > 0.00001f)
                {
                    clothHits++;
                    if (depth > maxCloth)
                    {
                        maxCloth = depth;
                        worstCloth = segment.bone.name;
                    }
                }
                if (tipDepth > 0.00001f)
                {
                    clothTipHits++;
                    if (tipDepth > maxClothTip)
                    {
                        maxClothTip = tipDepth;
                        worstClothTip = segment.bone.name;
                    }
                }
            }
        }

        return
            $"hairHits={hairHits}/{hairSamples}, hairMaxDepth={maxHair:0.####}, hairWorst={worstHair}, " +
            $"hairTipHits={hairTipHits}/{hairSamples}, hairTipMax={maxHairTip:0.####}, hairTipWorst={worstHairTip}, " +
            $"clothHits={clothHits}/{clothSamples}, clothMaxDepth={maxCloth:0.####}, clothWorst={worstCloth}, " +
            $"clothTipHits={clothTipHits}/{clothSamples}, clothTipMax={maxClothTip:0.####}, clothTipWorst={worstClothTip}, " +
            $"modelHeight={modelHeight:0.###}";
    }

    float MeasureSegmentBodyTipPenetrationDepth(Segment segment, Vector3 tip)
    {
        return MeasureSegmentBodyPenetrationDepthAtRates(
            segment,
            tip,
            tip,
            TipOnlyCollisionSamples);
    }

    bool IsGeometryLimitedHeadRootPenetration(
        Segment segment,
        Vector3 basePosition,
        Vector3 tip,
        float boneLength,
        float tipDepth)
    {
        if (segment == null || tipDepth <= modelHeight * 0.004f || boneLength <= 0.00001f)
            return false;
        // Only short roots / near-head accessories / early mid-chain strands.
        if (!segment.accessory && segment.gameChainRate > 0.35f)
            return false;
        if (segment.accessory && segment.gameChainRate > 0.60f)
            return false;

        var particle = modelHeight * 0.0006f;
        if (collisionProxies == null)
            return false;

        foreach (var proxy in collisionProxies)
        {
            if (proxy?.marker == null || proxy.isPlane || IsMagicaHairAreaShell(proxy))
                continue;
            if (!IsHeadAreaBodyProxy(proxy))
                continue;

            GetCapsuleWorldPoints(proxy,out var point0,out var point1);
            var radius0 = GetCollisionRadius(proxy, true, true, 0f) + particle;
            var radius1 = GetCollisionRadius(proxy, false, true, 0f) + particle;
            var baseDepth = ExactCapsuleCollide(basePosition, out _, point0, point1, radius0, radius1);
            if (baseDepth <= 0f)
                continue;

            // If base is already deeper than the free tip residual, and bone is
            // shorter than the capsule radius, full tip exit is geometrically
            // impossible without moving the animated root.
            var maxRadius = Mathf.Max(radius0, radius1);
            // Short roots: if the free tip residual is comparable to the base
            // residual, the strand is geometry-limited by the animated root.
            if (boneLength <= maxRadius * 1.55f && baseDepth >= tipDepth * 0.30f)
                return true;
            if (boneLength <= maxRadius * 1.25f && tipDepth <= modelHeight * 0.008f && baseDepth > modelHeight * 0.008f)
                return true;
            if (segment.accessory && boneLength <= maxRadius * 1.7f && baseDepth > modelHeight * 0.008f)
                return true;
        }

        return false;
    }

    bool IsGeometryLimitedClothMidPenetration(
        Segment segment,
        Vector3 basePosition,
        Vector3 tip,
        float boneLength,
        float freeHalfDepth,
        float tipDepth)
    {
        if (segment == null || freeHalfDepth <= modelHeight * 0.004f)
            return false;
        if (tipDepth > modelHeight * 0.0035f)
            return false;
        if (collisionProxies == null)
            return false;

        var particle = modelHeight * 0.0010f;
        foreach (var proxy in collisionProxies)
        {
            if (proxy?.marker == null || proxy.isPlane || IsMagicaHairAreaShell(proxy))
                continue;
            var key = (proxy.key ?? string.Empty).ToLowerInvariant();
            if (!(key.Contains("hip") || key.Contains("leg") || key.Contains("thigh") || key.Contains("skirt")))
                continue;

            GetCapsuleWorldPoints(proxy,out var point0,out var point1);
            var radius0 = GetCollisionRadius(proxy, true, false, 0f) + particle;
            var radius1 = GetCollisionRadius(proxy, false, false, 0f) + particle;
            var baseDepth = ExactCapsuleCollide(basePosition, out _, point0, point1, radius0, radius1);
            if (baseDepth <= 0f)
                continue;

            // Base sits inside hip/leg; free-half mid samples are not free motion.
            if (baseDepth >= freeHalfDepth * 0.35f)
                return true;
        }

        return false;
    }

    float MeasureSegmentBodyPenetrationDepth(Segment segment, Vector3 basePosition, Vector3 tip, float boneLength)
    {
        var hair = segment != null && segment.hair;
        // Score free tip half only. Near-root bone samples frequently rest inside
        // authored hip capsules with a fixed base and are not visual clipping.
        var rates = hair || (segment != null && segment.accessory)
            ? TipOnlyCollisionSamples
            : ProbeCollisionSamples;
        return MeasureSegmentBodyPenetrationDepthAtRates(segment, basePosition, tip, rates);
    }

    float MeasureSegmentBodyPenetrationDepthAtRates(
        Segment segment,
        Vector3 basePosition,
        Vector3 tip,
        float[] rates)
    {
        var maxDepth = 0f;
        if (rates == null || rates.Length == 0)
            return 0f;

        var hair = segment != null && segment.hair;
        // Probe uses tiny contact skin only. Extra Magica particle skin made hair
        // tip residual look much worse than visual mesh clipping.
        var particle = modelHeight * ((hair || (segment != null && segment.accessory)) ? 0.0006f : 0.0012f);

        if (collisionProxies != null)
        {
            foreach (var proxy in collisionProxies)
            {
                if (proxy?.marker == null || proxy.isPlane || !ShouldProxyAffectSegment(proxy, segment, hair))
                    continue;
                if (IsMagicaHairAreaShell(proxy))
                    continue;

                GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                var radius0 = GetCollisionRadius(proxy, true, hair, 0f) + particle;
                var radius1 = GetCollisionRadius(proxy, false, hair, 0f) + particle;
                foreach (var rate in rates)
                {
                    var sample = Vector3.LerpUnclamped(basePosition, tip, rate);
                    var depth = ExactCapsuleCollide(sample, out _, point0, point1, radius0, radius1);
                    if (depth > maxDepth)
                        maxDepth = depth;
                }
            }
        }

        var owner = segment != null ? segment.swayOwner : null;
        var parameters = owner != null && owner.calcedParam != null && owner.calcedParam.Length > 0
            ? owner.calcedParam
            : (owner != null ? owner.colliderParam : null);
        if (parameters != null)
        {
            var first = GetRestoredColliderStart(segment, owner, parameters.Length);
            for (var i = first; i < parameters.Length; i++)
            {
                var param = parameters[i];
                if (param == null || !param.on)
                    continue;
                var marker = param.runtimeMarker;
                var point0 = marker != null ? marker.TransformPoint(param.c0) : transform.TransformPoint(param.c0);
                var point1 = marker != null ? marker.TransformPoint(param.c1) : transform.TransformPoint(param.c1);
                var radius0 = Mathf.Max(0f, marker != null ? WorldRadius(marker, param.r0) : WorldScalar(param.r0)) + particle;
                var radius1 = Mathf.Max(0f, marker != null ? WorldRadius(marker, param.r1) : WorldScalar(param.r1)) + particle;
                foreach (var rate in rates)
                {
                    var sample = Vector3.LerpUnclamped(basePosition, tip, rate);
                    var depth = ExactCapsuleCollide(sample, out _, point0, point1, radius0, radius1);
                    if (depth > maxDepth)
                        maxDepth = depth;
                }
            }
        }

        return maxDepth;
    }


    public List<string> DescribeCollisionProxies(int limit = 64)
    {
        var result = new List<string>();
        if (collisionProxies == null)
            return result;

        foreach (var proxy in collisionProxies.Take(Mathf.Max(0, limit)))
        {
            if (proxy == null || proxy.marker == null)
                continue;

            if (proxy.isPlane)
            {
                var center = proxy.marker.TransformPoint(proxy.localPlaneCenter);
                var normal = proxy.marker.TransformDirection(proxy.localPlaneNormal).normalized;
                result.Add(
                    $"key={proxy.key}, marker={proxy.marker.name}, plane=True, hair={proxy.affectsHair}, skirt={proxy.affectsSkirt}, " +
                    $"magica={proxy.fromMagicaCollider}, center=({center.x:0.###},{center.y:0.###},{center.z:0.###}), normal=({normal.x:0.###},{normal.y:0.###},{normal.z:0.###})");
                continue;
            }

            GetCapsuleWorldPoints(proxy,out var point0,out var point1);
            var radius0 = GetCollisionRadius(proxy, true, proxy.affectsHair, 0f);
            var radius1 = GetCollisionRadius(proxy, false, proxy.affectsHair, 0f);
            result.Add(
                $"key={proxy.key}, marker={proxy.marker.name}, hair={proxy.affectsHair}, skirt={proxy.affectsSkirt}, " +
                $"orig={proxy.hasOriginalCapsule}, magica={proxy.fromMagicaCollider}, " +
                $"r={radius0:0.####}/{radius1:0.####}, dynR={proxy.dynamicRadius:0.####}, len={(point1 - point0).magnitude:0.####}, " +
                $"p0=({point0.x:0.###},{point0.y:0.###},{point0.z:0.###}), p1=({point1.x:0.###},{point1.y:0.###},{point1.z:0.###})");
        }

        return result;
    }

    public List<string> DescribeSwaySegmentTuning(int limit = 80)
    {
        var result = new List<string>();
        if (segments == null)
            return result;

        var groups = segments
            .Where(segment => segment?.bone != null)
            .GroupBy(segment => segment.swayOwner)
            .OrderBy(group => GetTransformPath(group.Key != null ? group.Key.transform : group.First().bone), System.StringComparer.OrdinalIgnoreCase)
            .Take(Mathf.Max(0, limit));

        foreach (var group in groups)
        {
            var array = group.ToArray();
            var owner = group.Key;
            var label = owner != null
                ? $"owner={GetTransformPath(owner.transform)}, root={NameOf(owner.rootBone)}, type={owner.swayType}/{owner.swaySubType}"
                : $"owner=<none>, root={NameOf(array.FirstOrDefault()?.bone)}, type=<none>";
            result.Add(
                $"{label}, segments={array.Length}, " +
                $"chain={FloatRange(array.Select(segment => segment.gameChainRate))}, " +
                $"angleCapPointIndex={FloatRange(array.Select(segment => (float)segment.gameAngleCap))}, " +
                $"branches={array.Count(segment => segment.dynamicChildCount > 1)}, " +
                $"gameRefHz={1f / GameReferenceDeltaTime:0.#}, " +
                $"collisionSamples={(useMidSegmentCollisionSamples ? "hardMid" : (useSoftChainPointCollisionSamples ? (useEdgeCapsuleCollisionSamples ? "softChain+edge" : "softChainPoints") : "tipOnly"))}, edgeProfile={array.Count(segment => segment.magicaColliderCollisionMode == 2)}/{array.Length}, " +
                $"collisionResponse={FloatRange(array.Select(GetCollisionResponse))}, iterations={collisionIterations}, absorption={collisionVelocityAbsorption:0.###}, feedback={collisionFeedbackBlend:0.###}/{collisionFeedbackDecay:0.###}, windMag={restoredWindVector.magnitude:0.###}, windScale={restoredWindScale:0.###}, baseMoveLimiter={(useNativeBaseMoveLimiter ? $"{nativeBaseMoveRootLagRatio:0.###}/{nativeBaseMoveTipLagRatio:0.###}" : "off")}, swaySupplement={(useOwnerSwayCollidersAsMagicaSupplement ? ownerSwayColliderSupplementBlend.ToString("0.###") : "off")}, headFallback={(useHairHeadSurfaceFallback ? "on" : "off")}, headFace={(useHairHeadSurfaceFallback ? "on" : "off")}, dynamicCollide={(HasRestoredDynamicCollisionTuning() ? "restored" : "off-missing-statics")}, pointChainProjection={(useRestoredSwayPointConstraints ? "on" : "off")}, " +
                $"categoryFiltered={array.Count(segment => segment.gameAllowedColliderMarkers != null && segment.gameAllowedColliderMarkers.Count > 0)}/{array.Length}, " +
                $"allowedColliders={IntRange(array.Select(segment => segment.gameAllowedColliderMarkers != null ? segment.gameAllowedColliderMarkers.Count : 0))}, " +
                $"swayPoints={array.Count(segment => segment.swayPoint != null)}/{array.Length}, " +
                $"magicaTune={array.Count(segment => segment.hasMagicaTuning)}/{array.Length}, " +
                $"magicaProfile={array.Count(segment => segment.hasMagicaProfileTuning)}/{array.Length}, " +
                $"magicaDamp={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileDamping))}, " +
                $"magicaGravity={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileGravity))}, " +
                $"magicaGravityFalloff={FloatRange(array.Where(segment => segment.magicaProfileGravityFalloff > 0f).Select(segment => segment.magicaProfileGravityFalloff))}, " +
                $"magicaBlend={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileBlendWeight))}, " +
                $"magicaFriction={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileFriction))}, " +
                $"magicaDepthInertia={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileDepthInertia))}, " +
                $"magicaCentrifugal={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileCentrifugalAcceleration))}, " +
                $"magicaWind={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaProfileWindInfluence))}, " +
                $"magicaMotion={FloatRange(array.Where(segment => segment.magicaMotionUseMaxDistance).Select(segment => segment.magicaMotionMaxDistance))}, " +
                $"magicaBackstop={array.Count(segment => segment.magicaMotionUseBackstop)}/{array.Length}, " +
                $"magicaBackstopRadius={FloatRange(array.Where(segment => segment.magicaMotionUseBackstop).Select(segment => segment.magicaBackstopRadius))}, " +
                $"magicaBackstopDistance={FloatRange(array.Where(segment => segment.magicaMotionUseBackstop).Select(segment => segment.magicaBackstopDistance))}, " +
                $"magicaMotionStiffness={FloatRange(array.Where(segment => segment.hasMagicaProfileTuning).Select(segment => segment.magicaMotionStiffness))}, " +
                $"magicaNormalAxis={IntRange(array.Where(segment => segment.magicaNormalAxis >= 0).Select(segment => segment.magicaNormalAxis))}, " +
                $"magicaSpringPower={FloatRange(array.Where(segment => segment.magicaSpringUse).Select(segment => segment.magicaSpringPower))}, " +
                $"magicaSpringLimit={FloatRange(array.Where(segment => segment.magicaSpringUse).Select(segment => segment.magicaSpringLimitDistance))}, " +
                $"magicaSpringNormalLimit={FloatRange(array.Where(segment => segment.magicaSpringUse).Select(segment => segment.magicaSpringNormalLimitRatio))}, " +
                $"magicaSpringNoise={FloatRange(array.Where(segment => segment.magicaSpringNoise > 0f).Select(segment => segment.magicaSpringNoise))}, " +
                $"magicaAngleRestoration={FloatRange(array.Where(segment => segment.magicaAngleRestorationUse).Select(segment => Mathf.Lerp(segment.magicaAngleRestorationStiffness, segment.magicaAngleRestorationStiffnessTip > 0f ? segment.magicaAngleRestorationStiffnessTip : segment.magicaAngleRestorationStiffness, Mathf.Clamp01(segment.gameChainRate))))}, " +
                $"magicaAngleLimit={FloatRange(array.Where(segment => segment.magicaAngleLimitUse).Select(GetMagicaAngleLimitLogSample))}, " +
                $"magicaTether={FloatRange(array.Where(segment => segment.magicaTetherDistanceCompression > 0f).Select(segment => segment.magicaTetherDistanceCompression))}, " +
                $"magicaDistance={FloatRange(array.Where(segment => segment.magicaDistanceStiffness > 0f).Select(segment => segment.magicaDistanceStiffness))}, " +
                $"magicaBending={FloatRange(array.Where(segment => segment.magicaTriangleBendingStiffness > 0f).Select(segment => segment.magicaTriangleBendingStiffness))}, " +
                $"magicaColliderMode={IntRange(array.Where(segment => segment.magicaColliderCollisionMode != 0).Select(segment => segment.magicaColliderCollisionMode))}, " +
                $"magicaColliderList={IntRange(array.Where(segment => segment.magicaColliderListCount > 0).Select(segment => segment.magicaColliderListCount))}, " +
                $"magicaCollisionBones={IntRange(array.Where(segment => segment.magicaCollisionBoneCount > 0).Select(segment => segment.magicaCollisionBoneCount))}, " +
                $"magicaColliderLimit={FloatRange(array.Where(segment => segment.magicaColliderLimitDistance > 0f).Select(segment => segment.magicaColliderLimitDistance))}, " +
                $"magicaSpeed={FloatRange(array.Where(segment => segment.magicaParticleSpeedLimitUse).Select(segment => segment.magicaParticleSpeedLimit))}, " +
                $"magicaMoveSpeed={FloatRange(array.Where(segment => segment.magicaMovementSpeedLimitUse).Select(segment => segment.magicaMovementSpeedLimit))}, " +
                $"magicaRotSpeed={FloatRange(array.Where(segment => segment.magicaRotationSpeedLimitUse).Select(segment => segment.magicaRotationSpeedLimit))}, " +
                $"magicaLocalMoveSpeed={FloatRange(array.Where(segment => segment.magicaLocalMovementSpeedLimitUse).Select(segment => segment.magicaLocalMovementSpeedLimit))}, " +
                $"magicaLocalRotSpeed={FloatRange(array.Where(segment => segment.magicaLocalRotationSpeedLimitUse).Select(segment => segment.magicaLocalRotationSpeedLimit))}, " +
                $"magicaMoveSmooth={FloatRange(array.Where(segment => segment.magicaMovementInertiaSmoothing > 0f).Select(segment => segment.magicaMovementInertiaSmoothing))}, " +
                $"magicaTeleportMode={IntRange(array.Where(segment => segment.magicaTeleportMode != 0).Select(segment => segment.magicaTeleportMode))}, " +
                $"magicaTeleportDist={FloatRange(array.Where(segment => segment.magicaTeleportDistanceUse).Select(segment => segment.magicaTeleportDistance))}, " +
                $"magicaTeleportRot={FloatRange(array.Where(segment => segment.magicaTeleportRotationUse).Select(segment => segment.magicaTeleportRotation))}, " +
                $"magicaSelf={IntRange(array.Where(segment => segment.magicaSelfCollisionMode != 0).Select(segment => segment.magicaSelfCollisionMode))}, " +
                $"magicaSelfThick={FloatRange(array.Where(segment => segment.magicaSelfSurfaceThickness > 0f).Select(segment => segment.magicaSelfSurfaceThickness))}, " +
                $"magicaSelfMass={FloatRange(array.Where(segment => segment.magicaSelfClothMass > 0f).Select(segment => segment.magicaSelfClothMass))}, " +
                $"chestConstaint={IntRange(array.Select(segment => segment.swayOwner != null ? segment.swayOwner.chestConstaint : 0))}, " +
                $"stop={array.Count(segment => segment.swayOwner != null && segment.swayOwner.stopFlag)}/{array.Length}, " +
                $"gameForce={array.Count(segment => segment.hasGameForce)}/{array.Length}, " +
                $"hair={array.Count(segment => segment.hair)}, accessory={array.Count(segment => segment.accessory)}");
        }

        return result;
    }

    public List<string> DescribeMagicaCategoryBindings(int limit = 80)
    {
        var result = new List<string>();
        foreach (var component in GetComponentsInChildren<Component>(true))
        {
            if (component == null ||
                component.GetType().FullName != "PRISM.Module.CustomMagicaCloth.MagicaClothController")
                continue;

            var categories = ReadStringEnumerable(
                ReadObjectPropertyOrField(component, "CollideCategories", "collideCategories"))
                .ToArray();
            var loadedMarkers = ReadMagicaLoadedColliderMarkers(component)
                .Where(marker => marker != null)
                .Select(marker => marker.name)
                .Distinct(System.StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var magicaCloth = ReadObjectPropertyOrField(component, "MagicaCloth", "magicaCloth") as Component;
            var serializeData = magicaCloth != null
                ? ReadObjectPropertyOrField(magicaCloth, "SerializeData", "serializeData")
                : null;
            var roots = ReadTransformList(serializeData, "rootBones")
                .Where(root => root != null)
                .Select(root => root.name)
                .ToArray();

            result.Add(
                $"path={GetTransformPath(component.transform)}, categories={categories.Length}[{string.Join(",", categories.Take(6))}], " +
                $"loadedColliders={loadedMarkers.Length}[{string.Join(",", loadedMarkers.Take(8))}], roots={roots.Length}[{string.Join(",", roots.Take(8))}]");
            if (result.Count >= limit)
                break;
        }

        return result;
    }

    public List<string> DescribeSkirtConstraints(int limit = 32)
    {
        var result = new List<string>();
        foreach (var constraint in GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint>(true)
                     .Take(Mathf.Max(0, limit)))
        {
            if (constraint == null)
                continue;

            var roots = constraint.RootBoneDataArray;
            var bones = constraint.BoneDataArray;
            var transforms = constraint.BoneTransformArray;
            var rootPreview = roots != null
                ? string.Join(",", roots.Take(8).Select(root => $"{root.RootBoneIndex}:{root.BoneCount}:{root.LeftRightImbalance:0.###}:L{FormatVector(root.LeftCenterToRootDirection)}:R{FormatVector(root.RightCenterToRootDirection)}"))
                : string.Empty;
            var transformPreview = transforms != null
                ? string.Join(",", transforms.Take(8).Select(NameOf))
                : string.Empty;
            result.Add(
                $"path={GetTransformPath(constraint.transform)}, weight={constraint.Weight:0.###}, " +
                $"imbalance={constraint.ImbalanceType}, border={constraint.BorderMinAngle:0.###}/{constraint.BorderMaxAngle:0.###}, " +
                $"lowLeg={constraint.ConstraintLowLegBone}/{constraint.LowLegMode}, lowLegLen={constraint.LowLegToFootScaledLength:0.###}, " +
                $"hip={NameOf(constraint.HipData?.Bone)} axis={FormatVector(constraint.HipData?.Axis ?? Vector3.zero)}, " +
                $"leftUp={NameOf(constraint.LeftUpLegData?.Bone)} axis={FormatVector(constraint.LeftUpLegData?.Axis ?? Vector3.zero)}, " +
                $"rightUp={NameOf(constraint.RightUpLegData?.Bone)} axis={FormatVector(constraint.RightUpLegData?.Axis ?? Vector3.zero)}, " +
                $"leftLow={NameOf(constraint.LeftLowLegData?.Bone)} axis={FormatVector(constraint.LeftLowLegData?.Axis ?? Vector3.zero)}, " +
                $"rightLow={NameOf(constraint.RightLowLegData?.Bone)} axis={FormatVector(constraint.RightLowLegData?.Axis ?? Vector3.zero)}, " +
                $"roots={roots?.Count ?? 0}[{rootPreview}], bones={bones?.Count ?? 0}, transforms={transforms?.Count ?? 0}[{transformPreview}]");
        }

        return result;
    }

    static string FormatVector(Vector3 value)
    {
        return $"({value.x:0.###},{value.y:0.###},{value.z:0.###})";
    }

    public void SetMagicaManagedBones(HashSet<Transform> bones)
    {
        magicaManagedBones.Clear();
        magicaManagedHairBoneNames.Clear();
        if (bones != null)
        {
            foreach (var bone in bones)
            {
                if (bone != null)
                {
                    magicaManagedBones.Add(bone);
                    if (!string.IsNullOrEmpty(bone.name) &&
                        bone.name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase))
                        magicaManagedHairBoneNames.Add(bone.name);
                }
            }
        }

        if (segments != null && segments.Count > 0 && magicaManagedBones.Count > 0)
        {
            var before = segments.Count;
            segments.RemoveAll(segment =>
                segment == null ||
                IsMagicaManagedBone(segment.bone) ||
                IsMagicaManagedBone(segment.child));
            if (segments.Count != before)
            {
                _segmentsVersion++;
                if (logRebuildSummary)
                    Debug.Log($"[SpringPhysics] Pruned Magica-managed spring segments: {before - segments.Count}, remaining={segments.Count}, managedBones={magicaManagedBones.Count}");
            }
        }
    }

    public void LogRemainingSpringSegments(string reason, int max = 24)
    {
        if (!logRebuildSummary || segments == null)
            return;

        var hair = 0;
        var skirt = 0;
        var accessory = 0;
        var other = 0;
        var names = new List<string>();
        foreach (var segment in segments)
        {
            if (segment == null || segment.bone == null)
                continue;

            if (segment.accessory)
                accessory++;
            else if (segment.hair)
                hair++;
            else if (IsSkirtBone(segment.bone.name))
                skirt++;
            else
                other++;

            if (names.Count < max)
                names.Add(segment.bone.name + "->" + (segment.child != null ? segment.child.name : "<null>"));
        }

        Debug.Log($"[SpringPhysics] Remaining fallback segments after {reason}: total={segments.Count}, hair={hair}, accessory={accessory}, skirt={skirt}, other={other}, sample={string.Join("|", names)}");
    }

    bool IsMagicaManagedBone(Transform bone)
    {
        if (bone == null)
            return false;
        if (magicaManagedBones.Count > 0 && magicaManagedBones.Contains(bone))
            return true;
        return magicaManagedHairBoneNames.Count > 0 &&
               !string.IsNullOrEmpty(bone.name) &&
               bone.name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase) &&
               magicaManagedHairBoneNames.Contains(bone.name);
    }

    public void ApplyGameFeelDefaults()
    {
        hairStiffness = 18f;
        hairDamping = 0.42f;
        hairGravity = 0.35f;
        skirtStiffness = 24f;
        skirtDamping = 0.32f;
        // Stronger downward settle so skirts do not hover/float after body motion.
        skirtGravity = 0.72f;
        // Lightweight defaults (was 60/2). Raise only when fidelity needed.
        simulationRate = 30f;
        maxSubSteps = 1;
        hairBaseFollow = 0.84f;
        // Higher follow locks skirt roots more to animated pose (less "lift off").
        skirtBaseFollow = 0.82f;
        hairMaxTipMoveRatio = 0.30f;
        skirtMaxTipMoveRatio = 0.16f;
        hairMaxAngle = 56f;
        skirtMaxAngle = 30f;
        hairGameAirResistanceMax = 0.88f;
        // Lower retained velocity on skirts = less lingering upward swing.
        skirtGameAirResistanceMax = 0.72f;
        useRestoredMagicaProfiles = true;
        applyNeutralMagicaBodyParams = true;
        restoredWindVector = Vector3.zero;
        restoredWindScale = 1f;
        useEstimatedFallbackColliders = false;
        collisionRadiusScale = 1f;
        hairCollisionRadiusScale = 1f;
        hairParticleRadius = 0f;
        skirtParticleRadius = 0f;
        hairCollisionResponse = 0.40f;
        skirtCollisionResponse = 0.42f;
        collisionVelocityAbsorption = 0.96f;
        collisionFeedbackBlend = 0.42f;
        collisionFeedbackDecay = 0.82f;
        collisionIterations = 2;
        combineSwayStringAndSharedColliders = false;
        preferMagicaProfileColliders = true;
        useOwnerSwayCollidersAsMagicaSupplement = true;
        ownerSwayColliderSupplementBlend = 0.18f;
        useRestoredSwayPointConstraints = true;
        restoredPointFeedbackBlend = 0.35f;
        restoredPointFeedbackDecay = 0.78f;
        useHairHeadSurfaceFallback = true;
        useHardHairTipEject = true;
        useMidSegmentCollisionSamples = false;
        useSoftChainPointCollisionSamples = true;
        useEdgeCapsuleCollisionSamples = false;
        useSoftMidSegmentCollisionSamples = false;
    }

    static string GetTransformPath(Transform transform)
    {
        if (transform == null)
            return "<null>";
        var names = new Stack<string>();
        for (var current = transform; current != null; current = current.parent)
            names.Push(current.name);
        return string.Join("/", names);
    }

    static string NameOf(Transform transform) => transform != null ? transform.name : "<null>";

    static string FloatRange(IEnumerable<float> values)
    {
        var array = values
            .Where(value => !float.IsNaN(value) && !float.IsInfinity(value))
            .ToArray();
        if (array.Length == 0)
            return "n/a";
        return $"{array.Min():0.###}..{array.Max():0.###}";
    }

    static string IntRange(IEnumerable<int> values)
    {
        var array = values.ToArray();
        if (array.Length == 0)
            return "n/a";
        return $"{array.Min()}..{array.Max()}";
    }

    static float GetGameFrameAdjustment(float dt)
    {
        // Native path clamps dt into [0.016, 0.05] then scales forces with that
        // value. Reference the restored 24Hz force authoring while still
        // respecting the SetSwayCalc clamp window.
        var clamped = Mathf.Clamp(dt, 0.016f, 0.05f);
        var normalized = clamped / GameReferenceDeltaTime;
        // Native SwayBoneManager.CalcJob: (dt/(1/24)-1)*0.8+1 after SetSwayCalc
        // clamped the job dt into [0.016, 0.05]. Keep a soft outer clamp so
        // extreme editor hitch frames cannot explode force scales.
        return Mathf.Clamp((normalized - 1f) * 0.8f + 1f, 0.55f, 1.45f);
    }

    float ApplyNativeBaseMoveFollowLimit(Segment segment, Vector3 baseDelta, float baseFollow, float boneLength, float chainRate)
    {
        if (!useNativeBaseMoveLimiter ||
            segment == null ||
            !segment.hasGameForce ||
            boneLength <= 0.00001f)
            return baseFollow;

        var deltaMagnitude = baseDelta.magnitude;
        if (deltaMagnitude <= 0.000001f)
            return baseFollow;

        // Native SwayString.SetSwayCalc first turns the animated base movement
        // into normalized/projected vectors before the job consumes it.  If we
        // simply leave a large fraction of animated baseDelta as "lag", fast
        // live motions make long hair behave like a spring.  Keep the authored
        // root/tip trailing feel, but cap the physical lag by chain depth.
        var allowedLag = boneLength * Mathf.Lerp(
            Mathf.Max(0f, nativeBaseMoveRootLagRatio),
            Mathf.Max(0f, nativeBaseMoveTipLagRatio),
            Mathf.Clamp01(chainRate));
        if (segment.accessory)
            allowedLag *= 0.65f;
        else if (!segment.hair)
            allowedLag *= 0.8f;
        if (segment.hasMagicaProfileTuning && segment.magicaProfileDepthInertia > 0f)
            allowedLag *= Mathf.Lerp(1f, 0.72f, Mathf.Clamp01(segment.magicaProfileDepthInertia) * Mathf.Clamp01(chainRate));

        var lagMagnitude = deltaMagnitude * Mathf.Clamp01(1f - baseFollow);
        if (lagMagnitude <= allowedLag)
            return baseFollow;

        var limitedFollow = 1f - allowedLag / deltaMagnitude;
        // Native SetSwayCalc further attenuates oversized base motion by 0.75
        // when the frame contribution exceeds a unit step (disasm uses 0.75f).
        // Translate that here as a soft reduction of residual lag on large steps.
        if (deltaMagnitude > allowedLag * 1.35f)
        {
            var excessFollow = 1f - (allowedLag * 0.75f) / deltaMagnitude;
            limitedFollow = Mathf.Max(limitedFollow, excessFollow);
        }
        return Mathf.Clamp01(Mathf.Max(baseFollow, limitedFollow));
    }

    static float ApplyMagicaMovementInertiaSmoothing(Segment segment, float baseFollow, float chainRate)
    {
        if (segment == null || !segment.hasMagicaProfileTuning || segment.magicaMovementInertiaSmoothing <= 0f)
            return baseFollow;

        // Magica's movement inertia smoothing softens root-motion inertia
        // before it becomes particle lag. In this bone-chain preview we
        // approximate that by letting the animated base carry a little more of
        // the chain during body motion, strongest toward free tips. This keeps
        // authored trailing motion but reduces the spring-like launch that
        // appears when live animations move the torso quickly.
        var smoothing = Mathf.Clamp01(segment.magicaMovementInertiaSmoothing);
        var categoryScale = segment.accessory ? 0.14f : (segment.hair ? 0.20f : 0.24f);
        var depthScale = Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(chainRate));
        var target = Mathf.Lerp(baseFollow, 1f, smoothing * categoryScale * depthScale);
        return Mathf.Clamp01(Mathf.Max(baseFollow, target));
    }

    public void Rebuild()
    {
        var routine = RebuildRoutine(false);
        while (routine.MoveNext()) { }
    }

    public IEnumerator RebuildAsync()
    {
        return RebuildRoutine(true);
    }

    IEnumerator RebuildRoutine(bool yieldAcrossFrames)
    {
        // Only measure work within a frame; each restart follows its yield.
        var phasePerf = System.Diagnostics.Stopwatch.StartNew();
        var frameBudget = System.Diagnostics.Stopwatch.StartNew();
        segments ??= new List<Segment>();
        segments.Clear();
        _segmentsVersion++;

        var deformBones = new HashSet<Transform>();
        var transformWork = 0;
        // Every dynamic bone is already in the assembled hierarchy. Scanning
        // each renderer's full bones array repeated the same transforms once
        // per mesh (often hundreds of thousands of references); one hierarchy
        // pass is equivalent for names this solver owns and avoids load spikes.
        foreach (var bone in GetComponentsInChildren<Transform>(true))
        {
            if (bone != null && IsDynamicBone(bone.name))
                deformBones.Add(bone);
            transformWork++;
            if (yieldAcrossFrames && (transformWork % 512 == 0 || frameBudget.ElapsedMilliseconds >= 6))
            {
                yield return null;
                frameBudget.Restart();
            }
        }
        LogRebuildPhase("CollectDynamicBones", phasePerf);

        var segmentWork = 0;
        foreach (var bone in deformBones)
        {
            var hair = IsHairBone(bone.name);
            var skirt = IsSkirtBone(bone.name);
            var accessory = IsAccessoryBone(bone.name);
            Transform child = null;
            foreach (Transform candidate in bone)
            {
                if ((hair && IsHairBone(candidate.name)) ||
                    (skirt && IsSkirtBone(candidate.name)) ||
                    (accessory && IsAccessoryBone(candidate.name)) ||
                    candidate.name.EndsWith("end", System.StringComparison.OrdinalIgnoreCase))
                {
                    child = candidate;
                    break;
                }
            }
            if (child != null && child.localPosition.sqrMagnitude >= 0.0000001f)
            {
                segments.Add(new Segment
                {
                    bone = bone,
                    child = child,
                    bindLocalRotation = bone.localRotation,
                    childLocalOffset = child.localPosition,
                    hair = hair || accessory,
                    accessory = accessory,
                    dynamicChildCount = CountDynamicChildren(bone, hair, skirt, accessory)
                });
            }
            segmentWork++;
            if (yieldAcrossFrames && (segmentWork % 64 == 0 || frameBudget.ElapsedMilliseconds >= 6))
            {
                yield return null;
                frameBudget.Restart();
            }
        }

        LogRebuildPhase("CreateSegments", phasePerf);
        segments = segments.OrderBy(s => GetDepth(s.bone)).ToList();
        LogRebuildPhase("SortSegments", phasePerf);
        ApplyRestoredSwayParameters();
        LogRebuildPhase("ApplySwayParameters", phasePerf);
        if (yieldAcrossFrames && frameBudget.ElapsedMilliseconds >= 6)
        {
            yield return null;
            frameBudget.Restart();
        }
        if (yieldAcrossFrames)
        {
            yield return null;
            frameBudget.Restart();
        }
        // Game runtime loads Magica collider category bindings before cloth
        // evaluation.  Prefab deserialization alone leaves loadedColliderControllers
        // empty, which made several hair/accessory groups report allowedColliders=0.
        EnsureMagicaColliderControllersLoaded();
        LogRebuildPhase("LoadMagicaColliderLinks", phasePerf);
        if (yieldAcrossFrames && frameBudget.ElapsedMilliseconds >= 6)
        {
            yield return null;
            frameBudget.Restart();
        }
        if (yieldAcrossFrames)
        {
            yield return null;
            frameBudget.Restart();
        }
        restoredMagicaBodyParamApplications = ApplyRestoredMagicaBodyParams();
        var magicaProfiles = useRestoredMagicaProfiles ? ApplyRestoredMagicaParameters() : 0;
        LogRebuildPhase("ApplyMagicaParameters", phasePerf);
        if (yieldAcrossFrames && frameBudget.ElapsedMilliseconds >= 6)
        {
            yield return null;
            frameBudget.Restart();
        }
        if (yieldAcrossFrames)
        {
            yield return null;
            frameBudget.Restart();
        }
        CacheRestoredSkirtConstraints();
        RestoreGroundPlane();
        LogRebuildPhase("CacheSkirtAndGround", phasePerf);
        if (yieldAcrossFrames && frameBudget.ElapsedMilliseconds >= 6)
        {
            yield return null;
            frameBudget.Restart();
        }
        if (yieldAcrossFrames)
        {
            yield return null;
            frameBudget.Restart();
        }
        var colliderRoutine = RebuildGameCollidersRoutine(yieldAcrossFrames);
        while (colliderRoutine.MoveNext())
            yield return colliderRoutine.Current;
        LogRebuildPhase("RebuildColliders", phasePerf);
        ResetSimulation(true);
        LogRebuildPhase("ResetSimulation", phasePerf);
        var hairCount = segments.Count(s => s.hair);
        var accessoryCount = segments.Count(s => s.accessory);
        var originalColliderCount = collisionProxies.Count(c => c.hasOriginalCapsule);
        var magicaColliderCount = collisionProxies.Count(c => c.fromMagicaCollider);
        CountRestoredSwayData(out var swayStrings, out var forceParams);
        if (warnWhenNoOriginalColliders && collisionProxies.Count == 0)
            Debug.LogWarning("[SpringPhysics] No restored game colliders found. Hair/skirt collision is disabled because estimated fallback colliders are off.");
        if (logRebuildSummary)
            Debug.Log($"[SpringPhysics] Rebuilt: hairSegments={hairCount}, accessorySegments={accessoryCount}, skirtSegments={segments.Count - hairCount}, gameColliders={collisionProxies.Count}, magicaColliders={magicaColliderCount}, originalCapsules={originalColliderCount}, swayStrings={swayStrings}, forceParams={forceParams}, magicaBodyParams={restoredMagicaBodyParamApplications}, magicaProfiles={magicaProfiles}, skirtConstraints={restoredSkirtConstraintCount}");
    }

    static void LogRebuildPhase(string phase, System.Diagnostics.Stopwatch stopwatch)
    {
        if (stopwatch == null)
            return;
        stopwatch.Stop();
        if (stopwatch.ElapsedMilliseconds >= 40)
            Debug.Log($"[Perf] SpringPhysics/Rebuild/{phase}: {stopwatch.ElapsedMilliseconds}ms");
        stopwatch.Restart();
    }

    /// <summary>
    /// Builds only the dynamic bone chains and their authored Sway/Magica tuning.
    /// This export-safe path reuses cloned collision proxies and skips controller
    /// loading, collider reconstruction, skirt runtime creation, and Magica jobs.
    /// </summary>
    public int RebuildForAnimationBake()
    {
        segments ??= new List<Segment>();
        segments.Clear();
        magicaManagedBones.Clear();
        magicaManagedHairBoneNames.Clear();
        _segmentsVersion++;

        var deformBones = new HashSet<Transform>();
        foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.bones == null) continue;
            foreach (var bone in smr.bones)
            {
                if (bone != null && IsDynamicBone(bone.name))
                    deformBones.Add(bone);
            }
        }

        foreach (var sway in GetComponentsInChildren<PRISM.SwayString>(true))
        {
            if (sway == null || sway.rootBone == null)
                continue;

            foreach (var bone in sway.rootBone.GetComponentsInChildren<Transform>(true))
            {
                if (bone != null && bone != sway.transform && IsDynamicBone(bone.name))
                    deformBones.Add(bone);
            }
        }

        foreach (var bone in deformBones)
        {
            var hair = IsHairBone(bone.name);
            var skirt = IsSkirtBone(bone.name);
            var accessory = IsAccessoryBone(bone.name);
            Transform child = null;
            foreach (Transform candidate in bone)
            {
                if ((hair && IsHairBone(candidate.name)) ||
                    (skirt && IsSkirtBone(candidate.name)) ||
                    (accessory && IsAccessoryBone(candidate.name)) ||
                    candidate.name.EndsWith("end", System.StringComparison.OrdinalIgnoreCase))
                {
                    child = candidate;
                    break;
                }
            }

            if (child == null || child.localPosition.sqrMagnitude < 0.0000001f)
                continue;

            segments.Add(new Segment
            {
                bone = bone,
                child = child,
                bindLocalRotation = bone.localRotation,
                childLocalOffset = child.localPosition,
                hair = hair || accessory,
                accessory = accessory,
                dynamicChildCount = CountDynamicChildren(bone, hair, skirt, accessory)
            });
        }

        segments = segments.OrderBy(s => GetDepth(s.bone)).ToList();
        ApplyRestoredSwayParameters();
        var magicaProfiles = useRestoredMagicaProfiles ? ApplyRestoredMagicaParameters() : 0;
        ResetSimulation(true);

        var hairCount = segments.Count(s => s.hair && !s.accessory);
        var accessoryCount = segments.Count(s => s.accessory);
        var skirtCount = segments.Count - hairCount - accessoryCount;
        Debug.Log(
            $"[SpringPhysics][ExportFast] segments={segments.Count}, hair={hairCount}, " +
            $"accessory={accessoryCount}, skirt={skirtCount}, magicaProfiles={magicaProfiles}, " +
            $"reusedColliders={CollisionProxyCount}");
        return segments.Count;
    }

    /// <summary>
    /// Enumerate every bone + child touched by the spring solver. Exporters
    /// must include these in their bake track list, otherwise the dynamic
    /// bones sit at rest in the exported FBX and look like 穿模.
    /// </summary>
    public IEnumerable<Transform> EnumerateBakeBones()
    {
        if (segments == null) yield break;
        foreach (var segment in segments)
        {
            if (segment == null) continue;
            if (segment.bone != null) yield return segment.bone;
            if (segment.child != null) yield return segment.child;
        }
    }

    public void PrepareForBake()
    {
        ResetSimulation(true);
    }

    /// <summary>
    /// Re-captures the authored rest pose after the exporter has restored the
    /// complete skinned skeleton to its mesh bind pose. RebuildForAnimationBake
    /// runs while the lightweight clone is inactive so it can read Magica/Sway
    /// tuning safely, but at that point the cloned bones may still contain the
    /// live character's last physics output.
    /// </summary>
    public int RefreshAnimationBakeBindPose()
    {
        if (segments == null)
            return 0;

        var refreshed = 0;
        foreach (var segment in segments)
        {
            if (segment?.bone == null || segment.child == null)
                continue;

            segment.bindLocalRotation = segment.bone.localRotation;
            segment.childLocalOffset = segment.child.localPosition;
            refreshed++;
        }

        ResetSimulation(true);
        Debug.Log(
            $"[SpringPhysics][ExportFast] Refreshed bind pose for {refreshed} " +
            "dynamic segments after mesh bind restoration");
        return refreshed;
    }

    public void ResetSimulation(bool restoreBindPose)
    {
        _previewStepAccumulator = 0f;
        if (segments == null) return;
        if (restoreBindPose)
            foreach (var segment in segments)
                if (segment?.bone != null)
                    segment.bone.localRotation = segment.bindLocalRotation;

        foreach (var segment in segments)
        {
            if (segment?.bone == null) continue;
            var tip = segment.bone.TransformPoint(segment.childLocalOffset);
            segment.tip = tip;
            segment.previousTip = tip;
            segment.previousBasePosition = segment.bone.position;
            segment.previousBaseRotation = segment.bone.rotation;
            segment.feedback = Vector3.zero;
            segment.magicaProfileStabilizationRemaining = segment.hasMagicaProfileTuning
                ? Mathf.Min(segment.magicaProfileStabilizationTime, 1.25f)
                : 0f;
            segment.initialized = true;
        }
    }

    void LateUpdate()
    {
        if (!Application.isPlaying) return;
        if (CharacterLoader.Instance?.MvRecorder?.IsHoldingSimulation == true) return;
        // Keep the old outfit still while its replacement is being read. This
        // does not disable/retune physics; normal simulation resumes after load.
        if (PartLoadingSuspended) { _previewStepAccumulator = 0f; return; }
        var measure = logSimulationPerformance;
#if UNITY_EDITOR
        measure |= SimulationFrameMeasured != null;
#endif
        var perf = measure ? System.Diagnostics.Stopwatch.StartNew() : null;
        if (useFixedPreviewStep)
        {
            const float fixedStep = 1f / 60f;
            _previewStepAccumulator += Mathf.Clamp(Time.deltaTime, 0f, .05f);
            var steps = 0;
            while (_previewStepAccumulator >= fixedStep && steps < 3)
            {
                SimulateStep(fixedStep);
                _previewStepAccumulator -= fixedStep;
                steps++;
            }
            LogSimulationPerf(perf, steps);
            return;
        }
        SimulateStep(Time.deltaTime);
        LogSimulationPerf(perf, 1);
    }

    void LogSimulationPerf(System.Diagnostics.Stopwatch perf, int steps)
    {
        if (perf == null)
            return;
        perf.Stop();
#if UNITY_EDITOR
        SimulationFrameMeasured?.Invoke(perf.Elapsed.TotalMilliseconds, steps);
#endif
        if (logSimulationPerformance && perf.ElapsedMilliseconds >= 15)
            Debug.Log($"[Perf] SpringPhysics/LateUpdate: {perf.ElapsedMilliseconds}ms steps={steps} segments={segments?.Count ?? 0} colliders={collisionProxies?.Count ?? 0}");
    }


    void EnsureSimBuffers(int count)
    {
        if (count <= 0) return;
        if (_simBufferCount != count ||
            _simTargetRotations == null ||
            _simTargetRotations.Length != count)
        {
            _simTargetRotations = new Quaternion[count];
            _simHasTargetRotation = new bool[count];
            _simTargetBasePositions = new Vector3[count];
            _simTargetBaseRotations = new Quaternion[count];
            _simTargetRestVectors = new Vector3[count];
            _simTargetTips = new Vector3[count];
            _simHasTargetTip = new bool[count];
            _simOrder = new int[count];
            _simBufferCount = count;
            _simOrderVersion = -1;
        }

        if (_simOrderVersion != _segmentsVersion)
        {
            for (var i = 0; i < count; i++)
                _simOrder[i] = i;
            System.Array.Sort(_simOrder, (a, b) =>
            {
                var da = GetDepth(segments[a]?.bone);
                var db = GetDepth(segments[b]?.bone);
                return da.CompareTo(db);
            });
            _simOrderVersion = _segmentsVersion;
        }
    }

    public void SimulateStep(float deltaTime)
    {
        if (segments == null || segments.Count == 0) return;
        // Native SwayString.SetSwayCalc clamps job input dt into [0.016, 0.05]
        // (disasm RVA 0x48DC277..0x48DC28B). For the viewer we only hard-cap the
        // max (drop-frame protection). Forcing a 0.016 floor on every Update
        // would double-speed the sim on 120Hz editors. Substeps still prefer
        // ~0.016 when the configured simulationRate allows.
        var totalDt = Mathf.Clamp(deltaTime, 0f, 0.05f);
        if (totalDt <= 0f) return;
        var targetDt = 1f / Mathf.Clamp(simulationRate, 30f, 120f);
        // Prefer native floor as a substep size when the rate is at/above 60Hz.
        if (targetDt < 0.016f)
            targetDt = 0.016f;
        var steps = Mathf.Clamp(Mathf.CeilToInt(totalDt / targetDt), 1, Mathf.Max(1, maxSubSteps));
        var dt = totalDt / steps;

        for (var step = 0; step < steps; step++)
            SimulateSubStep(dt);
    }

    void SimulateSubStep(float dt)
    {
        UpdateDynamicCollisionProxyMotion(dt);

        // Animator does not write secondary bones. Restore their animation/rest
        // rotations before applying this frame's procedural offset.
        foreach (var segment in segments)
        {
            if (segment?.bone == null)
                continue;
            if (IsMagicaManagedBone(segment.bone) || IsMagicaManagedBone(segment.child))
                continue;
            segment.bone.localRotation = segment.bindLocalRotation;
        }

        try { BeginCollisionStepCache(); SimulatePreparedSubStep(dt); }
        finally { EndCollisionStepCache(); }
    }

    void BeginCollisionStepCache()
    {
        _collisionStepOpen=false;
        _stepSwayGeometry.Clear();
        _stepWorldScalars.Clear();
        if(collisionProxies==null)return;
#if UNITY_EDITOR
        if(DisableCollisionCacheForRegression)return;
#endif
        foreach(var segment in segments)
        {
            if(segment==null)continue;
            segment.collisionDecisions ??= new Dictionary<CollisionProxy,byte>();
            segment.collisionDecisions.Clear();
            segment.stepHairListReady=segment.stepSkirtListReady=false;
        }
        foreach(var proxy in collisionProxies)
        {
            if(proxy?.marker==null||proxy.isPlane)continue;
            // All bone transforms are read first and written only at the end
            // of this substep. Reuse this unchanged geometry for its many
            // contact/projection passes, never across substeps or frames.
            GetCapsuleWorldPoints(proxy,out proxy.stepPoint0,out proxy.stepPoint1);
            proxy.stepRadius0=proxy.hasOriginalCapsule ? WorldRadius(proxy.marker,proxy.originalRadius0) : 0;
            proxy.stepRadius1=proxy.hasOriginalCapsule ? WorldRadius(proxy.marker,proxy.originalRadius1) : 0;
            proxy.stepDynamicRadius=GetDynamicCollisionRadius(proxy);
            proxy.stepHairShell=IsMagicaHairAreaShell(proxy);
            proxy.stepHeadArea=IsHeadAreaBodyProxy(proxy);
            proxy.stepCacheValid=true;
        }
        _collisionStepOpen=true;
    }

    bool _collisionStepOpen;
    struct SwayCapsuleGeometry
    {
        public Vector3 point0,point1;
        public float radius0,radius1;
    }
    readonly Dictionary<global::SwayString.ColliderParam,SwayCapsuleGeometry> _stepSwayGeometry=new();
    readonly Dictionary<float,float> _stepWorldScalars=new();

    void GetSwayCapsuleGeometry(global::SwayString.ColliderParam param,out Vector3 point0,out Vector3 point1,out float radius0,out float radius1)
    {
        if(_collisionStepOpen&&_stepSwayGeometry.TryGetValue(param,out var cached))
        {point0=cached.point0;point1=cached.point1;radius0=cached.radius0;radius1=cached.radius1;return;}
        var marker=param.runtimeMarker;
        point0=marker!=null ? marker.TransformPoint(param.c0) : transform.TransformPoint(param.c0);
        point1=marker!=null ? marker.TransformPoint(param.c1) : transform.TransformPoint(param.c1);
        radius0=Mathf.Max(0f,marker!=null ? WorldRadius(marker,param.r0) : WorldScalar(param.r0));
        radius1=Mathf.Max(0f,marker!=null ? WorldRadius(marker,param.r1) : WorldScalar(param.r1));
        if(_collisionStepOpen)_stepSwayGeometry[param]=new SwayCapsuleGeometry{point0=point0,point1=point1,radius0=radius0,radius1=radius1};
    }

    void EndCollisionStepCache()
    {
        _collisionStepOpen=false;
        if(collisionProxies!=null)foreach(var proxy in collisionProxies)if(proxy!=null)proxy.stepCacheValid=false;
    }

    List<CollisionProxy> GetAffectingCollisionProxies(Segment segment,bool hair)
    {
        if(!_collisionStepOpen||segment==null)return collisionProxies;
        if(hair ? segment.stepHairListReady : segment.stepSkirtListReady)
            return hair ? segment.stepHairProxies : segment.stepSkirtProxies;
        var list=hair ? (segment.stepHairProxies ??= new List<CollisionProxy>()) :
            (segment.stepSkirtProxies ??= new List<CollisionProxy>());
        list.Clear();
        foreach(var proxy in collisionProxies)
            if(proxy?.marker!=null&&ShouldProxyAffectSegment(proxy,segment,hair))list.Add(proxy);
        if(hair)segment.stepHairListReady=true;else segment.stepSkirtListReady=true;
        return list;
    }

    static void GetCapsuleWorldPoints(CollisionProxy proxy,out Vector3 point0,out Vector3 point1)
    {
        if(proxy.stepCacheValid){point0=proxy.stepPoint0;point1=proxy.stepPoint1;return;}
        point0=proxy.hasOriginalCapsule ? proxy.marker.TransformPoint(proxy.localPoint0) : proxy.marker.position;
        point1=proxy.hasOriginalCapsule ? proxy.marker.TransformPoint(proxy.localPoint1) : point0;
    }

    void SimulatePreparedSubStep(float dt)
    {

        EnsureSimBuffers(segments.Count);
        var targetRotations = _simTargetRotations;
        var hasTargetRotation = _simHasTargetRotation;
        var targetBasePositions = _simTargetBasePositions;
        var targetBaseRotations = _simTargetBaseRotations;
        var targetRestVectors = _simTargetRestVectors;
        var targetTips = _simTargetTips;
        var hasTargetTip = _simHasTargetTip;
        var simulatedBonePositions = _simBonePositions;
        var simulatedBoneRotations = _simBoneRotations;
        simulatedBonePositions.Clear();
        simulatedBoneRotations.Clear();
        var simulationOrder = _simOrder;

        foreach (var segmentIndex in simulationOrder)
        {
            var segment = segments[segmentIndex];
            var bone = segment?.bone;
            if (bone == null) continue;

            var basePosition = bone.position;
            if (simulatedBonePositions.TryGetValue(bone, out var inheritedBasePosition))
                basePosition = inheritedBasePosition;
            var baseRotation = simulatedBoneRotations.TryGetValue(bone, out var inheritedRotation)
                ? inheritedRotation
                : bone.rotation;
            var restVector = baseRotation * segment.childLocalOffset;
            var length = restVector.magnitude;
            if (length < 0.00001f) continue;
            var restTip = basePosition + restVector;
            var chainRate = Mathf.Clamp01(segment.gameChainRate);

            if (!segment.initialized ||
                (segment.tip - basePosition).sqrMagnitude > length * length * 25f)
            {
                segment.tip = restTip;
                segment.previousTip = restTip;
                segment.previousBasePosition = basePosition;
                segment.previousBaseRotation = baseRotation;
                segment.feedback = Vector3.zero;
                segment.magicaProfileStabilizationRemaining = segment.hasMagicaProfileTuning
                    ? Mathf.Min(segment.magicaProfileStabilizationTime, 1.25f)
                    : 0f;
                segment.initialized = true;
            }
            else
            {
                ApplyMagicaTeleportMode(segment, basePosition, baseRotation, restTip);
            }

            var baseDelta = basePosition - segment.previousBasePosition;
            if (baseDelta.sqrMagnitude > 0f)
            {
                var baseFollow = segment.accessory ? 0.96f : (segment.hair ? hairBaseFollow : skirtBaseFollow);
                if (segment.hasGameForce)
                {
                    // The game's sway behaves as if the root side is strongly
                    // locked to the animated pose while only the tip keeps long
                    // trailing inertia.  Applying one follow value to the whole
                    // chain makes long hair whip like a spring when the body
                    // moves quickly, so grade it by dynamic-chain depth.
                    var inertia = Mathf.Clamp01(segment.gameInertiaMoment);
                    var rootFollow = segment.accessory ? 0.988f : (segment.hair ? 0.978f : 0.948f);
                    var tipFollow = segment.accessory
                        ? Mathf.Clamp01(0.97f - inertia * 0.18f)
                        : (segment.hair
                            ? Mathf.Clamp01(0.98f - inertia * 0.72f)
                            : Mathf.Clamp01(0.94f - inertia * 0.92f));
                    baseFollow = Mathf.Lerp(rootFollow, tipFollow, chainRate);
                }
                baseFollow = ApplyNativeBaseMoveFollowLimit(segment, baseDelta, baseFollow, length, chainRate);
                baseFollow = ApplyMagicaMovementInertiaSmoothing(segment, baseFollow, chainRate);
                segment.tip += baseDelta * baseFollow;
                segment.previousTip += baseDelta * baseFollow;
                segment.previousBasePosition = basePosition;
            }

            if (segment.gameNotRotate || (segment.swayOwner != null && segment.swayOwner.stopFlag))
            {
                segment.tip = restTip;
                segment.previousTip = restTip;
                segment.previousBasePosition = basePosition;
                segment.previousBaseRotation = baseRotation;
                segment.feedback = Vector3.zero;
                if (segment.child != null)
                {
                    simulatedBonePositions[segment.child] = restTip;
                    simulatedBoneRotations[segment.child] = baseRotation * segment.child.localRotation;
                }
                targetRotations[segmentIndex] = baseRotation;
                hasTargetRotation[segmentIndex] = true;
                targetBasePositions[segmentIndex] = basePosition;
                targetBaseRotations[segmentIndex] = baseRotation;
                targetRestVectors[segmentIndex] = restVector;
                targetTips[segmentIndex] = restTip;
                hasTargetTip[segmentIndex] = true;
                continue;
            }

            var damping = segment.accessory ? Mathf.Max(hairDamping, 0.55f) : (segment.hair ? hairDamping : skirtDamping);
            var stiffness = segment.accessory ? Mathf.Max(hairStiffness, 26f) : (segment.hair ? hairStiffness : skirtStiffness);
            var gravity = segment.accessory ? hairGravity * 0.35f : (segment.hair ? hairGravity : skirtGravity);
            var velocity = segment.tip - segment.previousTip;
            velocity = BlendRestoredPointVelocity(segment, velocity, length);
            Vector3 gravityAcceleration;
            if (segment.hasGameForce)
            {
                // Treat game airResistance as retained velocity, but clamp the
                // high end.  Export/runtime frames are less stable than the
                // game's native fixed sway job; without this clamp hair behaves
                // like an under-damped spring and whips around the body.
                var retainedVelocity = Mathf.Clamp(
                    segment.gameAirResistance,
                    0.25f,
                    segment.hair ? hairGameAirResistanceMax : skirtGameAirResistanceMax);
                retainedVelocity = ApplyMagicaProfileDamping(segment, retainedVelocity);
                var frameAdjustment = GetGameFrameAdjustment(dt);
                var chainDampingScale = segment.accessory
                    ? Mathf.Lerp(0.55f, 1f, chainRate)
                    : (segment.hair ? Mathf.Lerp(0.62f, 1f, chainRate) : Mathf.Lerp(0.46f, 0.88f, chainRate));
                retainedVelocity = ApplyMagicaBendingVelocityRetention(segment, retainedVelocity, chainRate);
                velocity *= Mathf.Pow(Mathf.Clamp01(retainedVelocity * chainDampingScale), frameAdjustment);
                stiffness = Mathf.Clamp(
                    segment.gameBendStrength + segment.gameDeformResistance,
                    2f,
                    segment.hair ? 28f : 34f);
                if (segment.hair || segment.accessory)
                    stiffness += Mathf.Lerp(segment.accessory ? 22f : 16f, 0f, chainRate);
                stiffness = ApplyMagicaSpringPower(segment, stiffness);
                stiffness = ApplyMagicaBendingStiffness(segment, stiffness, chainRate);
                stiffness *= frameAdjustment;
                var gravityDirection = segment.gameGravityDirection.sqrMagnitude > 0.000001f
                    ? segment.gameGravityDirection.normalized
                    : Vector3.down;
                if (!segment.hair && !segment.accessory && gravityDirection.y > -0.35f)
                    gravityDirection = Vector3.down;
                var baseG = Mathf.Clamp(segment.gameBaseGravity, 0f, segment.hair ? 1.5f : 2.5f);
                if (!segment.hair && !segment.accessory)
                    baseG = Mathf.Max(baseG, 0.55f);
                gravityAcceleration = gravityDirection * baseG * frameAdjustment;
                gravityAcceleration += GetMagicaProfileGravityAcceleration(segment, frameAdjustment, chainRate);
                gravityAcceleration += GetRestoredWindAcceleration(segment, chainRate, frameAdjustment);
                gravityAcceleration += GetMagicaCentrifugalAcceleration(segment, baseRotation, basePosition, length, dt, chainRate, frameAdjustment);
            }
            else
            {
                damping = ApplyMagicaProfileDamping(segment, damping, dampingMode: true);
                damping = ApplyMagicaBendingDamping(segment, damping, chainRate);
                velocity *= 1f - damping;
                stiffness = ApplyMagicaSpringPower(segment, stiffness);
                stiffness = ApplyMagicaBendingStiffness(segment, stiffness, chainRate);
                gravityAcceleration = Physics.gravity * gravity;
                gravityAcceleration += GetMagicaProfileGravityAcceleration(segment, 1f, chainRate);
                gravityAcceleration += GetRestoredWindAcceleration(segment, chainRate, 1f);
                gravityAcceleration += GetMagicaCentrifugalAcceleration(segment, baseRotation, basePosition, length, dt, chainRate, 1f);
            }

            // Skirts must never accumulate net upward "anti-gravity". Magica
            // centrifugal / bad gravityDirection dumps can otherwise float cloth.
            if (!segment.hair && !segment.accessory)
            {
                if (gravityAcceleration.y > 0f)
                    gravityAcceleration.y = 0f;
                // Guarantee a minimum downward pull even when authored gravity is tiny.
                var minDown = Mathf.Abs(Physics.gravity.y) * Mathf.Max(0.65f, skirtGravity);
                if (gravityAcceleration.y > -minDown)
                    gravityAcceleration.y = -minDown;
                // Kill residual upward tip velocity that causes slow float / hover.
                if (velocity.y > 0f)
                    velocity.y *= 0.05f;
                // Extra settle: damp horizontal residual less aggressively than vertical lift.
                velocity.x *= 0.98f;
                velocity.z *= 0.98f;
            }

            if (segment.magicaProfileStabilizationRemaining > 0f)
            {
                var totalStabilization = Mathf.Max(0.0001f, segment.magicaProfileStabilizationTime);
                var stabilize = Mathf.Clamp01(segment.magicaProfileStabilizationRemaining / totalStabilization);
                velocity *= Mathf.Lerp(1f, 0.2f, stabilize);
                gravityAcceleration *= Mathf.Lerp(1f, 0.35f, stabilize);
                stiffness *= Mathf.Lerp(1f, 1.5f, stabilize);
                segment.magicaProfileStabilizationRemaining = Mathf.Max(0f, segment.magicaProfileStabilizationRemaining - dt);
            }

            var chainMotionScale = segment.hasGameForce
                ? Mathf.Lerp(segment.accessory ? 0.35f : (segment.hair ? 0.45f : 0.32f), segment.hair ? 1f : 0.78f, chainRate)
                : 1f;
            var maxTipMove = length * (segment.accessory ? 0.14f : (segment.hair ? hairMaxTipMoveRatio : skirtMaxTipMoveRatio)) * chainMotionScale;
            var magicaLimit = GetMagicaLimitDistance(segment, length);
            if (magicaLimit > 0f)
                maxTipMove = Mathf.Min(maxTipMove, magicaLimit);
            var magicaProfileLimit = GetMagicaProfileLimitDistance(segment, length);
            if (magicaProfileLimit > 0f)
                maxTipMove = Mathf.Min(maxTipMove, magicaProfileLimit);
            var magicaSpeedLimit = GetMagicaSpeedLimit(segment, dt, length);
            if (magicaSpeedLimit > 0f)
                maxTipMove = Mathf.Min(maxTipMove, magicaSpeedLimit);
            maxTipMove = ApplyMagicaTetherTipMoveLimit(segment, maxTipMove, chainRate);
            if (velocity.sqrMagnitude > maxTipMove * maxTipMove)
                velocity = velocity.normalized * maxTipMove;

            // Short front-hair / head accessories often author rest tips inside
            // Head_Collider. Stiffness + Magica motion then fight the collision
            // eject every frame and leave a multi-cm residual equilibrium.
            // Project the target rest onto a fixed-length safe tip first.
            var safeRestTip = restTip;
            if (segment.hair || segment.accessory)
                safeRestTip = ProjectHairSafeRestTip(segment, basePosition, restTip, length);

            var candidate = segment.tip + velocity + gravityAcceleration * (dt * dt);
            var stiffnessBlend = 1f - Mathf.Exp(-stiffness * dt);
            candidate = Vector3.Lerp(candidate, safeRestTip, stiffnessBlend);
            candidate = ApplyMagicaSpringNormalLimit(segment, candidate, safeRestTip, length);
            candidate = ApplyMagicaMotionConstraint(segment, candidate, safeRestTip, length);
            candidate = ApplyMagicaDistanceStiffness(segment, candidate, safeRestTip, chainRate, dt);
            candidate = ApplyMagicaAngleRestoration(segment, candidate, safeRestTip, chainRate, dt);

            var direction = candidate - basePosition;
            if (direction.sqrMagnitude < 0.0000001f)
                direction = restVector;
            direction.Normalize();
            var angleCap = segment.swayOwner != null ? 180f
                : (segment.accessory ? 28f : (segment.hair ? hairMaxAngle : skirtMaxAngle));
            if (segment.swayOwner != null)
                direction = PrismSwayAngleConstraint.Apply(restVector, direction, segment.gamePointIndex, segment.gameAngleCap);
            else if (segment.hasGameForce)
            {
                var rootAngleScale = segment.accessory ? 0.55f : (segment.hair ? 0.62f : 0.48f);
                var tipAngleScale = segment.hair ? 1f : 0.86f;
                angleCap *= Mathf.Lerp(rootAngleScale, tipAngleScale, chainRate);
            }
            angleCap = ApplyMagicaAngleLimitCap(segment, angleCap, chainRate);
            direction = LimitSwingAngle(restVector.normalized, direction, angleCap);
            candidate = basePosition + direction * length;
            var beforeCollision = candidate;
            candidate = ResolveGameCollisions(segment, basePosition, candidate, length);
            candidate = ResolveRestoredPlaneConstraints(segment, basePosition, candidate, length);
            // When Magica head/hair shells are already on the whitelist, skip the
            // older Sway face proxy and estimated head-surface paths. Running both
            // recreated early bounce after HairFront/HairBack colliders were restored.
            if (!HasMagicaHeadAreaWhitelist(segment))
            {
                candidate = ResolveRestoredHeadFaceConstraints(segment, basePosition, candidate, length);
                candidate = ResolveHairHeadSurfaceFallback(segment, basePosition, candidate, length);
            }
            candidate = ResolveRestoredSwayPointConstraint(segment, basePosition, candidate, length);
            if (!segment.hair && hasRestoredGroundPlane)
                ExactPlaneCollide(ref candidate, restoredGroundPlane, skirtParticleRadius * modelHeight);
            candidate = ApplyMagicaColliderCorrectionLimit(segment, beforeCollision, candidate, length);
            candidate = ApplyCollisionFeedback(segment, beforeCollision, candidate);

            // Feedback/smoothing can re-introduce a fraction of body penetration
            // (native Point.feedback is a residual push state, not a free path
            // back into the capsule). Finish with a hard deep eject so the
            // written tip/velocity sample stays outside body colliders.
            ResolveDeepCapsulePenetration(segment, basePosition, ref candidate, length, segment.hair);
            if (!segment.hair && !segment.accessory)
            {
                ResolveDeepSwayStringPenetration(segment, basePosition, ref candidate, length);
                ResolveClothTipHardEject(segment, basePosition, ref candidate, length);
            }
            else if (segment.hair || segment.accessory)
            {
                if (useHardHairTipEject)
                    ResolveHairTipHardEject(segment, basePosition, ref candidate, length);
                SoftClampHairTipLength(segment, basePosition, ref candidate, length);
                FinishHairTipEscape(segment, basePosition, ref candidate, length);
            }
            if (!segment.hair && hasRestoredGroundPlane)
                ExactPlaneCollide(ref candidate, restoredGroundPlane, skirtParticleRadius * modelHeight);

            direction = candidate - basePosition;
            if (direction.sqrMagnitude < 0.0000001f)
                direction = restVector;
            // Short hair/acce keep soft length from SoftClampHairTipLength; do not
            // hard re-length to boneLength (that reopened head penetration).
            if (segment.hair || segment.accessory)
            {
                var softLen = direction.magnitude;
                if (softLen > 0.0000001f)
                {
                    direction /= softLen;
                    // Keep existing soft length already applied to candidate.
                }
                else
                {
                    direction = restVector.normalized;
                    candidate = basePosition + direction * length;
                }
            }
            else
            {
                direction.Normalize();
                candidate = basePosition + direction * length;
            }
            var collisionCorrection = candidate - beforeCollision;

            var absorbedPreviousTip = segment.tip + collisionCorrection * Mathf.Clamp01(collisionVelocityAbsorption);
            var magicaFriction = GetMagicaProfileCollisionFriction(segment);
            if (magicaFriction > 0f && collisionCorrection.sqrMagnitude > 0.0000000001f)
                absorbedPreviousTip = Vector3.Lerp(
                    absorbedPreviousTip,
                    candidate,
                    Mathf.Clamp01(magicaFriction * (segment.hair ? 0.48f : 0.82f)));
            segment.previousTip = absorbedPreviousTip;
            segment.tip = candidate;
            segment.previousBasePosition = basePosition;
            segment.previousBaseRotation = baseRotation;
            StoreRestoredSwayPointState(segment, basePosition, candidate);
            if (segment.child != null)
            {
                simulatedBonePositions[segment.child] = candidate;
            }
            var targetRotation = Quaternion.FromToRotation(restVector.normalized, direction) * baseRotation;
            if (segment.child != null)
                simulatedBoneRotations[segment.child] = targetRotation * segment.child.localRotation;
            targetRotations[segmentIndex] = targetRotation;
            hasTargetRotation[segmentIndex] = true;
            targetBasePositions[segmentIndex] = basePosition;
            targetBaseRotations[segmentIndex] = baseRotation;
            targetRestVectors[segmentIndex] = restVector;
            targetTips[segmentIndex] = candidate;
            hasTargetTip[segmentIndex] = true;
        }

        // The native SwayBone job calculates all points first and applies
        // transforms afterwards.  Writing rotations while still calculating a
        // long child chain makes later segments collide in a space already
        // warped by earlier segments, which causes the "springy/hard" preview
        // behavior that does not match the game.
        ProjectRestoredPointChains(
            simulationOrder,
            targetRotations,
            hasTargetRotation,
            targetBasePositions,
            targetBaseRotations,
            targetRestVectors,
            targetTips,
            hasTargetTip);
        ApplyRestoredSkirtConstraints(
            targetRotations,
            hasTargetRotation,
            targetBasePositions,
            targetBaseRotations,
            targetRestVectors,
            targetTips,
            hasTargetTip);

        // Native Sway calculates points, then applies transforms. Chain projection
        // and skirt constraints move child bases after the per-segment collision
        // pass, which reintroduces body penetration on long hair/skirt chains.
        // A final root->tip collision sweep using the updated chain bases matches
        // the game's "solve then enforce contact on the final pose" behavior.
        FinalizeChainCollisionResolve(
            simulationOrder,
            targetRotations,
            hasTargetRotation,
            targetBasePositions,
            targetBaseRotations,
            targetRestVectors,
            targetTips,
            hasTargetTip);

        foreach (var segmentIndex in simulationOrder)
        {
            if (!hasTargetRotation[segmentIndex])
                continue;
            var bone = segments[segmentIndex]?.bone;
            if (bone != null)
                bone.rotation = targetRotations[segmentIndex];
        }
    }

    void ProjectRestoredPointChains(
        int[] simulationOrder,
        Quaternion[] targetRotations,
        bool[] hasTargetRotation,
        Vector3[] targetBasePositions,
        Quaternion[] targetBaseRotations,
        Vector3[] targetRestVectors,
        Vector3[] targetTips,
        bool[] hasTargetTip)
    {
        if (!useRestoredSwayPointConstraints ||
            simulationOrder == null ||
            targetRotations == null ||
            hasTargetRotation == null ||
            targetTips == null ||
            hasTargetTip == null)
            return;

        var parentSegmentByChild = new Dictionary<Transform, int>();
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            if (segment?.child == null || !hasTargetTip[index])
                continue;
            parentSegmentByChild[segment.child] = index;
        }

        foreach (var segmentIndex in simulationOrder)
        {
            if (segmentIndex < 0 || segmentIndex >= segments.Count || !hasTargetTip[segmentIndex])
                continue;

            var segment = segments[segmentIndex];
            if (segment == null || segment.bone == null || segment.child == null || segment.swayPoint == null)
                continue;

            var basePosition = targetBasePositions[segmentIndex];
            var baseRotation = targetBaseRotations[segmentIndex];
            if (parentSegmentByChild.TryGetValue(segment.bone, out var parentIndex) &&
                parentIndex >= 0 &&
                parentIndex < segments.Count &&
                hasTargetTip[parentIndex])
            {
                var parentSegment = segments[parentIndex];
                var parentBase = targetBasePositions[parentIndex];
                var parentTip = targetTips[parentIndex];
                var parentDelta = parentTip - parentBase;
                if (parentDelta.sqrMagnitude <= modelHeight * modelHeight * 4f)
                {
                    basePosition = parentTip;
                    targetBasePositions[segmentIndex] = basePosition;
                    if (hasTargetRotation[parentIndex])
                    {
                        baseRotation = targetRotations[parentIndex] * segment.bone.localRotation;
                        targetBaseRotations[segmentIndex] = baseRotation;
                        targetRestVectors[segmentIndex] = baseRotation * segment.childLocalOffset;
                    }
                }
            }

            var restVector = targetRestVectors[segmentIndex];
            var boneLength = restVector.magnitude;
            if (boneLength <= 0.00001f)
                continue;

            var tip = targetTips[segmentIndex];
            var direction = tip - basePosition;
            if (direction.sqrMagnitude <= 0.0000001f)
                direction = restVector;

            direction.Normalize();
            // Native Sway applies its point-index angular soft constraint once,
            // before contacts. Do not reapply it as a degree cap during projection.
            var angleCap = segment.swayOwner != null ? 180f
                : (segment.accessory ? 28f : (segment.hair ? hairMaxAngle : skirtMaxAngle));
            var chainRate = Mathf.Clamp01(segment.gameChainRate);
            if (segment.hasGameForce && segment.swayOwner == null)
            {
                var rootAngleScale = segment.accessory ? 0.58f : (segment.hair ? 0.66f : 0.52f);
                var tipAngleScale = segment.hair ? 0.94f : 0.82f;
                angleCap *= Mathf.Lerp(rootAngleScale, tipAngleScale, chainRate);
            }
            // Keep Magica limitAngle active on the post-collision projection pass.
            // Skipping it re-clamped skirts to the coarse Sway bone cap (~38deg).
            angleCap = ApplyMagicaAngleLimitCap(segment, angleCap, chainRate);

            direction = LimitSwingAngle(restVector.normalized, direction, angleCap);
            var projected = basePosition + direction * boneLength;
            var projectionBlend = segment.accessory ? 0.38f : (segment.hair ? 0.46f : 0.34f);
            tip = Vector3.Lerp(tip, projected, projectionBlend);

            direction = tip - basePosition;
            if (direction.sqrMagnitude <= 0.0000001f)
                direction = restVector;
            direction.Normalize();
            tip = basePosition + direction * boneLength;

            targetTips[segmentIndex] = tip;
            var targetRotation = Quaternion.FromToRotation(restVector.normalized, direction) * baseRotation;
            targetRotations[segmentIndex] = targetRotation;
            hasTargetRotation[segmentIndex] = true;
            StoreRestoredSwayPointState(segment, basePosition, tip);
        }
    }

    void FinalizeChainCollisionResolve(
        int[] simulationOrder,
        Quaternion[] targetRotations,
        bool[] hasTargetRotation,
        Vector3[] targetBasePositions,
        Quaternion[] targetBaseRotations,
        Vector3[] targetRestVectors,
        Vector3[] targetTips,
        bool[] hasTargetTip)
    {
        if (simulationOrder == null ||
            segments == null ||
            targetTips == null ||
            hasTargetTip == null ||
            targetBasePositions == null ||
            targetRestVectors == null)
            return;

        var parentSegmentByChild = new Dictionary<Transform, int>();
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            if (segment?.child == null || !hasTargetTip[index])
                continue;
            parentSegmentByChild[segment.child] = index;
        }

        foreach (var segmentIndex in simulationOrder)
        {
            if (segmentIndex < 0 || segmentIndex >= segments.Count || !hasTargetTip[segmentIndex])
                continue;

            var segment = segments[segmentIndex];
            if (segment == null || segment.bone == null || segment.child == null)
                continue;

            var basePosition = targetBasePositions[segmentIndex];
            var baseRotation = targetBaseRotations != null ? targetBaseRotations[segmentIndex] : segment.bone.rotation;
            if (parentSegmentByChild.TryGetValue(segment.bone, out var parentIndex) &&
                parentIndex >= 0 &&
                parentIndex < segments.Count &&
                hasTargetTip[parentIndex])
            {
                basePosition = targetTips[parentIndex];
                targetBasePositions[segmentIndex] = basePosition;
                if (hasTargetRotation != null &&
                    hasTargetRotation[parentIndex] &&
                    targetRotations != null)
                {
                    baseRotation = targetRotations[parentIndex] * segment.bone.localRotation;
                    if (targetBaseRotations != null)
                        targetBaseRotations[segmentIndex] = baseRotation;
                    targetRestVectors[segmentIndex] = baseRotation * segment.childLocalOffset;
                }
            }

            var restVector = targetRestVectors[segmentIndex];
            var boneLength = restVector.magnitude;
            if (boneLength <= 0.00001f)
                continue;

            var tip = targetTips[segmentIndex];
            // Keep length from the updated chain base before re-colliding.
            var direction = tip - basePosition;
            if (direction.sqrMagnitude <= 0.0000001f)
                direction = restVector;
            direction.Normalize();
            tip = basePosition + direction * boneLength;

            var beforeCollision = tip;
            tip = ResolveGameCollisions(segment, basePosition, tip, boneLength);
            tip = ResolveRestoredPlaneConstraints(segment, basePosition, tip, boneLength);
            if (!HasMagicaHeadAreaWhitelist(segment))
            {
                tip = ResolveRestoredHeadFaceConstraints(segment, basePosition, tip, boneLength);
                tip = ResolveHairHeadSurfaceFallback(segment, basePosition, tip, boneLength);
            }
            if (!segment.hair && hasRestoredGroundPlane)
                ExactPlaneCollide(ref tip, restoredGroundPlane, skirtParticleRadius * modelHeight);

            // Soft-dampen only the delta of this final pass so we do not re-open
            // deep body penetrations that the primary pass already fixed.
            var correction = tip - beforeCollision;
            if (correction.sqrMagnitude > 0.0000000001f)
            {
                var keep = segment.hair ? 0.92f : (segment.accessory ? 0.85f : 0.96f);
                tip = beforeCollision + correction * keep;
            }

            direction = tip - basePosition;
            if (direction.sqrMagnitude <= 0.0000001f)
                direction = restVector;
            direction.Normalize();

            var chainRate = Mathf.Clamp01(segment.gameChainRate);
            var angleCap = segment.swayOwner != null ? 180f
                : (segment.accessory ? 28f : (segment.hair ? hairMaxAngle : skirtMaxAngle));
            if (segment.hasGameForce && segment.swayOwner == null)
            {
                var rootAngleScale = segment.accessory ? 0.58f : (segment.hair ? 0.66f : 0.52f);
                var tipAngleScale = segment.hair ? 0.94f : 0.82f;
                angleCap *= Mathf.Lerp(rootAngleScale, tipAngleScale, chainRate);
            }
            angleCap = ApplyMagicaAngleLimitCap(segment, angleCap, chainRate);
            direction = LimitSwingAngle(restVector.normalized, direction, angleCap);
            tip = basePosition + direction * boneLength;

            // Angle restoration/limit can pull the tip back into a body capsule
            // after the collision pass. Re-run a hard body-capsule eject (no
            // Magica hair shells) so the final written pose stays outside.
            var afterAngle = tip;
            ResolveDeepCapsulePenetration(segment, basePosition, ref tip, boneLength, segment.hair);
            if (!segment.hair && !segment.accessory)
                ResolveDeepSwayStringPenetration(segment, basePosition, ref tip, boneLength);
            if (!segment.hair && hasRestoredGroundPlane)
                ExactPlaneCollide(ref tip, restoredGroundPlane, skirtParticleRadius * modelHeight);
            var postAngleCorrection = tip - afterAngle;
            if (postAngleCorrection.sqrMagnitude > 0.0000000001f)
            {
                // Keep nearly full post-angle eject for cloth; soften hair a bit
                // so head contact does not snap strands outward.
                var keep = segment.hair ? 0.88f : (segment.accessory ? 0.82f : 0.98f);
                tip = afterAngle + postAngleCorrection * keep;
                direction = tip - basePosition;
                if (direction.sqrMagnitude <= 0.0000001f)
                    direction = restVector;
                direction.Normalize();
                tip = basePosition + direction * boneLength;

                // Large body eject means the angle limit would pull the tip back
                // into the capsule. Skip reclamp on those frames; only soft-reclamp
                // shallow contacts so long skirts do not jitter in/out of thighs.
                var ejectDepth = postAngleCorrection.magnitude;
                var reclampAllowed = ejectDepth <= boneLength * (segment.hair ? 0.08f : 0.045f);
                if (reclampAllowed)
                {
                    var reclampCap = angleCap * (segment.hair ? 1.08f : 1.12f);
                    direction = LimitSwingAngle(restVector.normalized, direction, reclampCap);
                    tip = basePosition + direction * boneLength;
                }

                // Always finish cloth outside body capsules after any angle work.
                if (!segment.hair && !segment.accessory)
                {
                    var pre = tip;
                    ResolveDeepCapsulePenetration(segment, basePosition, ref tip, boneLength, false);
                    ResolveDeepSwayStringPenetration(segment, basePosition, ref tip, boneLength);
                    ResolveClothTipHardEject(segment, basePosition, ref tip, boneLength);
                    if ((tip - pre).sqrMagnitude > 0.0000000001f)
                    {
                        direction = tip - basePosition;
                        if (direction.sqrMagnitude > 0.0000001f)
                        {
                            direction.Normalize();
                            tip = basePosition + direction * boneLength;
                        }
                    }
                }
            }
            else if (!segment.hair && !segment.accessory)
            {
                // Angle pass did not move the tip, but soft damping / chain projection
                // may still leave residual mid-chain cloth penetration. Always finish
                // cloth outside body capsules before writing the final pose.
                ResolveDeepCapsulePenetration(segment, basePosition, ref tip, boneLength, false);
                ResolveDeepSwayStringPenetration(segment, basePosition, ref tip, boneLength);
                ResolveClothTipHardEject(segment, basePosition, ref tip, boneLength);
                direction = tip - basePosition;
                if (direction.sqrMagnitude > 0.0000001f)
                {
                    direction.Normalize();
                    tip = basePosition + direction * boneLength;
                }
            }

            // Hair/accessory free tips: hard clear head-area body capsules after
            // angle reclamp / soft damp so final written pose matches the probe.
            if (segment.hair || segment.accessory)
            {
                ResolveDeepCapsulePenetration(segment, basePosition, ref tip, boneLength, true);
                if (useHardHairTipEject)
                    ResolveHairTipHardEject(segment, basePosition, ref tip, boneLength);
                SoftClampHairTipLength(segment, basePosition, ref tip, boneLength);
                FinishHairTipEscape(segment, basePosition, ref tip, boneLength);
                direction = tip - basePosition;
                if (direction.sqrMagnitude > 0.0000001f)
                    direction.Normalize();
            }

            targetTips[segmentIndex] = tip;
            segment.tip = tip;
            // Keep velocity absorption consistent with the final contact pose.
            // Cloth absorbs contact velocity more so skirt legs do not flutter
            // after a large eject on the final pass.
            segment.previousTip = Vector3.Lerp(segment.previousTip, tip, segment.hair ? 0.35f : 0.68f);
            StoreRestoredSwayPointState(segment, basePosition, tip);

            var targetRotation = Quaternion.FromToRotation(restVector.normalized, direction) * baseRotation;
            if (targetRotations != null)
                targetRotations[segmentIndex] = targetRotation;
            if (hasTargetRotation != null)
                hasTargetRotation[segmentIndex] = true;
        }
    }

    void CacheRestoredSkirtConstraints()
    {
        restoredSkirtConstraints ??= new List<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint>();
        restoredSkirtConstraints.Clear();
        if (!useRestoredSkirtConstraints)
        {
            restoredSkirtConstraintCount = 0;
            return;
        }

        foreach (var constraint in GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint>(true))
        {
            if (constraint == null || constraint.Weight <= 0f || constraint.BoneTransformCount <= 0)
                continue;
            restoredSkirtConstraints.Add(constraint);
        }

        restoredSkirtConstraintCount = restoredSkirtConstraints.Count;
    }

    void ApplyRestoredSkirtConstraints(
        Quaternion[] targetRotations,
        bool[] hasTargetRotation,
        Vector3[] targetBasePositions,
        Quaternion[] targetBaseRotations,
        Vector3[] targetRestVectors,
        Vector3[] targetTips,
        bool[] hasTargetTip)
    {
        if (!useRestoredSkirtConstraints ||
            restoredSkirtConstraints == null ||
            restoredSkirtConstraints.Count == 0 ||
            segments == null ||
            targetRotations == null ||
            hasTargetRotation == null ||
            targetTips == null ||
            hasTargetTip == null)
            return;

        var segmentByBone = new Dictionary<Transform, int>();
        var parentSegmentByChild = new Dictionary<Transform, int>();
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            if (segment?.bone != null)
                segmentByBone[segment.bone] = index;
            if (segment?.child != null)
                parentSegmentByChild[segment.child] = index;
        }

        foreach (var constraint in restoredSkirtConstraints)
        {
            if (constraint == null || constraint.Weight <= 0f)
                continue;

            var globalWeight = Mathf.Clamp01(constraint.Weight * Mathf.Max(0f, restoredSkirtConstraintBlend));
            if (globalWeight <= 0.0001f)
                continue;

            var leftAngleWeight = CalcSkirtLegAngleWeight(
                constraint.HipData,
                constraint.LeftUpLegData,
                constraint.BorderMinAngle,
                constraint.BorderMaxAngle,
                out var hipDirection,
                out var leftLegDirection) * globalWeight;
            var rightAngleWeight = CalcSkirtLegAngleWeight(
                constraint.HipData,
                constraint.RightUpLegData,
                constraint.BorderMinAngle,
                constraint.BorderMaxAngle,
                out _,
                out var rightLegDirection) * globalWeight;

            if (leftAngleWeight <= 0.0001f && rightAngleWeight <= 0.0001f)
                continue;

            var leftLegRotation = Quaternion.FromToRotation(hipDirection, leftLegDirection);
            var rightLegRotation = Quaternion.FromToRotation(hipDirection, rightLegDirection);
            var leftLowLegDirection = leftLegDirection;
            var rightLowLegDirection = rightLegDirection;
            var leftLowLegWeight = constraint.ConstraintLowLegBone
                ? CalcSkirtLegAngleWeight(
                    constraint.HipData,
                    constraint.LeftLowLegData,
                    constraint.BorderMinAngle,
                    constraint.BorderMaxAngle,
                    out _,
                    out leftLowLegDirection) * globalWeight
                : 0f;
            var rightLowLegWeight = constraint.ConstraintLowLegBone
                ? CalcSkirtLegAngleWeight(
                    constraint.HipData,
                    constraint.RightLowLegData,
                    constraint.BorderMinAngle,
                    constraint.BorderMaxAngle,
                    out _,
                    out rightLowLegDirection) * globalWeight
                : 0f;
            var leftLowLegRotation = leftLowLegWeight > 0.0001f
                ? Quaternion.FromToRotation(hipDirection, leftLowLegDirection)
                : leftLegRotation;
            var rightLowLegRotation = rightLowLegWeight > 0.0001f
                ? Quaternion.FromToRotation(hipDirection, rightLowLegDirection)
                : rightLegRotation;
            var hipRotation = constraint.HipData?.Bone != null ? constraint.HipData.Bone.rotation : Quaternion.identity;
            var roots = constraint.RootBoneDataArray;
            var boneTransforms = constraint.BoneTransformArray;
            if (roots == null || boneTransforms == null)
                continue;

            foreach (var root in roots)
            {
                if (root.RootBoneIndex < 0 || root.RootBoneIndex >= boneTransforms.Count)
                    continue;

                var rootTransform = boneTransforms[root.RootBoneIndex];
                if (rootTransform == null)
                    continue;

                var leftRootWeight = CalcSkirtLegRootWeight(leftAngleWeight, root.LeftCenterToRootDirection, hipRotation, leftLegDirection);
                var rightRootWeight = CalcSkirtLegRootWeight(rightAngleWeight, root.RightCenterToRootDirection, hipRotation, rightLegDirection);
                var leftInfluence = leftRootWeight;
                var rightInfluence = rightRootWeight;
                if (constraint.ImbalanceType == PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint.LeftRightImbalanceType.PreCalculation)
                {
                    GetSkirtRootSideWeights(rootTransform.name, root.LeftRightImbalance, out var leftSide, out var rightSide);
                    leftInfluence = Mathf.Lerp(leftRootWeight, leftAngleWeight, leftSide);
                    rightInfluence = Mathf.Lerp(rightRootWeight, rightAngleWeight, rightSide);
                    if (leftSide >= 0.99f)
                        rightInfluence *= 0.2f;
                    else if (rightSide >= 0.99f)
                        leftInfluence *= 0.2f;
                }
                var influence = Mathf.Clamp01(leftInfluence + rightInfluence);
                if (influence <= 0.0001f)
                    continue;

                var boneCount = Mathf.Max(1, root.BoneCount);
                for (var chainOffset = 0; chainOffset < boneCount; chainOffset++)
                {
                    var boneIndex = root.RootBoneIndex + chainOffset;
                    if (boneIndex < 0 || boneIndex >= boneTransforms.Count)
                        break;
                    var bone = boneTransforms[boneIndex];
                    if (bone == null || !segmentByBone.TryGetValue(bone, out var segmentIndex))
                        continue;
                    if (segmentIndex < 0 || segmentIndex >= segments.Count || !hasTargetTip[segmentIndex])
                        continue;

                    var segment = segments[segmentIndex];
                    if (segment == null || segment.bone == null || segment.hair || segment.child == null)
                        continue;

                    var basePosition = targetBasePositions[segmentIndex];
                    var baseRotation = targetBaseRotations[segmentIndex];
                    if (parentSegmentByChild.TryGetValue(segment.bone, out var parentIndex) &&
                        parentIndex >= 0 &&
                        parentIndex < segments.Count &&
                        hasTargetTip[parentIndex])
                    {
                        basePosition = targetTips[parentIndex];
                        targetBasePositions[segmentIndex] = basePosition;
                        if (hasTargetRotation[parentIndex])
                        {
                            baseRotation = targetRotations[parentIndex] * segment.bone.localRotation;
                            targetBaseRotations[segmentIndex] = baseRotation;
                            targetRestVectors[segmentIndex] = baseRotation * segment.childLocalOffset;
                        }
                    }

                    var restVector = targetRestVectors[segmentIndex];
                    var boneLength = restVector.magnitude;
                    if (boneLength <= 0.00001f)
                        continue;

                    var currentDirection = targetTips[segmentIndex] - basePosition;
                    if (currentDirection.sqrMagnitude <= 0.0000001f)
                        currentDirection = restVector;
                    currentDirection.Normalize();

                    var chainRate = boneCount <= 1 ? 0f : Mathf.Clamp01(chainOffset / (float)(boneCount - 1));
                    var lowLegBlend = GetSkirtLowLegBlend(constraint, root.NotReachLowLegBone, chainRate);
                    var leftTarget = BuildSkirtLegTarget(restVector, leftLegRotation, leftLowLegRotation, lowLegBlend, leftLowLegWeight);
                    var rightTarget = BuildSkirtLegTarget(restVector, rightLegRotation, rightLowLegRotation, lowLegBlend, rightLowLegWeight);
                    var targetDirection = Vector3.zero;
                    var directionWeight = 0f;
                    if (leftInfluence > 0.0001f && leftTarget.sqrMagnitude > 0.0000001f)
                    {
                        targetDirection += leftTarget.normalized * leftInfluence;
                        directionWeight += leftInfluence;
                    }
                    if (rightInfluence > 0.0001f && rightTarget.sqrMagnitude > 0.0000001f)
                    {
                        targetDirection += rightTarget.normalized * rightInfluence;
                        directionWeight += rightInfluence;
                    }
                    if (directionWeight <= 0.0001f || targetDirection.sqrMagnitude <= 0.0000001f)
                        continue;

                    targetDirection.Normalize();
                    var chainBlend = Mathf.Clamp01(influence * Mathf.Lerp(0.92f, 0.58f, chainRate));
                    var constrainedDirection = Vector3.Slerp(currentDirection, targetDirection, chainBlend).normalized;
                    var constrainedTip = basePosition + constrainedDirection * boneLength;
                    var correction = constrainedTip - targetTips[segmentIndex];

                    targetTips[segmentIndex] = constrainedTip;
                    var targetRotation = Quaternion.FromToRotation(restVector.normalized, constrainedDirection) * baseRotation;
                    targetRotations[segmentIndex] = targetRotation;
                    hasTargetRotation[segmentIndex] = true;
                    segment.tip = constrainedTip;
                    segment.previousTip += correction * Mathf.Clamp01(chainBlend * 0.72f);
                    segment.previousBasePosition = basePosition;
                    segment.previousBaseRotation = baseRotation;
                    StoreRestoredSwayPointState(segment, basePosition, constrainedTip);
                }
            }
        }
    }

    static float CalcSkirtLegAngleWeight(
        PRISM.Module.CustomMagicaCloth.SkirtConstraint.BoneAxisData hipData,
        PRISM.Module.CustomMagicaCloth.SkirtConstraint.BoneAxisData legData,
        float minAngle,
        float maxAngle,
        out Vector3 hipDirection,
        out Vector3 legDirection)
    {
        hipDirection = GetSkirtAxisDirection(hipData, Vector3.down);
        legDirection = GetSkirtAxisDirection(legData, hipDirection);
        var angle = Vector3.Angle(hipDirection, legDirection);
        if (maxAngle <= minAngle + 0.001f)
            return angle >= minAngle ? 1f : 0f;
        return Mathf.Clamp01(Mathf.InverseLerp(minAngle, maxAngle, angle));
    }

    static float CalcSkirtLegRootWeight(float angleWeight, Vector3 centerToRootDirection, Quaternion hipRotation, Vector3 legDirection)
    {
        if (angleWeight <= 0.0001f)
            return 0f;
        if (centerToRootDirection.sqrMagnitude <= 0.0000001f || legDirection.sqrMagnitude <= 0.0000001f)
            return angleWeight;

        var rootDirection = (hipRotation * centerToRootDirection).normalized;
        legDirection.Normalize();
        // dump.cs exposes SkirtConstraintUtility.GetLegWeight() and
        // Minus11To01().  Reproduce the visible shape here: per-leg angle
        // weight gated by how much this skirt root belongs to that leg side.
        var directionWeight = Mathf.Clamp01((Vector3.Dot(rootDirection, legDirection) + 1f) * 0.5f);
        return angleWeight * directionWeight;
    }

    static float GetSkirtLowLegBlend(
        PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint constraint,
        bool notReachLowLegBone,
        float chainRate)
    {
        if (constraint == null ||
            !constraint.ConstraintLowLegBone ||
            notReachLowLegBone)
            return 0f;

        var rate = Mathf.Clamp01(chainRate);
        return constraint.LowLegMode == PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint.LowLegConstraintType.UsingBonePosition
            ? Mathf.SmoothStep(0f, 1f, rate)
            : rate;
    }

    static Vector3 BuildSkirtLegTarget(
        Vector3 restVector,
        Quaternion upLegRotation,
        Quaternion lowLegRotation,
        float lowLegBlend,
        float lowLegWeight)
    {
        var upTarget = upLegRotation * restVector;
        if (lowLegBlend <= 0.0001f || lowLegWeight <= 0.0001f)
            return upTarget;

        var lowTarget = lowLegRotation * restVector;
        if (upTarget.sqrMagnitude <= 0.0000001f || lowTarget.sqrMagnitude <= 0.0000001f)
            return upTarget;

        var blend = Mathf.Clamp01(lowLegBlend * Mathf.Clamp01(lowLegWeight));
        return Vector3.Slerp(upTarget.normalized, lowTarget.normalized, blend) * restVector.magnitude;
    }

    static Vector3 GetSkirtAxisDirection(
        PRISM.Module.CustomMagicaCloth.SkirtConstraint.BoneAxisData data,
        Vector3 fallback)
    {
        if (data != null && data.Bone != null && data.Axis.sqrMagnitude > 0.0000001f)
            return data.Bone.TransformDirection(data.Axis).normalized;
        if (fallback.sqrMagnitude > 0.0000001f)
            return fallback.normalized;
        return Vector3.down;
    }

    static void GetSkirtRootSideWeights(string rootName, float leftRightImbalance, out float left, out float right)
    {
        var name = rootName ?? string.Empty;
        if (name.IndexOf("_L_", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("_L", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            left = 1f;
            right = 0f;
            return;
        }
        if (name.IndexOf("_R_", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("_R", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            left = 0f;
            right = 1f;
            return;
        }

        var precomputedLeft = leftRightImbalance >= 0f && leftRightImbalance <= 1f
            ? leftRightImbalance
            : 0.5f + leftRightImbalance * 0.5f;
        if (Mathf.Abs(leftRightImbalance) <= 0.0001f)
            precomputedLeft = 0.5f;
        left = Mathf.Clamp01(precomputedLeft);
        right = 1f - left;
    }

    static Vector3 LimitSwingAngle(Vector3 restDirection, Vector3 direction, float maxAngleDegrees)
    {
        if (restDirection.sqrMagnitude < 0.000001f || direction.sqrMagnitude < 0.000001f)
            return direction;

        restDirection.Normalize();
        direction.Normalize();
        var maxRadians = Mathf.Clamp(maxAngleDegrees, 0f, 180f) * Mathf.Deg2Rad;
        return Vector3.RotateTowards(restDirection, direction, maxRadians, 0f).normalized;
    }

    Vector3 ApplyCollisionFeedback(Segment segment, Vector3 beforeCollision, Vector3 candidate)
    {
        if (segment == null)
            return candidate;

        var correction = candidate - beforeCollision;
        var hasCorrection = correction.sqrMagnitude > 0.0000000001f;
        var restoredPoint = useRestoredSwayPointConstraints ? segment.swayPoint : null;
        var feedbackBlend = GetCollisionFeedbackBlend(segment);
        var feedbackDecay = GetCollisionFeedbackDecay(segment);
        if (!hasCorrection)
        {
            segment.feedback *= feedbackDecay;
            if (restoredPoint != null)
                restoredPoint.feedback *= Mathf.Min(restoredPointFeedbackDecay, feedbackDecay);
            return candidate;
        }

        var priorFeedback = segment.feedback;
        if (restoredPoint != null)
            priorFeedback = Vector3.Lerp(
                priorFeedback,
                restoredPoint.feedback,
                Mathf.Clamp01(restoredPointFeedbackBlend));
        var smoothed = Vector3.Lerp(correction, priorFeedback, feedbackBlend);
        segment.feedback = Vector3.Lerp(segment.feedback, smoothed, 1f - feedbackDecay);
        if (restoredPoint != null)
            restoredPoint.feedback = Vector3.Lerp(
                restoredPoint.feedback,
                smoothed,
                1f - Mathf.Min(restoredPointFeedbackDecay, feedbackDecay));
        return beforeCollision + smoothed;
    }

    Vector3 BlendRestoredPointVelocity(Segment segment, Vector3 velocity, float boneLength)
    {
        if (!useRestoredSwayPointConstraints ||
            segment == null ||
            segment.swayPoint == null ||
            segment.swayPoint.v.sqrMagnitude <= 0.0000000001f)
            return velocity;

        var pointVelocity = segment.swayPoint.v;
        var maxSaneVelocity = Mathf.Max(0.0001f, boneLength * 1.8f);
        if (pointVelocity.sqrMagnitude > maxSaneVelocity * maxSaneVelocity)
            return velocity;

        var blend = segment.accessory ? 0.10f : (segment.hair ? 0.22f : 0.16f);
        return Vector3.Lerp(velocity, pointVelocity, blend);
    }

    float GetCollisionFeedbackBlend(Segment segment)
    {
        var value = Mathf.Clamp01(collisionFeedbackBlend);
        if (segment == null)
            return value;
        if (segment.accessory)
            return Mathf.Min(value, 0.34f);
        if (segment.hair)
            return value;
        // Cloth needs mild temporal smoothing to kill leg-contact flutter, but
        // lag here re-opens thigh penetration after deep eject. Keep it low.
        return Mathf.Min(value, 0.18f);
    }

    float GetCollisionFeedbackDecay(Segment segment)
    {
        var value = Mathf.Clamp01(collisionFeedbackDecay);
        if (segment == null)
            return value;
        if (segment.accessory)
            return Mathf.Min(value, 0.72f);
        if (segment.hair)
            return value;
        // Faster decay than hair so residual collision push does not ring after
        // contact ends, and does not keep re-pulling cloth into body capsules.
        return Mathf.Min(value, 0.38f);
    }

    IEnumerator RebuildGameCollidersRoutine(bool yieldAcrossFrames)
    {
        var frameBudget = System.Diagnostics.Stopwatch.StartNew();
        collisionProxies ??= new List<CollisionProxy>();
        collisionProxies.Clear();

        modelHeight = EstimateModelHeight();
        var work = 0;
        foreach (var collider in GetComponentsInChildren<SwayBoneCollider>(true))
        {
            if (collider != null)
                TryAddSwayBoneCollider(collider);
            work++;
            if (yieldAcrossFrames && (work % 32 == 0 || frameBudget.ElapsedMilliseconds >= 8))
            {
                yield return null;
                frameBudget.Restart();
            }
        }

        work = 0;
        foreach (var collider in GetComponentsInChildren<MagicaCloth2.ColliderComponent>(true))
        {
            if (collider != null)
                TryAddMagicaCollider(collider);
            work++;
            if (yieldAcrossFrames && (work % 32 == 0 || frameBudget.ElapsedMilliseconds >= 8))
            {
                yield return null;
                frameBudget.Restart();
            }
        }

        var existingProxyMarkers = new HashSet<Transform>(
            collisionProxies.Where(proxy => proxy != null && proxy.marker != null).Select(proxy => proxy.marker));

        work = 0;
        foreach (var marker in GetComponentsInChildren<Transform>(true))
        {
            work++;
            if (yieldAcrossFrames && (work % 512 == 0 || frameBudget.ElapsedMilliseconds >= 8))
            {
                yield return null;
                frameBudget.Restart();
            }
            if (marker == null || marker == transform || !IsGameCollider(marker.name)) continue;
            if (existingProxyMarkers.Contains(marker))
                continue;

            var key = marker.name.ToLowerInvariant();
            var affectsHair = AffectsHair(key);
            var affectsSkirt = AffectsSkirt(key);
            if (!affectsHair && !affectsSkirt)
                continue;

            var proxy = new CollisionProxy
            {
                marker = marker,
                radius = EstimateColliderRadius(key, modelHeight),
                affectsHair = affectsHair,
                affectsSkirt = affectsSkirt,
                key = key
            };
            TryReadOriginalCapsule(marker, proxy);
            if (!proxy.hasOriginalCapsule && !useEstimatedFallbackColliders)
                continue;
            if (!IsUsableColliderRadius(proxy, modelHeight))
                continue;
            collisionProxies.Add(proxy);
            existingProxyMarkers.Add(marker);
        }

        if (yieldAcrossFrames)
        {
            yield return null;
            frameBudget.Restart();
        }
        var fallbackPerf = System.Diagnostics.Stopwatch.StartNew();
        AddMissingLiveColliderFallbacks();
        if (fallbackPerf.ElapsedMilliseconds >= 20)
            Debug.Log($"[Perf] SpringPhysics/Rebuild/AddColliderFallbacks: {fallbackPerf.ElapsedMilliseconds}ms");
        fallbackPerf.Restart();
        PruneDuplicateCollisionProxies();
        if (fallbackPerf.ElapsedMilliseconds >= 20)
            Debug.Log($"[Perf] SpringPhysics/Rebuild/PruneColliderProxies: {fallbackPerf.ElapsedMilliseconds}ms");
    }

    void AddMissingLiveColliderFallbacks()
    {
        if (collisionProxies == null)
            return;

        var hasAuthoredHairCollider = collisionProxies.Any(proxy =>
            proxy != null &&
            proxy.affectsHair &&
            proxy.hasOriginalCapsule);
        var hasAuthoredSkirtCollider = collisionProxies.Any(proxy =>
            proxy != null &&
            proxy.affectsSkirt &&
            (proxy.hasOriginalCapsule || proxy.isPlane));
        var hasBodyHairBlocker = collisionProxies.Any(proxy =>
            proxy != null &&
            proxy.affectsHair &&
            proxy.hasOriginalCapsule &&
            proxy.key != null &&
            (proxy.key.Contains("chest") || proxy.key.Contains("spine") || proxy.key.Contains("body")));

        var all = GetComponentsInChildren<Transform>(true);
        var headMarker = FindTransformByName(all, "Head_Collider") ?? FindTransformByName(all, "Head");
        if (!hasAuthoredHairCollider && headMarker != null)
        {
            // Slightly tighter than previous defaults so hair does not bounce far from the body.
            AddFallbackCapsuleIfMissing(
                "hairback_collider1",
                headMarker,
                new Vector3(0f, 0.02f, -0.07f),
                new Vector3(0f, -0.10f, -0.09f),
                0.042f,
                affectsHair: true,
                affectsSkirt: false);
            AddFallbackCapsuleIfMissing(
                "hairback_collider2",
                headMarker,
                new Vector3(0f, -0.08f, -0.10f),
                new Vector3(0f, -0.22f, -0.08f),
                0.048f,
                affectsHair: true,
                affectsSkirt: false);
            AddFallbackCapsuleIfMissing(
                "hairfront_collider",
                headMarker,
                new Vector3(0f, 0.02f, 0.07f),
                new Vector3(0f, -0.10f, 0.08f),
                0.038f,
                affectsHair: true,
                affectsSkirt: false);
        }

        // Body blockers prevent long hair from swinging through torso when Magica is off.
        var chestMarker = FindTransformByName(all, "Spine2") ??
                          FindTransformByName(all, "Chest") ??
                          FindTransformByName(all, "Spine1") ??
                          FindTransformByName(all, "Spine");
        if (!hasBodyHairBlocker && chestMarker != null)
        {
            AddFallbackCapsuleIfMissing(
                "body_chest_collider",
                chestMarker,
                new Vector3(0f, 0.02f, 0.02f),
                new Vector3(0f, -0.12f, 0.00f),
                0.10f,
                affectsHair: true,
                affectsSkirt: false);
        }

        var hipMarker = FindTransformByName(all, "Hips_Collider") ?? FindTransformByName(all, "Hips");
        if (!hasAuthoredSkirtCollider && hipMarker != null)
        {
            // Keep hip blockers low and modest so collision eject does not lift hems.
            AddFallbackCapsuleIfMissing(
                "skirt_collider",
                hipMarker,
                new Vector3(-0.14f, -0.10f, 0f),
                new Vector3(0.14f, -0.10f, 0f),
                0.07f,
                affectsHair: false,
                affectsSkirt: true);
            AddFallbackCapsuleIfMissing(
                "skirt_front_collider",
                hipMarker,
                new Vector3(0f, -0.08f, 0.08f),
                new Vector3(0f, -0.20f, 0.06f),
                0.06f,
                affectsHair: false,
                affectsSkirt: true);
        }

        if (!hasAuthoredSkirtCollider)
            AddFallbackGlobalPlaneIfMissing();
    }

    void AddFallbackCapsuleIfMissing(
        string key,
        Transform marker,
        Vector3 localPoint0,
        Vector3 localPoint1,
        float radius,
        bool affectsHair,
        bool affectsSkirt)
    {
        if (string.IsNullOrWhiteSpace(key) || marker == null)
            return;
        if (collisionProxies.Any(proxy => proxy != null && proxy.key != null && proxy.key.Contains(key)))
            return;

        var proxy = new CollisionProxy
        {
            marker = marker,
            hasOriginalCapsule = true,
            fromMagicaCollider = true,
            affectsHair = affectsHair,
            affectsSkirt = affectsSkirt,
            key = key,
            localPoint0 = localPoint0,
            localPoint1 = localPoint1,
            originalRadius0 = Mathf.Max(0f, radius),
            originalRadius1 = Mathf.Max(0f, radius),
        };
        if (IsUsableColliderRadius(proxy, modelHeight))
            collisionProxies.Add(proxy);
    }

    void AddFallbackGlobalPlaneIfMissing()
    {
        if (collisionProxies == null)
            return;
        if (collisionProxies.Any(proxy => proxy != null && proxy.isPlane))
            return;

        var proxy = new CollisionProxy
        {
            marker = transform,
            isPlane = true,
            fromMagicaCollider = true,
            affectsHair = false,
            affectsSkirt = true,
            key = "globalphysicsobject_plane",
            localPlaneCenter = Vector3.zero,
            localPlaneNormal = Vector3.up,
        };

        if (IsUsableColliderRadius(proxy, modelHeight))
            collisionProxies.Add(proxy);
    }

    static Transform FindTransformByName(IEnumerable<Transform> transforms, string name)
    {
        if (transforms == null || string.IsNullOrWhiteSpace(name))
            return null;
        return transforms.FirstOrDefault(transform =>
            transform != null &&
            string.Equals(transform.name, name, System.StringComparison.OrdinalIgnoreCase));
    }

    void TryAddSwayBoneCollider(Component collider)
    {
        if (collider == null) return;

        var marker = collider.transform;
        if (marker == null || collisionProxies.Any(proxy => proxy.marker == marker && proxy.hasOriginalCapsule))
            return;

        var key = GetColliderClassificationKey(marker).ToLowerInvariant();
        var affectsHair = AffectsHair(key);
        var affectsSkirt = AffectsSkirt(key);
        if (!affectsHair && !affectsSkirt)
            return;

        var proxy = new CollisionProxy
        {
            marker = marker,
            affectsHair = affectsHair,
            affectsSkirt = affectsSkirt,
            key = key
        };
        TryReadOriginalCapsule(marker, proxy);
        if (!proxy.hasOriginalCapsule || !IsUsableColliderRadius(proxy, modelHeight))
            return;

        collisionProxies.Add(proxy);
    }

    void TryAddMagicaCollider(Component collider)
    {
        if (collider == null) return;

        var key = GetColliderClassificationKey(collider.transform).ToLowerInvariant();
        var affectsHair = AffectsHair(key);
        var affectsSkirt = AffectsSkirt(key);
        if (!affectsHair && !affectsSkirt)
            return;

        var proxy = new CollisionProxy
        {
            marker = collider.transform,
            affectsHair = affectsHair,
            affectsSkirt = affectsSkirt,
            fromMagicaCollider = true,
            key = key
        };

        var type = collider.GetType();
        if (type.FullName == "MagicaCloth2.MagicaCapsuleCollider")
        {
            proxy.hasOriginalCapsule = true;
            var size = ReadMagicaSize(collider);
            var startRadius = Mathf.Max(0f, size.x);
            var radiusSeparation = ReadBoolField(collider, "radiusSeparation");
            var alignedOnCenter = ReadBoolField(collider, "alignedOnCenter");
            var endRadius = Mathf.Max(0f, radiusSeparation ? size.y : size.x);
            var length = Mathf.Max(0f, size.z);
            var dir = ReadMagicaCapsuleDirection(collider).normalized;
            if (dir.sqrMagnitude < 0.000001f) dir = Vector3.up;

            var center = ReadVector3Field(collider, "center");
            PrismMagicaColliderGeometry.CapsulePoints(center, dir, length,
                startRadius, endRadius, alignedOnCenter,
                out proxy.localPoint0, out proxy.localPoint1);

            proxy.originalRadius0 = startRadius;
            proxy.originalRadius1 = endRadius;
        }
        else if (type.FullName == "MagicaCloth2.MagicaSphereCollider")
        {
            proxy.hasOriginalCapsule = true;
            var size = ReadMagicaSize(collider);
            var center = ReadVector3Field(collider, "center");
            proxy.localPoint0 = center;
            proxy.localPoint1 = center;
            proxy.originalRadius0 = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            proxy.originalRadius1 = proxy.originalRadius0;
        }
        else if (type.FullName == "MagicaCloth2.MagicaPlaneCollider")
        {
            proxy.isPlane = true;
            proxy.localPlaneCenter = ReadVector3Field(collider, "center");
            proxy.localPlaneNormal = Vector3.up;
        }
        else
        {
            return;
        }

        if (!IsUsableColliderRadius(proxy, modelHeight))
            return;

        collisionProxies.Add(proxy);
    }

    void PruneDuplicateCollisionProxies()
    {
        if (collisionProxies == null || collisionProxies.Count <= 1)
            return;

        var remove = new HashSet<CollisionProxy>();
        var nearDistance = Mathf.Max(0.08f, modelHeight * 0.16f);
        foreach (var proxy in collisionProxies)
        {
            if (proxy == null || proxy.marker == null)
                continue;
            if (proxy.fromMagicaCollider || proxy.marker.name.IndexOf("Collider", System.StringComparison.OrdinalIgnoreCase) >= 0)
                continue;

            var proxyPart = GetBroadColliderPart(proxy.key);
            if (string.IsNullOrEmpty(proxyPart))
                continue;

            var proxyCenter = GetProxyWorldCenter(proxy);
            foreach (var other in collisionProxies)
            {
                if (other == null || other == proxy || other.marker == null)
                    continue;
                if (!other.fromMagicaCollider && other.marker.name.IndexOf("Collider", System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (GetBroadColliderPart(other.key) != proxyPart)
                    continue;
                if ((GetProxyWorldCenter(other) - proxyCenter).sqrMagnitude > nearDistance * nearDistance)
                    continue;

                remove.Add(proxy);
                break;
            }
        }

        if (remove.Count > 0)
            collisionProxies.RemoveAll(remove.Contains);
    }

    static string GetBroadColliderPart(string key)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;
        if (key.Contains("head") || key.Contains("atama")) return "head";
        if (key.Contains("neck")) return "neck";
        if (key.Contains("forearm")) return "forearm";
        if (key.Contains("arm") || key.Contains("hand")) return "arm";
        if (key.Contains("shoulder") || key.Contains("kata")) return "shoulder";
        if (key.Contains("chest") || key.Contains("bust")) return "chest";
        if (key.Contains("spine")) return "spine";
        if (key.Contains("thigh") || key.Contains("upleg")) return "thigh";
        if (key.Contains("leg")) return "leg";
        if (key.Contains("hip")) return "hips";
        return string.Empty;
    }

    static Vector3 GetProxyWorldCenter(CollisionProxy proxy)
    {
        if (proxy == null || proxy.marker == null)
            return Vector3.zero;
        if (proxy.isPlane)
            return proxy.marker.TransformPoint(proxy.localPlaneCenter);
        if (!proxy.hasOriginalCapsule)
            return proxy.marker.position;
        return Vector3.Lerp(
            proxy.marker.TransformPoint(proxy.localPoint0),
            proxy.marker.TransformPoint(proxy.localPoint1),
            0.5f);
    }

    void UpdateDynamicCollisionProxyMotion(float dt)
    {
        if (collisionProxies == null || collisionProxies.Count == 0)
            return;

        var safeDt = Mathf.Max(dt, 0.0001f);
        foreach (var proxy in collisionProxies)
        {
            if (proxy == null || proxy.marker == null || proxy.isPlane)
                continue;

            var center = GetProxyWorldCenter(proxy);
            var targetDynamicRadius = 0f;
            if (proxy.hasMotionState)
            {
                var speed = (center - proxy.previousCenter).magnitude / safeDt;
                targetDynamicRadius = EstimateDynamicColliderRadius(proxy.key, speed);
            }

            var shrink = EstimateDynamicColliderShrink(proxy.key);
            var blend = targetDynamicRadius > proxy.dynamicRadius ? 0.42f : shrink;
            proxy.dynamicRadius = Mathf.Lerp(proxy.dynamicRadius, targetDynamicRadius, Mathf.Clamp01(blend));
            proxy.previousCenter = center;
            proxy.hasMotionState = true;
        }
    }

    static bool HasRestoredDynamicCollisionTuning()
    {
        return PRISM.SwayString.speedToCollideSize > 0f ||
               PRISM.SwayString.shoulderCollideSize > 0f ||
               PRISM.SwayString.elbowCollideSize > 0f ||
               PRISM.SwayString.handCollideSize > 0f;
    }

    float EstimateDynamicColliderRadius(string key, float speed)
    {
        if (speed <= 0.0001f || modelHeight <= 0f)
            return 0f;

        key = (key ?? string.Empty).ToLowerInvariant();
        if (!(key.Contains("shoulder") ||
              key.Contains("arm") ||
              key.Contains("forearm") ||
              key.Contains("hand") ||
              key.Contains("chest") ||
              key.Contains("bust")))
            return 0f;

        // Restored from PRISM.SwayString.cctor (RVA 0x48E2340):
        // speedToCollideSize=0.6, shoulder=1.0, elbow=0.8, hand=0.6 (+ shrink rates).
        // These are motion-expansion tunings, not permanent world capsule radii.
        // Treating size=1.0 as WorldScalar would always pin to the height cap and
        // recreate early bounce on arms/shoulders even when the mesh is still far.
        if (!HasRestoredDynamicCollisionTuning())
            return 0f;

        var authoredSize = 0f;
        if (key.Contains("hand"))
            authoredSize = PRISM.SwayString.handCollideSize;
        else if (key.Contains("forearm") || key.Contains("arm") || key.Contains("elbow"))
            authoredSize = PRISM.SwayString.elbowCollideSize;
        else if (key.Contains("shoulder"))
            authoredSize = PRISM.SwayString.shoulderCollideSize;
        else if (key.Contains("chest") || key.Contains("bust"))
            authoredSize = Mathf.Max(PRISM.SwayString.shoulderCollideSize, PRISM.SwayString.elbowCollideSize) * 0.55f;
        if (authoredSize <= 0f)
            return 0f;

        // Growth: speed * speedToCollideSize, scaled to character height.
        // Cap: authored size as a fraction of a small body pad (~1.2% height at 1.0).
        var speedGain = Mathf.Max(0f, PRISM.SwayString.speedToCollideSize);
        var growth = speed * speedGain * modelHeight * 0.0028f;
        var maxPad = modelHeight * 0.012f * Mathf.Clamp(authoredSize, 0f, 1.5f);
        return Mathf.Min(growth, maxPad);
    }

    static float EstimateDynamicColliderShrink(string key)
    {
        key = (key ?? string.Empty).ToLowerInvariant();
        var value = 0f;
        if (key.Contains("hand"))
            value = PRISM.SwayString.handCollideShrinkRate;
        else if (key.Contains("forearm") || key.Contains("arm") || key.Contains("elbow"))
            value = PRISM.SwayString.elbowCollideShrinkRate;
        else if (key.Contains("shoulder"))
            value = PRISM.SwayString.shoulderCollideShrinkRate;

        if (value <= 0f)
            return 0.58f;

        // Serialized shrink rates in the game are authored as an easing
        // strength, not a world distance.  Keep the viewer interpretation
        // bounded so a bad default cannot make collision bubbles linger.
        return Mathf.Clamp01(value);
    }

    Vector3 ResolveGameCollisions(Segment segment, Vector3 basePosition, Vector3 candidate, float boneLength)
    {
        var hair = segment != null && segment.hair;
        var cloth = segment != null && !segment.hair && !segment.accessory;
        var hasMagicaColliderWhitelist =
            segment != null &&
            segment.gameAllowedColliderMarkers != null &&
            segment.gameAllowedColliderMarkers.Count > 0;

        // Cloth/skirt: SwayString.calcedParam already carries the authored
        // hips/leg capsule set (often ~8-10). Magica particle cloth can rely on
        // a shorter colliderList, but the bone-chain preview needs the Sway set
        // as a first-class resolve, not only a weak supplement after Magica.
        // Hair/accessory keep Magica-first so large body proxies do not bounce
        // strands early.
        if (!preferMagicaProfileColliders || !hasMagicaColliderWhitelist || cloth)
        {
            var resolvedOwnerColliders = TryResolveSwayStringCollisions(segment, basePosition, ref candidate, boneLength);
            if (resolvedOwnerColliders && !combineSwayStringAndSharedColliders && !cloth)
                return candidate;
        }

        if (collisionProxies == null || collisionProxies.Count == 0) return candidate;
        var particleRadius = GetSegmentParticleRadius(segment, 1f, hair);
        var sampleRates = GetCollisionSampleRates(segment);
        // Cloth already resolved full Sway calcedParam capsules. Shared/Magica
        // proxies often duplicate hips/legs; keep them as a gap-fill layer so
        // double eject does not harden the skirt into a board.
        var clothSharedScale = cloth ? 0.34f : 1f;

        // Keep this close to the game's SwayBoneCollider path: resolve against
        // authored capsules with original radii.  The optional chain samples
        // are soft and never radius-inflated, so they reduce tunnelling without
        // causing the old "bounces before touching" behavior.
        // Skirts get one extra soft pass: long cloth edges tunnel more easily
        // than hair tips when only 2 iterations are used.
        var passes = Mathf.Clamp(collisionIterations, 1, 4);
        if (!hair && segment != null && !segment.accessory)
            passes = Mathf.Clamp(passes + 1, 1, 4);
        for (var pass = 0; pass < passes; pass++)
        {
            foreach (var proxy in GetAffectingCollisionProxies(segment,hair))
            {
                if (proxy?.marker == null || !ShouldProxyAffectSegment(proxy, segment, hair)) continue;
                if (proxy.isPlane)
                {
                    ResolvePlaneProxy(segment, basePosition, ref candidate, boneLength, proxy);
                    continue;
                }

                GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                var hairShellScale = GetMagicaHairShellParticleScale(proxy);
                var shellParticleRadius = particleRadius * hairShellScale;
                var radius0 = GetCollisionRadius(proxy, true, hair, shellParticleRadius);
                var radius1 = GetCollisionRadius(proxy, false, hair, shellParticleRadius);

                if (TryResolveEdgeCapsule(segment, basePosition, ref candidate, boneLength, point0, point1, radius0, radius1, proxy.key))
                {
                    var fromBase = candidate - basePosition;
                    if (fromBase.sqrMagnitude > 0.00000001f)
                        candidate = basePosition + fromBase.normalized * boneLength;
                }

                foreach (var rate in sampleRates)
                {
                    if (SkipPinnedClothEdgeSample(segment, basePosition, point0, point1, radius0, radius1, rate)) continue;
                    var sample = Vector3.LerpUnclamped(basePosition, candidate, rate);
                    var rateParticleRadius = GetSegmentParticleRadius(segment, rate, hair) * hairShellScale;
                    var rateRadius0 = radius0 + Mathf.Max(0f, rateParticleRadius - shellParticleRadius);
                    var rateRadius1 = radius1 + Mathf.Max(0f, rateParticleRadius - shellParticleRadius);
                    if (ExactCapsuleCollide(sample, out var resolved, point0, point1, rateRadius0, rateRadius1) < 0f)
                        continue;

                    var rawCorrection = resolved - sample;
                    if (IsBelowRestoredCollisionMinimum(segment, rawCorrection))
                        continue;
                    var correction = ApplyCollisionAllowance(segment, rawCorrection, rate, proxy.key);
                    if (correction.sqrMagnitude <= 0.0000000001f)
                        continue;
                    var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, rate, boneLength);
                    endpointCorrection *= GetMagicaHairShellResponseScale(proxy);
                    endpointCorrection *= clothSharedScale;
                    endpointCorrection = ApplyChestConstraint(segment, endpointCorrection, proxy.key);
                    var maxCorrection = boneLength;
                    if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
                        endpointCorrection = endpointCorrection.normalized * maxCorrection;
                    candidate += endpointCorrection;
                    TryApplyNativeChestMoveConstraint(segment, basePosition, ref candidate, endpointCorrection.magnitude, proxy.key, proxy.marker);

                    var fromBase = candidate - basePosition;
                    if (fromBase.sqrMagnitude > 0.00000001f)
                        candidate = basePosition + fromBase.normalized * boneLength;
                }
            }
        }

        // In the game the Magica profile collider list and the legacy
        // SwayString collider skin are both authored.  The viewer's Magica
        // classes are compatibility shells, so after the profile whitelist has
        // pushed the point we apply the legacy Sway capsules only as a small
        // corrective layer.  Doing this before the whitelist was the source of
        // the old "hair bounces before it touches the body" behavior.
        if (preferMagicaProfileColliders &&
            hasMagicaColliderWhitelist &&
            useOwnerSwayCollidersAsMagicaSupplement &&
            !cloth)
        {
            // Hair/accessory still use a weak Sway fill-in after Magica.
            // Cloth already resolved Sway as a primary pass above.
            TryResolveSwayStringCollisions(segment, basePosition, ref candidate, boneLength, true);
        }

        // Final deep-penetration sweep: after soft multi-sample/edge passes and
        // Magica limit soft-damping, fully eject any remaining large capsule
        // overlaps. Soft chain samples alone can leave mid-skirt bones inside
        // hips/legs; this tip-focused hard resolve matches live "no clipping"
        // better than raising body radii (which recreated early bounce).
        ResolveDeepCapsulePenetration(segment, basePosition, ref candidate, boneLength, hair);
        // Cloth primary contact is Sway calcedParam. Shared Magica proxies can
        // miss a hip/leg capsule instance that only lives on the owner string;
        // finish with a hard Sway deep eject so long skirts cannot rest inside
        // thighs after soft multi-sample damping.
        if (cloth)
        {
            ResolveDeepSwayStringPenetration(segment, basePosition, ref candidate, boneLength);
            ResolveClothTipHardEject(segment, basePosition, ref candidate, boneLength);
        }
            else if (hair || (segment != null && segment.accessory))
            {
                // Hair/acce tip hard eject against body capsules only (hair shells
                // skipped inside the helper). Soft path already handles shell feel.
                if (useHardHairTipEject)
                    ResolveHairTipHardEject(segment, basePosition, ref candidate, boneLength);
                SoftClampHairTipLength(segment, basePosition, ref candidate, boneLength);
                FinishHairTipEscape(segment, basePosition, ref candidate, boneLength);
            }
        // Magica selfCollision is usually off (selfMode=0) but still authors
        // surfaceThickness (~0.005). Use a lightweight tip-to-tip separation
        // for hair strands so neighboring chains do not fully collapse into
        // each other after body contact.
        if (hair)
            ResolveSoftHairTipSelfSeparation(segment, basePosition, ref candidate, boneLength);
        else if (cloth)
            ResolveSoftClothTipSelfSeparation(segment, basePosition, ref candidate, boneLength);
        return candidate;
    }

    float[] GetCollisionSampleRates(Segment segment)
    {
        if (useMidSegmentCollisionSamples)
            return MidTipCollisionSamples;

        if (!useSoftChainPointCollisionSamples || segment == null || segment.accessory)
            return TipOnlyCollisionSamples;

        if (segment.hair && segment.gameChainRate < 0.25f)
            return HairRootSoftCollisionSamples;

        // Long cloth chains tunnel more than hair tips; use denser samples so
        // hips/leg capsules catch mid-bone points before the tip alone pops out.
        if (!segment.hair && !segment.accessory)
            return SkirtSoftChainCollisionSamples;

        return SoftChainCollisionSamples;
    }

    Vector3 ApplyCollisionAllowance(Segment segment, Vector3 correction, float rate, string colliderKey = null)
    {
        var magnitude = correction.magnitude;
        if (segment == null || magnitude <= 0.0000001f)
            return correction;

        var allowance = GetSegmentCollisionAllowance(segment, rate, colliderKey);
        if (allowance <= 0f)
            return correction;

        // Native SwayBone keeps a small per-point allowRadius/feedback buffer.
        // Treat it as collision skin, not as permission for visible clipping:
        // only part of the penetration is softened and the cap is very small.
        var softened = Mathf.Min(allowance, magnitude * (segment.hair ? 0.45f : 0.30f));
        var remaining = magnitude - softened;
        if (remaining <= 0.0000001f)
            return Vector3.zero;
        return correction * (remaining / magnitude);
    }

    bool IsBelowRestoredCollisionMinimum(Segment segment, Vector3 correction)
    {
        var owner = segment != null ? segment.swayOwner : null;
        if (owner == null || owner.RestoredColliderMinimum <= 0f)
            return false;

        var magnitude = correction.magnitude;
        if (magnitude <= 0.0000001f)
            return true;

        var minimum = Mathf.Min(WorldScalar(owner.RestoredColliderMinimum), modelHeight * 0.004f);
        return minimum > 0f && magnitude < minimum;
    }

    float GetSegmentCollisionAllowance(Segment segment, float rate, string colliderKey = null)
    {
        if (segment == null)
            return 0f;

        var raw = 0f;
        var owner = segment.swayOwner;
        var points = owner != null ? owner.RestoredPoints : null;
        if (points != null)
        {
            foreach (var point in points)
            {
                if (point == null || point.transform == null)
                    continue;
                if (point.transform != segment.child && point.transform != segment.bone)
                    continue;
                if (point.allowRadius == null || point.allowRadius.Length == 0)
                    continue;

                var collideSlot = GetCollideSlotFromKey(colliderKey);
                if (collideSlot >= 0 && collideSlot < point.allowRadius.Length)
                {
                    raw = Mathf.Max(0f, point.allowRadius[collideSlot]);
                }
                else
                {
                    for (var i = 0; i < point.allowRadius.Length; i++)
                        raw = Mathf.Max(raw, point.allowRadius[i]);
                }
                break;
            }
        }

        if (raw <= 0f && owner != null)
        {
            raw = Mathf.Lerp(
                Mathf.Max(0f, owner.RestoredAdditionalCollisionRoot),
                Mathf.Max(0f, owner.RestoredAdditionalCollisionEnd),
                Mathf.Clamp01(rate));
        }

        if (raw <= 0f)
            return 0f;

        var world = WorldScalar(raw);
        var maxWorld = modelHeight * (segment.hair ? 0.006f : 0.0035f);
        return Mathf.Min(world, maxWorld);
    }

    static int GetCollideSlotFromKey(string colliderKey)
    {
        if (string.IsNullOrEmpty(colliderKey))
            return -1;

        var key = colliderKey.ToLowerInvariant();
        var left = key.Contains("left") || key.Contains("_l") || key.Contains(" l_") || key.Contains(" l ");
        var right = key.Contains("right") || key.Contains("_r") || key.Contains(" r_") || key.Contains(" r ");

        if (key.Contains("head") || key.Contains("atama"))
            return (int)global::SwayString.Collide.Head;
        if (key.Contains("neck"))
            return (int)global::SwayString.Collide.Neck;
        if (key.Contains("shoulder") || key.Contains("kata"))
            return (int)global::SwayString.Collide.Shoulder;
        if (key.Contains("forearm"))
            return right ? (int)global::SwayString.Collide.ForeArmR : (int)global::SwayString.Collide.ForeArmL;
        if (key.Contains("arm") || key.Contains("hand"))
            return right ? (int)global::SwayString.Collide.ArmR : (int)global::SwayString.Collide.ArmL;
        if (key.Contains("chest") || key.Contains("bust"))
            return right ? (int)global::SwayString.Collide.ChestR : (int)global::SwayString.Collide.ChestL;
        if (key.Contains("spine"))
            return (int)global::SwayString.Collide.Spine;
        if (key.Contains("thigh") || key.Contains("upleg") || key.Contains("leg"))
            return right ? (int)global::SwayString.Collide.ThighR : (int)global::SwayString.Collide.ThighL;

        return -1;
    }

    Vector3 BuildCollisionEndpointCorrection(Segment segment, Vector3 correction, float rate, float boneLength)
    {
        var response = GetCollisionResponse(segment);
        if (rate >= 0.99f || useMidSegmentCollisionSamples)
            return correction * response / Mathf.Max(0.0001f, rate);

        // Soft chain collision: to move a point at rate T, the endpoint must
        // move roughly correction/T.  Full extrapolation was too aggressive and
        // made hair pop early, so use a partial game-like solve.  Skirt uses a
        // little less extrapolation than hair to avoid jitter.
        // Soft chain: full 1/rate endpoint extrapolation is too strong for bone
        // previews and creates early bounce / skirt flutter. Keep partial solve.
        var chainSoftness = 0.58f;
        if (segment != null && segment.accessory)
            chainSoftness = Mathf.Lerp(0.26f, 0.60f, Mathf.Clamp01(rate));
        else if (segment != null && segment.hair)
            chainSoftness = Mathf.Lerp(0.24f, 0.62f, Mathf.Clamp01(rate));
        else
            // Skirt soft-chain: denser samples still need enough endpoint travel
            // so mid-leg contact actually clears the capsule instead of leaving
            // residual tunnelling under large hip motion.
            chainSoftness = Mathf.Lerp(0.30f, 0.66f, Mathf.Clamp01(rate));
        return correction * response * chainSoftness / Mathf.Max(0.28f, rate);
    }

    Vector3 ResolveRestoredPlaneConstraints(
        Segment segment,
        Vector3 basePosition,
        Vector3 candidate,
        float boneLength)
    {
        var owner = segment != null ? segment.swayOwner : null;
        if (owner == null)
            return candidate;

        var before = candidate;
        var sampleRates = GetCollisionSampleRates(segment);
        foreach (var rate in sampleRates)
        {
            var sample = Vector3.LerpUnclamped(basePosition, candidate, rate);
            var resolved = sample;
            var radius = GetSegmentParticleRadius(segment, rate, segment.hair);
            var corrected = false;

            if (owner.planeCollide && TryResolveRestoredHitPlane(owner, ref resolved, radius))
                corrected = true;

            if (owner.xzPlaneCollide && TryResolveRestoredXzPlane(segment, basePosition, ref resolved, radius))
                corrected = true;

            if (!corrected)
                continue;

            var correction = ApplyCollisionAllowance(
                segment,
                resolved - sample,
                rate,
                owner.xzPlaneCollide ? "xzplane" : "plane");
            if (correction.sqrMagnitude <= 0.0000000001f)
                continue;

            var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, rate, boneLength);
            var maxCorrection = boneLength;
            if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
                endpointCorrection = endpointCorrection.normalized * maxCorrection;

            candidate += endpointCorrection;
            var fromBase = candidate - basePosition;
            if (fromBase.sqrMagnitude > 0.00000001f)
                candidate = basePosition + fromBase.normalized * boneLength;
        }

        return Vector3.Lerp(before, candidate, segment != null && segment.hair ? 0.72f : 0.58f);
    }

    bool TryResolveRestoredHitPlane(PRISM.SwayString owner, ref Vector3 pos, float radius)
    {
        if (owner == null)
            return false;

        var plane = owner.RestoredHitPlane;
        var normal = new Vector3(plane.x, plane.y, plane.z);
        if (normal.sqrMagnitude <= 0.000001f)
            return false;

        return ExactPlaneCollide(ref pos, plane, radius) > 0f;
    }

    bool TryResolveRestoredXzPlane(Segment segment, Vector3 basePosition, ref Vector3 pos, float radius)
    {
        if (segment == null || !segment.hair)
            return false;

        // In PRISM this branch is a specialized plane constraint.  When the
        // serialized plane is absent, use a conservative horizontal support
        // plane through the animated root so long hair does not dive through
        // the head/upper body root before capsule collision catches it.
        var plane = new Vector4(0f, 1f, 0f, basePosition.y - modelHeight * 0.025f);
        return ExactPlaneCollide(ref pos, plane, radius) > 0f;
    }

    Vector3 ResolveRestoredHeadFaceConstraints(
        Segment segment,
        Vector3 basePosition,
        Vector3 candidate,
        float boneLength)
    {
        var owner = segment != null ? segment.swayOwner : null;
        if (!useHairHeadSurfaceFallback ||
            segment == null ||
            !segment.hair ||
            owner == null ||
            !(owner.headCollide || owner.headXCollide || owner.headZCollide))
            return candidate;

        var before = candidate;
        var sampleRates = GetCollisionSampleRates(segment);
        foreach (var rate in sampleRates)
        {
            var sample = Vector3.LerpUnclamped(basePosition, candidate, rate);
            var resolved = sample;
            var particleRadius = GetSegmentParticleRadius(segment, rate, true);
            // Keep head-face proxy close to the Magica particle skin. The previous
            // +1% modelHeight inflate made hair bounce before reaching the body.
            var faceRadius = Mathf.Max(particleRadius, modelHeight * 0.0035f) + modelHeight * 0.0015f;
            var corrected = false;

            if (TryResolveSerializedHeadFace(owner, ref resolved, faceRadius))
                corrected = true;

            if (TryResolveProxyHeadFaces(owner, ref resolved, faceRadius))
                corrected = true;

            if (!corrected)
                continue;

            var correction = ApplyCollisionAllowance(segment, resolved - sample, rate, "headface");
            if (correction.sqrMagnitude <= 0.0000000001f)
                continue;

            var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, rate, boneLength);
            // Magica colliderList already covers head capsules for many hair groups.
            // Keep the face-proxy as a last-resort fill-in, not a second full shell.
            var hasMagicaWhitelist =
                segment.gameAllowedColliderMarkers != null &&
                segment.gameAllowedColliderMarkers.Count > 0;
            var faceScale = hasMagicaWhitelist
                ? Mathf.Lerp(0.12f, 0.28f, Mathf.Clamp01(rate))
                : Mathf.Lerp(0.24f, 0.54f, Mathf.Clamp01(rate));
            endpointCorrection *= faceScale;
            var maxCorrection = boneLength * (hasMagicaWhitelist ? 0.28f : 0.42f);
            if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
                endpointCorrection = endpointCorrection.normalized * maxCorrection;

            candidate += endpointCorrection;
            var fromBase = candidate - basePosition;
            if (fromBase.sqrMagnitude > 0.00000001f)
                candidate = basePosition + fromBase.normalized * boneLength;
        }

        return Vector3.Lerp(before, candidate, 0.62f);
    }

    bool TryResolveSerializedHeadFace(PRISM.SwayString owner, ref Vector3 pos, float radius)
    {
        if (owner == null || !owner.HasRestoredHeadCollider || owner.transform == null)
            return false;

        var point0 = owner.transform.TransformPoint(owner.headC0);
        var point1 = owner.transform.TransformPoint(owner.headC1);
        var r0 = WorldRadius(owner.transform, owner.headR0);
        var r1 = WorldRadius(owner.transform, owner.headR1);
        var headRadius = Mathf.Max(r0, r1);
        if (headRadius <= 0.0001f)
            return false;

        var axis = point1 - point0;
        var up = axis.sqrMagnitude > 0.000001f ? axis.normalized : owner.transform.up;
        var right = owner.transform.right;
        var forward = owner.transform.forward;
        var center = (point0 + point1) * 0.5f;
        var halfHeight = Mathf.Max(axis.magnitude * 0.65f, headRadius);
        var halfWidth = headRadius * 1.35f;
        return TryResolveHeadFaceSet(owner, ref pos, center, up, right, forward, halfHeight, halfWidth, radius);
    }

    bool TryResolveProxyHeadFaces(PRISM.SwayString owner, ref Vector3 pos, float radius)
    {
        if (owner == null || collisionProxies == null)
            return false;

        var corrected = false;
        foreach (var proxy in collisionProxies)
        {
            if (proxy?.marker == null || proxy.isPlane)
                continue;

            var key = proxy.key ?? string.Empty;
            if (!key.Contains("head") && !proxy.marker.name.ToLowerInvariant().Contains("head"))
                continue;

            GetCapsuleWorldPoints(proxy,out var point0,out var point1);
            var r0 = GetCollisionRadius(proxy, true, true, 0f);
            var r1 = GetCollisionRadius(proxy, false, true, 0f);
            var headRadius = Mathf.Max(r0, r1);
            if (headRadius <= 0.0001f)
                continue;

            var axis = point1 - point0;
            var up = axis.sqrMagnitude > 0.000001f ? axis.normalized : proxy.marker.up;
            var right = proxy.marker.right;
            var forward = proxy.marker.forward;
            var center = (point0 + point1) * 0.5f;
            var halfHeight = Mathf.Max(axis.magnitude * 0.62f, headRadius);
            var halfWidth = headRadius * 1.28f;
            corrected |= TryResolveHeadFaceSet(owner, ref pos, center, up, right, forward, halfHeight, halfWidth, radius);
        }

        return corrected;
    }

    bool TryResolveHeadFaceSet(
        PRISM.SwayString owner,
        ref Vector3 pos,
        Vector3 center,
        Vector3 up,
        Vector3 right,
        Vector3 forward,
        float halfHeight,
        float halfWidth,
        float radius)
    {
        if (owner == null || radius <= 0f)
            return false;

        up = SafeNormal(up, Vector3.up);
        right = SafeNormal(right, Vector3.right);
        forward = SafeNormal(forward, Vector3.forward);
        if (Vector3.Cross(right, up).sqrMagnitude <= 0.000001f)
            return false;

        var corrected = false;
        var faceOffset = Mathf.Max(0.0001f, halfWidth * 0.78f);
        var faceRadius = Mathf.Max(radius, halfWidth * 0.16f);
        if (owner.headZCollide || owner.headCollide)
        {
            corrected |= TryResolveHeadFaceQuad(ref pos, center + forward * faceOffset, up, right, forward, halfHeight, halfWidth, faceRadius);
            corrected |= TryResolveHeadFaceQuad(ref pos, center - forward * faceOffset, up, -right, -forward, halfHeight, halfWidth, faceRadius);
        }

        if (owner.headXCollide || owner.headCollide)
        {
            corrected |= TryResolveHeadFaceQuad(ref pos, center + right * faceOffset, up, -forward, right, halfHeight, halfWidth, faceRadius);
            corrected |= TryResolveHeadFaceQuad(ref pos, center - right * faceOffset, up, forward, -right, halfHeight, halfWidth, faceRadius);
        }

        return corrected;
    }

    static bool TryResolveHeadFaceQuad(
        ref Vector3 pos,
        Vector3 center,
        Vector3 up,
        Vector3 tangent,
        Vector3 front,
        float halfHeight,
        float halfWidth,
        float radius)
    {
        var topLeft = center + up * halfHeight - tangent * halfWidth;
        var topRight = center + up * halfHeight + tangent * halfWidth;
        var bottomLeft = center - up * halfHeight - tangent * halfWidth;
        var bottomRight = center - up * halfHeight + tangent * halfWidth;
        var before = pos;
        var frontPoint = center + front * Mathf.Max(radius, 0.0001f);

        var hit = global::SwayBoneCollider.FaceCollide(ref pos, topLeft, bottomLeft, bottomRight, frontPoint, radius) > 0f;
        hit |= global::SwayBoneCollider.FaceCollide(ref pos, topLeft, bottomRight, topRight, frontPoint, radius) > 0f;

        if (!hit)
        {
            // The native helper is front-sided.  Runtime data can be mirrored
            // between character prefabs, so allow a tiny two-sided fallback
            // while keeping the same triangle/radius test.
            pos = before;
            var backRadius = radius * 0.72f;
            var backPoint = center - front * Mathf.Max(backRadius, 0.0001f);
            hit = global::SwayBoneCollider.FaceCollide(ref pos, topRight, bottomRight, bottomLeft, backPoint, backRadius) > 0f;
            hit |= global::SwayBoneCollider.FaceCollide(ref pos, topRight, bottomLeft, topLeft, backPoint, backRadius) > 0f;
        }

        return hit;
    }

    static Vector3 SafeNormal(Vector3 value, Vector3 fallback)
    {
        return value.sqrMagnitude > 0.000001f ? value.normalized : fallback.normalized;
    }

    Vector3 ResolveHairHeadSurfaceFallback(
        Segment segment,
        Vector3 basePosition,
        Vector3 candidate,
        float boneLength)
    {
        var owner = segment != null ? segment.swayOwner : null;
        if (!useHairHeadSurfaceFallback ||
            segment == null ||
            !segment.hair ||
            owner == null ||
            !(owner.headCollide || owner.headXCollide || owner.headZCollide) ||
            owner.HasRestoredHeadCollider ||
            collisionProxies == null ||
            collisionProxies.Count == 0)
            return candidate;

        var before = candidate;
        var sampleRates = GetCollisionSampleRates(segment);
        foreach (var proxy in collisionProxies)
        {
            if (proxy?.marker == null || proxy.isPlane)
                continue;
            var key = proxy.key ?? string.Empty;
            if (!key.Contains("head") && !proxy.marker.name.ToLowerInvariant().Contains("head"))
                continue;

            GetCapsuleWorldPoints(proxy,out var point0,out var point1);
            var radius0 = GetCollisionRadius(proxy, true, true, 0f) + modelHeight * 0.003f;
            var radius1 = GetCollisionRadius(proxy, false, true, 0f) + modelHeight * 0.003f;
            if (radius0 <= 0f && radius1 <= 0f)
                continue;

            foreach (var rate in sampleRates)
            {
                var sample = Vector3.LerpUnclamped(basePosition, candidate, rate);
                var particleRadius = GetSegmentParticleRadius(segment, rate, true);
                if (ExactCapsuleCollide(sample, out var resolved, point0, point1, radius0 + particleRadius, radius1 + particleRadius) < 0f)
                    continue;

                var correction = ApplyCollisionAllowance(segment, resolved - sample, rate, key);
                if (correction.sqrMagnitude <= 0.0000000001f)
                    continue;

                var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, rate, boneLength);
                endpointCorrection *= Mathf.Lerp(0.34f, 0.72f, Mathf.Clamp01(rate));
                var maxCorrection = boneLength * 0.65f;
                if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
                    endpointCorrection = endpointCorrection.normalized * maxCorrection;

                candidate += endpointCorrection;
                var fromBase = candidate - basePosition;
                if (fromBase.sqrMagnitude > 0.00000001f)
                    candidate = basePosition + fromBase.normalized * boneLength;
            }
        }

        return Vector3.Lerp(before, candidate, 0.72f);
    }

    Vector3 ResolveRestoredSwayPointConstraint(
        Segment segment,
        Vector3 basePosition,
        Vector3 candidate,
        float boneLength)
    {
        if (!useRestoredSwayPointConstraints || segment == null || segment.swayPoint == null)
            return candidate;

        var point = segment.swayPoint;
        if (point.transform == null)
            return candidate;

        var pointLength = point.lenFromParent > 0.00001f ? point.lenFromParent : boneLength;
        if (boneLength > 0.00001f)
            pointLength = Mathf.Clamp(pointLength, boneLength * 0.65f, boneLength * 1.35f);

        var parentPosition = basePosition;
        if (segment.swayParentPoint != null && segment.swayParentPoint.transform != null)
        {
            // Prefer the simulated parent point when it has already been
            // solved this frame.  This mirrors the native point array, where a
            // child is constrained against its parent's calculated position,
            // not only the current Transform pose.
            var parentPointPosition = segment.swayParentPoint.pos;
            if ((parentPointPosition - basePosition).sqrMagnitude < boneLength * boneLength * 4f)
                parentPosition = Vector3.Lerp(basePosition, parentPointPosition, 0.35f);
        }

        var direction = candidate - parentPosition;
        if (direction.sqrMagnitude <= 0.0000001f)
            direction = candidate - basePosition;
        if (direction.sqrMagnitude <= 0.0000001f)
            return candidate;

        direction.Normalize();
        var constrained = parentPosition + direction * pointLength;
        if (boneLength > 0.00001f)
        {
            var fromBone = constrained - basePosition;
            if (fromBone.sqrMagnitude > 0.0000001f)
                constrained = basePosition + fromBone.normalized * boneLength;
        }

        return Vector3.Lerp(candidate, constrained, segment.hair ? 0.55f : 0.42f);
    }

    void StoreRestoredSwayPointState(Segment segment, Vector3 basePosition, Vector3 candidate)
    {
        if (!useRestoredSwayPointConstraints || segment == null || segment.swayPoint == null)
            return;

        var point = segment.swayPoint;
        var previous = point.pos;
        if ((previous - candidate).sqrMagnitude > modelHeight * modelHeight * 16f)
            previous = candidate;

        point.v = candidate - previous;
        point.pos = candidate;
        point.zeroPos = basePosition;
    }

    bool TryResolveEdgeCapsule(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength,
        Vector3 capsulePoint0,
        Vector3 capsulePoint1,
        float radius0,
        float radius1,
        string colliderKey = null)
    {
        var useProfileEdgeCollision = segment != null && segment.magicaColliderCollisionMode == 2;
        // Cloth bone-chain previews need segment-vs-capsule edge contact even when
        // a recovered Magica profile forgot mode=2; otherwise only tip samples
        // fire and mid-thigh skirts tunnel during large hip swings.
        var clothEdgeFallback = segment != null && !segment.hair && !segment.accessory;
        if ((!useSoftMidSegmentCollisionSamples && !useEdgeCapsuleCollisionSamples && !useProfileEdgeCollision && !clothEdgeFallback) ||
            segment == null ||
            segment.accessory)
        {
            return false;
        }

        var edge = candidate - basePosition;
        if (edge.sqrMagnitude < 0.00000001f)
            return false;

        ClosestSegmentParameters(
            basePosition,
            candidate,
            capsulePoint0,
            capsulePoint1,
            out var edgeRate,
            out var capsuleRate);

        if (edgeRate <= 0.04f || edgeRate >= 0.995f)
            return false;

        var edgePoint = Vector3.LerpUnclamped(basePosition, candidate, edgeRate);
        var capsulePoint = Vector3.LerpUnclamped(capsulePoint0, capsulePoint1, capsuleRate);
        // Callers already pass radii that include particle skin (or a hair-shell
        // scaled skin). Do not add particle radius a second time here; that was
        // a major early-bounce source for Magica Edge mode.
        var radius = Mathf.Lerp(radius0, radius1, Mathf.Clamp01(capsuleRate));
        if (radius <= 0f)
            return false;

        var radial = edgePoint - capsulePoint;
        var distanceSquared = radial.sqrMagnitude;
        if (distanceSquared <= 0.0000000001f || distanceSquared >= radius * radius)
            return false;

        var distance = Mathf.Sqrt(distanceSquared);
        var correction = ApplyCollisionAllowance(segment, radial * (radius / distance - 1f), edgeRate, colliderKey);
        if (correction.sqrMagnitude <= 0.0000000001f)
            return false;
        var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, edgeRate, boneLength);
        // Soften large Magica hair-area shells on the edge path too.
        if (!string.IsNullOrEmpty(colliderKey))
        {
            var key = colliderKey.ToLowerInvariant();
            if (key.Contains("hairback") || key.Contains("hairfront"))
                endpointCorrection *= 0.40f;
        }
        var maxCorrection = boneLength;
        if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
            endpointCorrection = endpointCorrection.normalized * maxCorrection;

        candidate += endpointCorrection;
        return true;
    }

    void ResolvePlaneProxy(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength,
        CollisionProxy proxy)
    {
        if (segment == null || proxy == null || proxy.marker == null)
            return;

        var center = proxy.marker.TransformPoint(proxy.localPlaneCenter);
        var normal = proxy.marker.TransformDirection(proxy.localPlaneNormal).normalized;
        if (normal.sqrMagnitude < 0.000001f)
            return;

        var plane = new Vector4(normal.x, normal.y, normal.z, Vector3.Dot(normal, center));
        var sampleRates = GetCollisionSampleRates(segment);
        foreach (var rate in sampleRates)
        {
            var sample = Vector3.LerpUnclamped(basePosition, candidate, rate);
            var resolved = sample;
            var particleRadius = GetSegmentParticleRadius(segment, rate, segment.hair);
            if (ExactPlaneCollide(ref resolved, plane, particleRadius) <= 0f)
                continue;

            var correction = resolved - sample;
            correction = ApplyCollisionAllowance(segment, correction, rate, proxy.key);
            if (correction.sqrMagnitude <= 0.0000000001f)
                continue;
            var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, rate, boneLength);
            var maxCorrection = boneLength;
            if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
                endpointCorrection = endpointCorrection.normalized * maxCorrection;

            candidate += endpointCorrection;
            var fromBase = candidate - basePosition;
            if (fromBase.sqrMagnitude > 0.00000001f)
                candidate = basePosition + fromBase.normalized * boneLength;
        }
    }

    static void ClosestSegmentParameters(
        Vector3 p1,
        Vector3 q1,
        Vector3 p2,
        Vector3 q2,
        out float s,
        out float t)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        var a = Vector3.Dot(d1, d1);
        var e = Vector3.Dot(d2, d2);
        var f = Vector3.Dot(d2, r);

        if (a <= 0.00000001f && e <= 0.00000001f)
        {
            s = 0f;
            t = 0f;
            return;
        }

        if (a <= 0.00000001f)
        {
            s = 0f;
            t = Mathf.Clamp01(f / e);
            return;
        }

        var c = Vector3.Dot(d1, r);
        if (e <= 0.00000001f)
        {
            t = 0f;
            s = Mathf.Clamp01(-c / a);
            return;
        }

        var b = Vector3.Dot(d1, d2);
        var denominator = a * e - b * b;
        s = denominator != 0f ? Mathf.Clamp01((b * f - c * e) / denominator) : 0f;
        t = (b * s + f) / e;

        if (t < 0f)
        {
            t = 0f;
            s = Mathf.Clamp01(-c / a);
        }
        else if (t > 1f)
        {
            t = 1f;
            s = Mathf.Clamp01((b - c) / a);
        }
    }

    float GetCollisionResponse(Segment segment)
    {
        if (useMidSegmentCollisionSamples)
            return 1f;
        if (segment == null)
            return 1f;
        var chainRate = Mathf.Clamp01(segment.gameChainRate);
        if (segment.accessory)
            return Mathf.Clamp(hairCollisionResponse, 0.1f, 1f) * Mathf.Lerp(0.68f, 0.88f, chainRate);
        if (segment.hair)
            return Mathf.Clamp(hairCollisionResponse, 0.1f, 1f) * Mathf.Lerp(0.78f, 1f, chainRate);
        return Mathf.Clamp(skirtCollisionResponse, 0.1f, 1f) * Mathf.Lerp(0.78f, 1f, chainRate);
    }

    Vector3 GetRestoredWindAcceleration(Segment segment, float chainRate, float frameAdjustment)
    {
        if (restoredWindScale <= 0f || restoredWindVector.sqrMagnitude <= 0.0000001f || segment == null)
            return Vector3.zero;

        // Native SwayStringData carries a per-string windVector.  The viewer
        // exposes a scene-level restored vector until live/scene extraction can
        // populate per-string values.  Apply it mostly to free tips; roots stay
        // locked to animation.
        var categoryScale = segment.accessory ? 0.22f : (segment.hair ? 0.34f : 0.18f);
        if (segment.hasMagicaProfileTuning)
            categoryScale *= Mathf.Clamp01(segment.magicaProfileWindInfluence);
        var chainScale = Mathf.Lerp(0.08f, 1f, Mathf.Clamp01(chainRate));
        return restoredWindVector * Mathf.Clamp(restoredWindScale, 0f, 2f) * categoryScale * chainScale * Mathf.Max(0.05f, frameAdjustment);
    }

    static float ApplyMagicaProfileDamping(Segment segment, float value, bool dampingMode = false)
    {
        if (segment == null || !segment.hasMagicaProfileTuning)
            return value;

        var damping = Mathf.Clamp01(segment.magicaProfileDamping);
        if (damping <= 0f)
            return value;

        // MagicaCloth damping is authored per cloth group.  The viewer keeps
        // the original PRISM.SwayString force values, then lets this profile
        // trim velocity retention.  This preserves game-authored bend/gravity
        // while restoring group differences such as HAIR_Back=0.4 and
        // HAIR_Pony=0.005 from the live dump.
        if (dampingMode)
            return Mathf.Clamp01(Mathf.Max(value, damping * 0.75f));

        var categoryScale = segment.accessory ? 0.55f : (segment.hair ? 0.72f : 0.62f);
        var profileRetention = Mathf.Clamp(1f - damping * categoryScale, 0.25f, 1f);
        return Mathf.Min(value, profileRetention);
    }

    static float ApplyMagicaSpringPower(Segment segment, float stiffness)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            !segment.magicaSpringUse ||
            segment.magicaSpringPower <= 0f ||
            stiffness <= 0f)
            return stiffness;

        // Magica spring power is an additional pose-restoring constraint, not
        // a replacement for PRISM.SwayString forceParam.  Most recovered cloth
        // groups already carry authored bend/deform values, so fold springPower
        // in as a small multiplier.  This gives groups with authored Magica
        // spring settings a firmer game-like settle without reintroducing the
        // over-stiff "board hair" problem.
        var power = Mathf.Clamp01(segment.magicaSpringPower);
        var categoryScale = segment.accessory ? 0.18f : (segment.hair ? 0.22f : 0.16f);
        // springNoise is recovered from MagicaCloth2; live samples currently
        // report 0. When present it slightly detunes spring power so adjacent
        // strands do not settle in perfect lockstep.
        var noise = Mathf.Clamp01(segment.magicaSpringNoise);
        if (noise > 0f)
        {
            var hash = (segment.bone != null ? segment.bone.GetInstanceID() : 0) * 0.0001f;
            var phase = Mathf.Abs(Mathf.Sin(hash * 12.9898f) * 43758.5453f) % 1f;
            power *= 1f + (phase - 0.5f) * noise * 0.18f;
            power = Mathf.Clamp01(power);
        }
        return stiffness * (1f + power * categoryScale);
    }

    static float ApplyMagicaBendingVelocityRetention(Segment segment, float retainedVelocity, float chainRate)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaTriangleBendingStiffness <= 0f)
            return retainedVelocity;

        // triangleBendingConstraint is a mesh/particle cloth constraint in the
        // native solver.  This preview is bone-chain based, so translate it to
        // a small stability term instead of pretending to solve triangles.
        // Root-side points need the most help; tips keep more freedom.
        var stiffness = Mathf.Clamp01(segment.magicaTriangleBendingStiffness);
        var rootWeight = 1f - Mathf.Clamp01(chainRate);
        var categoryScale = segment.accessory ? 0.035f : (segment.hair ? 0.055f : 0.085f);
        var retentionScale = 1f - stiffness * Mathf.Lerp(categoryScale * 0.45f, categoryScale, rootWeight);
        return Mathf.Clamp01(retainedVelocity * Mathf.Clamp(retentionScale, 0.82f, 1f));
    }

    static float ApplyMagicaBendingDamping(Segment segment, float damping, float chainRate)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaTriangleBendingStiffness <= 0f)
            return damping;

        var stiffness = Mathf.Clamp01(segment.magicaTriangleBendingStiffness);
        var rootWeight = 1f - Mathf.Clamp01(chainRate);
        var categoryScale = segment.accessory ? 0.018f : (segment.hair ? 0.026f : 0.04f);
        return Mathf.Clamp01(damping + stiffness * Mathf.Lerp(categoryScale * 0.45f, categoryScale, rootWeight));
    }

    static float ApplyMagicaBendingStiffness(Segment segment, float stiffnessValue, float chainRate)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaTriangleBendingStiffness <= 0f ||
            stiffnessValue <= 0f)
            return stiffnessValue;

        var stiffness = Mathf.Clamp01(segment.magicaTriangleBendingStiffness);
        var rootWeight = 1f - Mathf.Clamp01(chainRate);
        var categoryScale = segment.accessory ? 0.035f : (segment.hair ? 0.045f : 0.075f);
        return stiffnessValue * (1f + stiffness * Mathf.Lerp(categoryScale * 0.4f, categoryScale, rootWeight));
    }

    static Vector3 GetMagicaCentrifugalAcceleration(
        Segment segment,
        Quaternion baseRotation,
        Vector3 basePosition,
        float boneLength,
        float dt,
        float chainRate,
        float frameAdjustment)
    {
        // Game skirts hang; viewer centrifugal profile often becomes lift.
        if (segment != null && !segment.hair && !segment.accessory)
            return Vector3.zero;

        // Skirt centrifugal often reads as lift in the viewer preview path.
        if (segment == null || (!segment.hair && !segment.accessory))
            return Vector3.zero;

        if (!segment.hasMagicaProfileTuning ||
            segment.magicaProfileCentrifugalAcceleration <= 0f ||
            boneLength <= 0.00001f ||
            dt <= 0.000001f ||
            !IsValidQuaternion(segment.previousBaseRotation))
        {
            return Vector3.zero;
        }

        var delta = baseRotation * Quaternion.Inverse(segment.previousBaseRotation);
        delta.ToAngleAxis(out var angleDegrees, out var axis);
        if (angleDegrees > 180f)
            angleDegrees -= 360f;
        if (axis.sqrMagnitude <= 0.000001f)
            return Vector3.zero;

        var angularSpeed = Mathf.Abs(angleDegrees) * Mathf.Deg2Rad / dt;
        if (angularSpeed <= 0.0001f)
            return Vector3.zero;

        axis.Normalize();
        var radial = segment.tip - basePosition;
        if (radial.sqrMagnitude <= 0.000001f)
            radial = baseRotation * segment.childLocalOffset;
        var outward = radial - Vector3.Dot(radial, axis) * axis;
        if (outward.sqrMagnitude <= 0.000001f)
            return Vector3.zero;

        outward.Normalize();
        var profile = Mathf.Clamp01(segment.magicaProfileCentrifugalAcceleration);
        var categoryScale = segment.accessory ? 0.18f : (segment.hair ? 0.32f : 0.42f);
        var depthScale = Mathf.Lerp(0.25f, 1f, Mathf.Clamp01(chainRate));
        var acceleration = angularSpeed * angularSpeed * boneLength * profile * categoryScale * depthScale;
        acceleration = Mathf.Min(acceleration, boneLength * (segment.hair ? 42f : 36f));
        return outward * acceleration * Mathf.Max(0.05f, frameAdjustment);
    }

    static bool IsValidQuaternion(Quaternion value)
    {
        return value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w > 0.000001f;
    }

    void ApplyMagicaTeleportMode(Segment segment, Vector3 basePosition, Quaternion baseRotation, Vector3 restTip)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaTeleportMode == 0 ||
            !segment.initialized ||
            !IsValidQuaternion(segment.previousBaseRotation))
        {
            return;
        }

        var distanceTriggered = false;
        if (segment.magicaTeleportDistanceUse && segment.magicaTeleportDistance > 0f)
        {
            var threshold = NormalizeMagicaDistance(segment.magicaTeleportDistance, 2f);
            if (threshold > 0f)
                distanceTriggered = (basePosition - segment.previousBasePosition).sqrMagnitude > threshold * threshold;
        }

        var rotationTriggered = false;
        if (segment.magicaTeleportRotationUse && segment.magicaTeleportRotation > 0f)
        {
            var deltaRotation = baseRotation * Quaternion.Inverse(segment.previousBaseRotation);
            deltaRotation.ToAngleAxis(out var angleDegrees, out var axis);
            if (axis.sqrMagnitude > 0.000001f)
            {
                if (angleDegrees > 180f)
                    angleDegrees = 360f - angleDegrees;
                var thresholdDegrees = segment.magicaTeleportRotation > Mathf.PI * 4f
                    ? segment.magicaTeleportRotation
                    : segment.magicaTeleportRotation * Mathf.Rad2Deg;
                rotationTriggered = angleDegrees > Mathf.Max(0.001f, thresholdDegrees);
            }
        }

        if (!distanceTriggered && !rotationTriggered)
            return;

        // MagicaCloth2.InertiaConstraint.TeleportMode:
        // None=0, Reset=1, Keep=2.  Reset clears the simulated state to the
        // animated pose; Keep carries the previous simulated tip through the
        // root transform delta so it does not remain behind in world space.
        if (segment.magicaTeleportMode == 2)
        {
            var deltaRotation = baseRotation * Quaternion.Inverse(segment.previousBaseRotation);
            segment.tip = basePosition + deltaRotation * (segment.tip - segment.previousBasePosition);
            segment.previousTip = basePosition + deltaRotation * (segment.previousTip - segment.previousBasePosition);
            segment.previousBasePosition = basePosition;
            segment.previousBaseRotation = baseRotation;
            return;
        }

        segment.tip = restTip;
        segment.previousTip = restTip;
        segment.previousBasePosition = basePosition;
        segment.previousBaseRotation = baseRotation;
        segment.feedback = Vector3.zero;
        segment.magicaProfileStabilizationRemaining = segment.hasMagicaProfileTuning
            ? Mathf.Min(segment.magicaProfileStabilizationTime, 1.25f)
            : 0f;
    }

    static float ApplyMagicaTetherTipMoveLimit(Segment segment, float maxTipMove, float chainRate)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaTetherDistanceCompression <= 0f ||
            maxTipMove <= 0f)
            return maxTipMove;

        // Native Magica tether is a particle compression/extension constraint.
        // Bone segments already preserve their own length, so use the authored
        // compression value only as a small per-frame movement limiter.  This
        // damps the big "spring launch" frames without shrinking the actual
        // hair/skirt rest shape.
        var compression = Mathf.Clamp01(segment.magicaTetherDistanceCompression);
        var rootWeight = 1f - Mathf.Clamp01(chainRate);
        var categoryScale = segment.accessory ? 0.035f : (segment.hair ? 0.065f : 0.11f);
        var scale = 1f - compression * Mathf.Lerp(categoryScale * 0.45f, categoryScale, rootWeight);
        return maxTipMove * Mathf.Clamp(scale, 0.82f, 1f);
    }

    static Vector3 ApplyMagicaSpringNormalLimit(Segment segment, Vector3 candidate, Vector3 restTip, float boneLength)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            !segment.magicaSpringUse ||
            segment.magicaSpringPower <= 0f ||
            segment.magicaSpringNormalLimitRatio <= 0f)
            return candidate;

        var normal = GetMagicaNormalDirection(segment);
        if (normal.sqrMagnitude <= 0.0000001f)
            return candidate;

        normal.Normalize();
        var offset = candidate - restTip;
        var signedNormal = Vector3.Dot(offset, normal);
        var tangent = offset - normal * signedNormal;
        var tangentDistance = tangent.magnitude;

        // springConstraint.normalLimitRatio is authored with tiny springPower
        // values on current samples (front hair/accessory ~0.03/0.04).  Treat
        // it as a soft cone around the local cloth normal instead of a hard
        // world-space plane; this trims the "rubber band" normal pop without
        // locking long hair and skirt roots into board-stiff motion.
        var ratio = Mathf.Clamp(segment.magicaSpringNormalLimitRatio, 0f, 2f);
        var minNormalTravel = Mathf.Max(boneLength * 0.006f, 0.0005f);
        var allowedNormal = Mathf.Max(minNormalTravel, tangentDistance * ratio);
        if (Mathf.Abs(signedNormal) <= allowedNormal)
            return candidate;

        var clampedNormal = Mathf.Sign(signedNormal) * allowedNormal;
        var constrained = restTip + tangent + normal * clampedNormal;
        var power = Mathf.Clamp01(segment.magicaSpringPower);
        var categoryBlend = segment.accessory ? 0.5f : (segment.hair ? 0.42f : 0.38f);
        var blend = Mathf.Clamp01(power * categoryBlend);
        return Vector3.Lerp(candidate, constrained, blend);
    }

    static Vector3 ApplyMagicaDistanceStiffness(Segment segment, Vector3 candidate, Vector3 restTip, float chainRate, float dt)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaDistanceStiffness <= 0f)
            return candidate;

        // Magica DistanceConstraint pulls particle edges back toward rest length.
        // For bone-chain previews, approximate with a rest-tip pull whose strength
        // is higher near the root when stiffnessRootWeight is present.
        var rootWeight = Mathf.Clamp01(segment.magicaDistanceStiffnessRootWeight);
        if (rootWeight <= 0f)
            rootWeight = 0.35f;
        var depthScale = Mathf.Lerp(1f, Mathf.Clamp01(1f - rootWeight * 0.85f), Mathf.Clamp01(chainRate));
        var dsRoot = segment.magicaDistanceStiffness;
        var dsTip = segment.magicaDistanceStiffnessTip > 0f
            ? segment.magicaDistanceStiffnessTip
            : dsRoot;
        var strength = Mathf.Clamp01(Mathf.Lerp(dsRoot, dsTip, Mathf.Clamp01(chainRate))) * depthScale;
        var categoryScale = segment.accessory ? 0.55f : (segment.hair ? 0.42f : 0.5f);
        var blend = 1f - Mathf.Exp(-strength * categoryScale * Mathf.Max(dt, 0.0001f) * 60f);
        return Vector3.Lerp(candidate, restTip, Mathf.Clamp01(blend));
    }

    static Vector3 ApplyMagicaAngleRestoration(Segment segment, Vector3 candidate, Vector3 restTip, float chainRate, float dt)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            !segment.magicaAngleRestorationUse ||
            segment.magicaAngleRestorationStiffness <= 0f)
            return candidate;

        // Magica AngleConstraint.RestorationSerializeData restores local angle toward rest.
        // Map authored 0-1 stiffness to a mild rest-direction pull; velocity attenuation
        // is applied by shrinking the residual offset (softer restore after large motion).
        var arRoot = segment.magicaAngleRestorationStiffness;
        var arTip = segment.magicaAngleRestorationStiffnessTip > 0f
            ? segment.magicaAngleRestorationStiffnessTip
            : arRoot;
        var stiffness = Mathf.Clamp01(Mathf.Lerp(arRoot, arTip, Mathf.Clamp01(chainRate)));
        var categoryScale = segment.accessory ? 0.85f : (segment.hair ? 0.72f : 0.9f);
        // Tip links restore less aggressively so long hair/skirt retain follow-through.
        var depthScale = Mathf.Lerp(1f, 0.55f, Mathf.Clamp01(chainRate));
        var restore = stiffness * categoryScale * depthScale;
        if (segment.magicaAngleRestorationGravityFalloff > 0f)
            restore *= Mathf.Lerp(1f, 0.75f, Mathf.Clamp01(segment.magicaAngleRestorationGravityFalloff));
        var blend = 1f - Mathf.Exp(-restore * Mathf.Max(dt, 0.0001f) * 48f);
        var restored = Vector3.Lerp(candidate, restTip, Mathf.Clamp01(blend));
        if (segment.magicaAngleRestorationVelocityAttenuation > 0f)
        {
            var atten = Mathf.Clamp01(segment.magicaAngleRestorationVelocityAttenuation);
            // Higher attenuation keeps more of the free motion (less snap-back).
            restored = Vector3.Lerp(restored, candidate, atten * 0.35f);
        }
        return restored;
    }

    static float GetMagicaAngleLimitLogSample(Segment segment)
    {
        if (segment == null)
            return 0f;
        var root = segment.magicaAngleLimitAngle;
        var tip = segment.magicaAngleLimitAngleTip > 0f ? segment.magicaAngleLimitAngleTip : root;
        var d = Mathf.Clamp01(segment.gameChainRate);
        if (d > 0.0001f && d < 0.9f)
            d = Mathf.Clamp01(d / 0.85f);
        return Mathf.Lerp(root, tip, d);
    }

    static float ApplyMagicaAngleLimitCap(Segment segment, float angleCap, float chainRate)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            !segment.magicaAngleLimitUse ||
            segment.magicaAngleLimitAngle <= 0f)
            return angleCap;

        // limitAngle is degrees-like CurveSerializeData in Magica.
        // Root/tip samples come from CurveSerializeData.Evaluate(0/1).
        var magicaRoot = segment.magicaAngleLimitAngle;
        var magicaTip = segment.magicaAngleLimitAngleTip > 0f
            ? segment.magicaAngleLimitAngleTip
            : magicaRoot;
        // Bone-chain previews often only expose 0..0.5 for short cloth chains.
        // Remap so the outermost recovered bone approaches the Magica tip sample.
        var depth = Mathf.Clamp01(chainRate);
        if (depth > 0.0001f && depth < 0.9f)
            depth = Mathf.Clamp01(depth / 0.85f);
        var magicaCap = Mathf.Lerp(magicaRoot, magicaTip, depth);
        // Soften slightly at tip so long chains do not lock flat.
        magicaCap *= Mathf.Lerp(1f, 1.06f, depth);
        if (segment.magicaAngleLimitStiffness > 0f)
        {
            // stiffness 0..1: higher = closer to hard cap; lower = allow a bit more.
            var stiff = Mathf.Clamp01(segment.magicaAngleLimitStiffness);
            magicaCap = Mathf.Lerp(magicaCap * 1.15f, magicaCap, stiff);
        }
        if (angleCap <= 0f)
            return magicaCap;
        // Prefer Magica authored degrees, but reject obviously broken sub-degree
        // recoveries when a larger Sway angleCap is already present.
        if (magicaCap < 1f && angleCap >= 5f)
            return angleCap;

        // Magica particle-depth limits are often very tight at the root
        // (e.g. 90deg * 0.1). Mapping that raw value onto a whole skirt bone
        // locks the chain far harder than live Magica mesh particles. Soft-blend
        // with the recovered Sway bone cap near the root, then trust Magica more
        // toward the tip.
        if (magicaCap < angleCap)
        {
            var magicaWeight = Mathf.Lerp(
                segment.hair ? 0.35f : (segment.accessory ? 0.45f : 0.22f),
                0.92f,
                depth);
            return Mathf.Lerp(angleCap, magicaCap, magicaWeight);
        }

        // For cloth/skirt, Magica authored tip limits (often 60-90deg) are freer
        // than the short Sway bone angleCap (~38deg). Live skirts follow Magica
        // mesh limits more than the coarse bone cap, so open the bone preview
        // toward Magica along the chain instead of hard-minning to Sway.
        if (!segment.hair && !segment.accessory && magicaCap > angleCap)
        {
            var openWeight = Mathf.Lerp(0.18f, 0.82f, depth);
            return Mathf.Lerp(angleCap, magicaCap, openWeight);
        }
        return Mathf.Min(angleCap, magicaCap);
    }

    static Vector3 GetMagicaProfileGravityAcceleration(Segment segment, float frameAdjustment, float chainRate)
    {
        if (segment == null || !segment.hasMagicaProfileTuning || segment.magicaProfileGravity <= 0f)
            return Vector3.zero;

        var direction = segment.magicaProfileGravityDirection.sqrMagnitude > 0.000001f
            ? segment.magicaProfileGravityDirection.normalized
            : Vector3.down;

        // Magica gravity is in a different authoring scale from PRISM
        // SwayString.baseGravity.  Use it as a small group-level bias instead
        // of replacing SwayString gravity outright.
        var scale = segment.accessory ? 0.018f : (segment.hair ? 0.026f : 0.035f);
        var force = Mathf.Clamp(segment.magicaProfileGravity * scale, 0f, segment.hair ? 0.28f : 0.45f);
        if (segment.magicaProfileGravityFalloff > 0f)
        {
            var falloff = Mathf.Clamp01(segment.magicaProfileGravityFalloff);
            var tipScale = Mathf.Lerp(1f, 0.35f, falloff);
            force *= Mathf.Lerp(1f, tipScale, Mathf.Clamp01(chainRate));
        }

        force *= Mathf.Clamp01(segment.magicaProfileBlendWeight <= 0f ? 1f : segment.magicaProfileBlendWeight);
        return direction * force * Mathf.Max(0.05f, frameAdjustment);
    }

    static float GetMagicaProfileCollisionFriction(Segment segment)
    {
        if (segment == null || !segment.hasMagicaProfileTuning)
            return 0f;
        return Mathf.Clamp01(segment.magicaProfileFriction);
    }

    Vector3 ApplyMagicaMotionConstraint(Segment segment, Vector3 candidate, Vector3 restTip, float boneLength)
    {
        if (segment == null)
            return candidate;

        if (segment.magicaMotionUseMaxDistance && segment.magicaMotionMaxDistance > 0f)
        {
            var offset = candidate - restTip;
            var distance = offset.magnitude;
            if (distance > 0.0000001f)
            {
                var cap = NormalizeMagicaDistance(
                    segment.magicaMotionMaxDistance,
                    segment.accessory ? 0.07f : (segment.hair ? 0.12f : 0.09f));
                cap = Mathf.Max(cap, boneLength * (segment.accessory ? 0.03f : (segment.hair ? 0.05f : 0.04f)));
                if (cap > 0f && distance > cap)
                {
                    var constrained = restTip + offset * (cap / distance);
                    var stiffness = Mathf.Clamp01(segment.magicaMotionStiffness > 0f ? segment.magicaMotionStiffness : 1f);
                    candidate = Vector3.Lerp(candidate, constrained, Mathf.Lerp(0.55f, 1f, stiffness));
                }
            }
        }

        return ApplyMagicaBackstopConstraint(segment, candidate, restTip, boneLength);
    }

    Vector3 ApplyMagicaBackstopConstraint(Segment segment, Vector3 candidate, Vector3 restTip, float boneLength)
    {
        if (segment == null || !segment.magicaMotionUseBackstop)
            return candidate;
        // Live profiles can enable backstop with distance=0 and radius-only data.
        // Still apply a tiny one-sided rest guard so cloth does not fold through
        // its authored normal without inventing large world radii from backstopRadius.

        var normal = GetMagicaNormalDirection(segment);
        if (normal.sqrMagnitude <= 0.0000001f)
            return candidate;

        normal.Normalize();

        // SONG for PRISM authoring stores values such as backstopRadius=5/10
        // with backstopDistance=0.02/0.05.  The radius is not a Unity-world
        // collider radius; using it directly is what makes hair spring away
        // before it visually touches the body.  The native backstop is closer
        // to a directional rest-pose guard, so we conservatively apply the
        // authored distance as a small one-sided limit behind the normal.
        var backstopDistance = segment.magicaBackstopDistance > 0f
            ? NormalizeMagicaDistance(
                segment.magicaBackstopDistance,
                segment.accessory ? 0.035f : (segment.hair ? 0.055f : 0.045f))
            : 0f;
        if (backstopDistance <= 0f)
        {
            // useBackstop with zero authored distance: fall back to a very small
            // rest-guard proportional to bone length (not backstopRadius world scale).
            backstopDistance = boneLength * (segment.accessory ? 0.008f : (segment.hair ? 0.012f : 0.015f));
        }

        var relative = candidate - restTip;
        var signed = Vector3.Dot(relative, normal);
        var minSigned = -Mathf.Max(backstopDistance, boneLength * 0.004f);
        if (signed >= minSigned)
            return candidate;

        var corrected = candidate + normal * (minSigned - signed);
        var stiffness = Mathf.Clamp01(segment.magicaMotionStiffness > 0f ? segment.magicaMotionStiffness : 0.65f);
        var blend = Mathf.Lerp(segment.accessory ? 0.35f : 0.45f, segment.hair ? 0.72f : 0.82f, stiffness);
        return Vector3.Lerp(candidate, corrected, blend);
    }

    static Vector3 GetMagicaNormalDirection(Segment segment)
    {
        var local = GetMagicaNormalAxisVector(segment != null ? segment.magicaNormalAxis : -1);
        if (segment != null && segment.bone != null)
            return segment.bone.TransformDirection(local);
        return local;
    }

    static Vector3 GetMagicaNormalAxisVector(int axis)
    {
        switch (axis)
        {
            case 0: return Vector3.up;
            case 1: return Vector3.down;
            case 2: return Vector3.right;
            case 3: return Vector3.left;
            case 4: return Vector3.forward;
            case 5: return Vector3.back;
            default: return Vector3.down;
        }
    }

    static Vector3 ApplyChestConstraint(Segment segment, Vector3 correction, string colliderKey)
    {
        var owner = segment != null ? segment.swayOwner : null;
        if (owner == null || owner.chestConstaint <= 0 || correction.sqrMagnitude <= 0.0000000001f)
            return correction;

        var key = (colliderKey ?? string.Empty).ToLowerInvariant();
        if (!key.Contains("chest") && !key.Contains("bust"))
            return correction;
        if (owner.chestMoveCollide)
            return correction;

        // Non-chestMove strings still use chestConstaint as a conservative
        // limiter for chest-driven pushes so fast upper-body motion does not
        // launch hair/accessories away from the body.
        var scale = Mathf.Clamp01(1f / (1f + owner.chestConstaint * 0.18f));
        return correction * Mathf.Lerp(0.35f, 1f, scale);
    }

    bool TryApplyNativeChestMoveConstraint(
        Segment segment,
        Vector3 origin,
        ref Vector3 candidate,
        float collisionDepth,
        string colliderKey,
        Transform reference)
    {
        var owner = segment != null ? segment.swayOwner : null;
        if (owner == null || !owner.chestMoveCollide || collisionDepth <= 0.0000001f)
            return false;

        var key = (colliderKey ?? string.Empty).ToLowerInvariant();
        if (!key.Contains("chest") && !key.Contains("bust"))
            return false;

        // Native CalcJob's chestMoveCollide branch transforms local -Z by a
        // chest matrix, clamps the hit depth by 0.05, then blends the particle
        // toward the projection of (pos - parent) onto that axis.  This is why
        // the game feels much less like a simple "big capsule push" around
        // the bust/chest area.
        var normal = reference != null
            ? reference.TransformDirection(Vector3.back)
            : (segment != null && segment.bone != null
                ? segment.bone.TransformDirection(Vector3.back)
                : Vector3.back);
        if (normal.sqrMagnitude <= 0.0000001f)
            return false;
        normal.Normalize();

        var relative = candidate - origin;
        if (relative.sqrMagnitude <= 0.0000001f)
            return false;

        var depthWindow = Mathf.Max(WorldScalar(0.05f), modelHeight * 0.015f);
        var blend = Mathf.Clamp01(collisionDepth / depthWindow);
        if (blend <= 0.0001f)
            return false;

        var projected = origin + normal * Vector3.Dot(relative, normal);
        candidate = Vector3.LerpUnclamped(candidate, projected, blend);
        return true;
    }

    bool TryResolveSwayStringCollisions(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength,
        bool supplementMode = false)
    {
        var owner = segment != null ? segment.swayOwner : null;
        var parameters = owner != null && owner.calcedParam != null && owner.calcedParam.Length > 0
            ? owner.calcedParam
            : (owner != null ? owner.colliderParam : null);
        if (parameters == null || parameters.Length == 0)
            return false;

        var anyResolved = false;
        var sampleRates = GetCollisionSampleRates(segment);
        var passes = Mathf.Clamp(collisionIterations, 1, 4);
        var firstColliderIndex = GetRestoredColliderStart(segment, owner, parameters.Length);
        for (var pass = 0; pass < passes; pass++)
        {
            for (var parameterIndex = firstColliderIndex; parameterIndex < parameters.Length; parameterIndex++)
            {
                var param = parameters[parameterIndex];
                if (param == null || !param.on)
                    continue;

                var marker = param.runtimeMarker;
                GetSwayCapsuleGeometry(param,out var point0,out var point1,out var radius0,out var radius1);
                if (radius0 <= 0f && radius1 <= 0f)
                    continue;

                if (!supplementMode &&
                    TryResolveEdgeCapsule(segment, basePosition, ref candidate, boneLength, point0, point1, radius0, radius1, param.runtimeKey))
                {
                    var fromBase = candidate - basePosition;
                    if (fromBase.sqrMagnitude > 0.00000001f)
                        candidate = basePosition + fromBase.normalized * boneLength;
                    anyResolved = true;
                }

                foreach (var rate in sampleRates)
                {
                    if (SkipPinnedClothEdgeSample(segment, basePosition, point0, point1, radius0, radius1, rate)) continue;
                    var sample = Vector3.LerpUnclamped(basePosition, candidate, rate);
                    var particleRadius = GetSegmentParticleRadius(segment, rate, segment != null && segment.hair);
                    if (ExactCapsuleCollide(sample, out var resolved, point0, point1, radius0 + particleRadius, radius1 + particleRadius) < 0f)
                        continue;

                    var rawCorrection = resolved - sample;
                    if (IsBelowRestoredCollisionMinimum(segment, rawCorrection))
                        continue;
                    var correction = ApplyCollisionAllowance(segment, rawCorrection, rate, param.runtimeKey);
                    if (correction.sqrMagnitude <= 0.0000000001f)
                        continue;
                    var endpointCorrection = BuildCollisionEndpointCorrection(segment, correction, rate, boneLength);
                    endpointCorrection = ApplyChestConstraint(segment, endpointCorrection, param.runtimeKey);
                    if (supplementMode)
                        endpointCorrection *= GetSwaySupplementCorrectionScale(segment, param, rate);
                    if (endpointCorrection.sqrMagnitude <= 0.0000000001f)
                        continue;
                    var maxCorrection = boneLength;
                    if (endpointCorrection.sqrMagnitude > maxCorrection * maxCorrection)
                        endpointCorrection = endpointCorrection.normalized * maxCorrection;
                    candidate += endpointCorrection;
                    TryApplyNativeChestMoveConstraint(segment, basePosition, ref candidate, endpointCorrection.magnitude, param.runtimeKey, marker);

                    var fromBase = candidate - basePosition;
                    if (fromBase.sqrMagnitude > 0.00000001f)
                        candidate = basePosition + fromBase.normalized * boneLength;
                    anyResolved = true;
                }
            }
        }

        return anyResolved;
    }

    static int GetRestoredColliderStart(Segment segment, PRISM.SwayString owner, int colliderCount)
    {
        if (colliderCount <= 0)
            return 0;

        var offset = 0;
        if (owner != null)
            offset = Mathf.Max(offset, owner.RestoredColliderIndex);
        if (segment != null && segment.swayPoint != null)
            offset = Mathf.Max(offset, segment.swayPoint.collideOffset);

        return offset > 0 && offset < colliderCount ? offset : 0;
    }

    float GetSwaySupplementCorrectionScale(
        Segment segment,
        global::SwayString.ColliderParam param,
        float rate)
    {
        if (segment == null || param == null)
            return Mathf.Clamp01(ownerSwayColliderSupplementBlend);

        var key = (param.runtimeKey ?? string.Empty).ToLowerInvariant();
        var baseBlend = Mathf.Clamp01(ownerSwayColliderSupplementBlend);
        var scale = baseBlend;

        // Magica colliderList is the game-authored set. Supplement should only
        // fill gaps, not reintroduce oversized head/body push from SwayString.
        var hasMagicaWhitelist =
            segment.gameAllowedColliderMarkers != null &&
            segment.gameAllowedColliderMarkers.Count > 0;
        if (segment.hair || segment.accessory)
        {
            if (hasMagicaWhitelist)
            {
                if (key.Contains("head"))
                    scale = Mathf.Max(scale, Mathf.Min(0.28f, baseBlend * 1.6f));
                else if (key.Contains("neck"))
                    scale = Mathf.Max(scale, Mathf.Min(0.22f, baseBlend * 1.4f));
                else if (key.Contains("shoulder") || key.Contains("chest"))
                    scale = Mathf.Max(scale, Mathf.Min(0.18f, baseBlend * 1.2f));
            }
            else
            {
                if (key.Contains("head"))
                    scale = Mathf.Max(scale, 0.48f);
                else if (key.Contains("neck"))
                    scale = Mathf.Max(scale, 0.38f);
                else if (key.Contains("shoulder") || key.Contains("chest"))
                    scale = Mathf.Max(scale, 0.26f);
                else if (key.Contains("spine"))
                    scale = Mathf.Max(scale, 0.18f);
                else if (key.Contains("arm") || key.Contains("hand"))
                    scale = Mathf.Max(scale, 0.16f);
            }
        }
        else
        {
            // Cloth bone-chain needs Sway hips/legs even when Magica list exists.
            // Raise body-capsule supplement so exclusive Magica soft contact does
            // not leave residual leg tunnelling under live dance motion.
            if (key.Contains("hips") || key.Contains("upleg") || key.Contains("thigh"))
                scale = Mathf.Max(scale, hasMagicaWhitelist ? 0.62f : 0.54f);
            else if (key.Contains("leg"))
                scale = Mathf.Max(scale, hasMagicaWhitelist ? 0.50f : 0.40f);
            else if (key.Contains("spine"))
                scale = Mathf.Max(scale, hasMagicaWhitelist ? 0.36f : 0.28f);
            else if (key.Contains("arm") || key.Contains("hand"))
                scale = Mathf.Max(scale, 0.22f);
        }

        // Root-side points should remain close to animation; tips need the
        // extra rescue most.  This keeps the補充 layer from pushing an entire
        // strand before the visible mesh reaches the body.
        scale *= Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(rate));
        return Mathf.Clamp01(scale);
    }

    float GetSegmentParticleRadius(Segment segment, float rate, bool hair)
    {
        var baseRadius = (hair ? hairParticleRadius : skirtParticleRadius) * modelHeight;
        var owner = segment != null ? segment.swayOwner : null;
        if (owner == null)
            return baseRadius + GetMagicaParticleRadius(segment, hair, 1f) + GetMagicaSelfCollisionSkin(segment, hair);

        var authoredRoot = Mathf.Max(0f, WorldScalar(owner.RestoredAdditionalCollisionRoot));
        var authoredEnd = Mathf.Max(0f, WorldScalar(owner.RestoredAdditionalCollisionEnd));
        return baseRadius +
               Mathf.Lerp(authoredRoot, authoredEnd, Mathf.Clamp01(rate)) +
               GetMagicaParticleRadius(segment, hair, rate) +
               GetMagicaSelfCollisionSkin(segment, hair);
    }

    float GetMagicaParticleRadius(Segment segment, bool hair, float rate = 1f)
    {
        if (segment == null || !segment.hasMagicaTuning || segment.magicaRadius <= 0f)
            return 0f;

        // Magica radius is particle skin, not body collider inflation. Cap tightly
        // so restored group radii (0.04 back hair, 0.03 skirt) do not recreate the
        // early-bounce bubble when added on top of authored body capsules.
        // Live dumps often enable radius.useCurve; approximate root->tip with a
        // mild chain-rate scale when we only recovered the curve base value.
        var rootWorld = NormalizeMagicaDistance(
            segment.magicaRadius,
            hair || segment.accessory ? 0.0085f : 0.010f);
        var tipSource = segment.magicaRadiusTip > 0f ? segment.magicaRadiusTip : segment.magicaRadius;
        var tipWorld = NormalizeMagicaDistance(
            tipSource,
            hair || segment.accessory ? 0.0085f : 0.010f);
        var chain = Mathf.Clamp01(rate);
        var world = Mathf.Lerp(rootWorld, tipWorld, chain);
        // If only a single radius value was recovered, still taper slightly
        // root->tip so soft chains do not use full tip skin at the root.
        if (Mathf.Abs(rootWorld - tipWorld) <= 0.0000001f)
        {
            var scale = hair || segment.accessory
                ? Mathf.Lerp(0.72f, 1f, chain)
                : Mathf.Lerp(0.80f, 1f, chain);
            world *= scale;
        }
        return world;
    }

    float GetMagicaSelfCollisionSkin(Segment segment, bool hair)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaSelfSurfaceThickness <= 0f)
        {
            return 0f;
        }

        var skin = NormalizeMagicaDistance(
            segment.magicaSelfSurfaceThickness,
            hair || segment.accessory ? 0.010f : 0.012f);
        if (skin <= 0f)
            return 0f;

        // If self-collision mode is not explicitly enabled, keep the recovered
        // thickness as a soft particle skin only. This uses the authored data
        // without re-inflating body colliders enough to recreate the old early
        // bounce problem.
        return skin * (segment.magicaSelfCollisionMode != 0 ? 1f : 0.35f);
    }

    float GetMagicaLimitDistance(Segment segment, float boneLength)
    {
        if (segment == null || !segment.hasMagicaTuning || segment.magicaLimitDistance <= 0f)
            return 0f;

        var cap = segment.accessory ? 0.08f : (segment.hair ? 0.14f : 0.11f);
        var world = NormalizeMagicaDistance(segment.magicaLimitDistance, cap);
        if (world <= 0f)
            return 0f;

        return Mathf.Max(boneLength * 0.035f, world);
    }

    float GetMagicaProfileLimitDistance(Segment segment, float boneLength)
    {
        if (segment == null || !segment.hasMagicaProfileTuning)
            return 0f;

        var cap = segment.accessory ? 0.075f : (segment.hair ? 0.12f : 0.10f);
        var best = 0f;
        if (segment.magicaSpringUse && segment.magicaSpringLimitDistance > 0f)
        {
            var springLimit = NormalizeMagicaDistance(segment.magicaSpringLimitDistance, cap);
            if (springLimit > 0f)
                best = best <= 0f ? springLimit : Mathf.Min(best, springLimit);
        }

        // colliderCollisionConstraint.limitDistance (~0.05 live) is contact
        // thickness, not a free-motion envelope. Only use it as a tip-motion
        // cap when spring limit is absent; otherwise prefer spring/limitDistance.
        if (best <= 0f && segment.magicaColliderLimitDistance > 0f)
        {
            var colliderLimit = NormalizeMagicaDistance(segment.magicaColliderLimitDistance, cap);
            if (colliderLimit > 0f)
                best = colliderLimit;
        }

        if (best <= 0f)
            return 0f;

        return Mathf.Max(boneLength * (segment.accessory ? 0.025f : (segment.hair ? 0.035f : 0.03f)), best);
    }

    Vector3 ApplyMagicaColliderCorrectionLimit(Segment segment, Vector3 beforeCollision, Vector3 afterCollision, float boneLength)
    {
        if (segment == null ||
            !segment.hasMagicaProfileTuning ||
            segment.magicaColliderLimitDistance <= 0f)
        {
            return afterCollision;
        }

        var correction = afterCollision - beforeCollision;
        var distance = correction.magnitude;
        if (distance <= 0.0000001f)
            return afterCollision;

        // Magica colliderCollisionConstraint.limitDistance is a particle contact
        // thickness / soft limit (~0.05 on live dumps), not a hard max push for
        // bone-chain previews. Hard-capping deep bone corrections to ~5cm left
        // skirts/hair inside body capsules (visible clipping).
        //
        // Use the authored distance as:
        // - full correction for shallow contact / jitter control window
        // - soft-attenuated residual only when correction is already large
        //   enough that remaining penetration would otherwise jitter
        var softWindow = NormalizeMagicaDistance(
            segment.magicaColliderLimitDistance,
            segment.accessory ? 0.05f : (segment.hair ? 0.08f : 0.07f));
        if (softWindow <= 0f)
            return afterCollision;

        softWindow = Mathf.Max(softWindow, boneLength * (segment.accessory ? 0.02f : 0.025f));
        if (distance <= softWindow * 1.35f)
            return afterCollision;

        // Keep most of the resolve so deep penetrations still exit the capsule,
        // but damp the excess above the soft window to reduce skirt flutter.
        var excess = distance - softWindow;
        var keepExcess = segment.hair ? 0.90f : (segment.accessory ? 0.84f : 0.96f);
        var allowed = softWindow + excess * keepExcess;
        // Never clamp below nearly-full resolution for large bone steps.
        allowed = Mathf.Max(allowed, distance * (segment.hair ? 0.92f : 0.97f));
        if (allowed >= distance)
            return afterCollision;
        return beforeCollision + correction * (allowed / distance);
    }

    float GetMagicaSpeedLimit(Segment segment, float dt, float boneLength)
    {
        if (segment == null || !segment.hasMagicaProfileTuning || dt <= 0f)
            return 0f;

        var best = 0f;
        if (segment.magicaParticleSpeedLimitUse && segment.magicaParticleSpeedLimit > 0f)
            best = Mathf.Max(best, segment.magicaParticleSpeedLimit * dt);
        if (segment.magicaMovementSpeedLimitUse && segment.magicaMovementSpeedLimit > 0f)
            best = best <= 0f
                ? segment.magicaMovementSpeedLimit * dt
                : Mathf.Min(best, segment.magicaMovementSpeedLimit * dt);
        if (segment.magicaLocalMovementSpeedLimitUse && segment.magicaLocalMovementSpeedLimit > 0f)
            best = best <= 0f
                ? segment.magicaLocalMovementSpeedLimit * dt
                : Mathf.Min(best, segment.magicaLocalMovementSpeedLimit * dt);
        var rotationSpeedLimit = GetMagicaRotationSpeedLimitTipMove(segment, dt, boneLength);
        if (rotationSpeedLimit > 0f)
            best = best <= 0f
                ? rotationSpeedLimit
                : Mathf.Min(best, rotationSpeedLimit);
        if (best <= 0f)
            return 0f;

        // Avoid freezing tiny child bones completely when the game value is a
        // character-wide speed limit.  The following lower bound still keeps
        // live values such as 4m/s around 0.067m per 60Hz frame, but prevents
        // short accessory bones from numerically sticking.
        return Mathf.Max(best, boneLength * (segment.accessory ? 0.045f : 0.035f));
    }

    static float GetMagicaRotationSpeedLimitTipMove(Segment segment, float dt, float boneLength)
    {
        if (segment == null || dt <= 0f || boneLength <= 0f)
            return 0f;

        var best = 0f;
        if (segment.magicaRotationSpeedLimitUse && segment.magicaRotationSpeedLimit > 0f)
            best = Mathf.Max(best, MagicaAngularSpeedToTipMove(segment.magicaRotationSpeedLimit, dt, boneLength));
        if (segment.magicaLocalRotationSpeedLimitUse && segment.magicaLocalRotationSpeedLimit > 0f)
        {
            var local = MagicaAngularSpeedToTipMove(segment.magicaLocalRotationSpeedLimit, dt, boneLength);
            best = best <= 0f ? local : Mathf.Min(best, local);
        }

        return best;
    }

    static float MagicaAngularSpeedToTipMove(float value, float dt, float boneLength)
    {
        if (value <= 0f || dt <= 0f || boneLength <= 0f)
            return 0f;

        // Magica-authored live values are usually degree-like (360/720).
        // Very small values are left as radians/sec for safety.
        var radiansPerSecond = value > Mathf.PI * 4f ? value * Mathf.Deg2Rad : value;
        return Mathf.Max(0f, boneLength * radiansPerSecond * dt);
    }

    float NormalizeMagicaDistance(float value, float modelHeightCapRatio)
    {
        if (value <= 0f || modelHeight <= 0f)
            return 0f;

        var world = WorldScalar(value);
        var maxWorld = modelHeight * Mathf.Max(0.0001f, modelHeightCapRatio);

        // Some Magica body-param properties are authored as normalized or
        // percentage-like values.  If they are much larger than a character
        // body radius, interpret them as a ratio and keep the result capped.
        if (world > modelHeight * 0.25f)
            world = modelHeight * Mathf.Clamp01(value > 1f ? value / 100f : value);

        return Mathf.Min(Mathf.Max(0f, world), maxWorld);
    }

    static bool ShouldProxyAffectSegment(CollisionProxy proxy, Segment segment, bool hair)
    {
        if(proxy==null||!proxy.stepCacheValid||segment?.collisionDecisions==null)
            return ShouldProxyAffectSegmentUncached(proxy,segment,hair);
        var known=hair ? 4 : 1;var yes=hair ? 8 : 2;
        segment.collisionDecisions.TryGetValue(proxy,out var bits);
        if((bits&known)!=0)return (bits&yes)!=0;
        var result=ShouldProxyAffectSegmentUncached(proxy,segment,hair);
        segment.collisionDecisions[proxy]=(byte)(bits|known|(result ? yes : 0));
        return result;
    }

    static bool ShouldProxyAffectSegmentUncached(CollisionProxy proxy, Segment segment, bool hair)
    {
        if (proxy == null)
            return false;
        if (proxy.isPlane)
        {
            var defaultAffectsPlane = (hair || (segment != null && segment.accessory)) ? proxy.affectsHair : proxy.affectsSkirt;
            var planeOwner = segment != null ? segment.swayOwner : null;
            if (planeOwner == null || !HasAnyCollisionFlag(planeOwner))
                return defaultAffectsPlane;

            return planeOwner.planeCollide ||
                   planeOwner.xzPlaneCollide ||
                   (!hair && (planeOwner.skirtCollide || defaultAffectsPlane));
        }

        if (segment != null &&
            segment.gameAllowedColliderMarkers != null &&
            segment.gameAllowedColliderMarkers.Count > 0)
        {
            // MagicaClothController.LoadedColliderControllers is the game-resolved
            // collider set for this cloth group. Prefer reference match, but also
            // accept same-named collider transforms: rebuild can rebind Magica
            // markers and SwayBoneCollider proxies as distinct Transform instances
            // even when they represent the same authored capsule.
            if (WhitelistContainsProxyMarker(segment, proxy))
                return true;

            // Hair/accessory keep Magica exclusive for non-head body, but empty
            // or shell-only lists still need Head/Neck body capsules (live front
            // hair / accessory groups often deserialize with 0 loaded colliders).
            if ((hair || segment.accessory) &&
                IsHeadAreaBodyProxy(proxy) &&
                ShouldHairTipUseHeadAreaProxy(segment, proxy))
            {
                return true;
            }

            // Cloth/skirt still merges Sway-flag body capsules: Magica particle
            // cloth can survive with a short list, but the bone-chain preview
            // needs hips/legs whenever Sway authored them.
            if (!hair &&
                !segment.accessory &&
                segment.swayOwner != null &&
                HasAnyCollisionFlag(segment.swayOwner))
            {
                var sparseKey = proxy.key ?? string.Empty;
                var sparseOwner = segment.swayOwner;
                if (sparseKey.Contains("thigh") || sparseKey.Contains("upleg") || sparseKey.Contains("leg"))
                    return sparseOwner.thighCollide || sparseOwner.skirtCollide;
                if (sparseKey.Contains("skirt") || sparseKey.Contains("hips"))
                    return sparseOwner.skirtCollide;
                if (sparseKey.Contains("spine"))
                    return sparseOwner.spineCollide || sparseOwner.skirtCollide;
                if (sparseKey.Contains("chest") || sparseKey.Contains("bust"))
                    return sparseOwner.chestCollide || sparseOwner.chestMoveCollide;
                if (sparseKey.Contains("arm") || sparseKey.Contains("hand") || sparseKey.Contains("forearm"))
                    return sparseOwner.armCollide || sparseOwner.sleeveCollide;
            }

            return false;
        }

        // Accessories mount on the head and must use hair-side body capsules.
        // Using skirt affects flags made Head_Collider invisible to acce soft path.
        var treatAsHair = hair || (segment != null && segment.accessory);
        var defaultAffects = treatAsHair ? proxy.affectsHair : proxy.affectsSkirt;
        var owner = segment != null ? segment.swayOwner : null;
        if (owner == null || !HasAnyCollisionFlag(owner))
            return defaultAffects;

        var key = proxy.key ?? string.Empty;
        if (key.Contains("head") || key.Contains("atama"))
            return owner.headCollide || owner.headXCollide || owner.headZCollide;
        if (key.Contains("neck"))
            return owner.neckCollide || owner.headCollide;
        if (key.Contains("shoulder") || key.Contains("kata"))
            return owner.shoulderCollide || owner.collideBothUpper;
        if (key.Contains("chest") || key.Contains("bust"))
            return owner.chestCollide || owner.chestMoveCollide || owner.collideBothUpper;
        if (key.Contains("spine"))
            return owner.spineCollide;
        if (key.Contains("forearm"))
            return owner.armCollide || owner.sleeveCollide || owner.collideBothUpper;
        if (key.Contains("arm") || key.Contains("hand"))
            return owner.armCollide || owner.sleeveCollide || owner.collideBothUpper;
        if (key.Contains("thigh") || key.Contains("upleg") || key.Contains("leg"))
            return owner.thighCollide || owner.skirtCollide;
        if (key.Contains("skirt") || key.Contains("hips"))
            return owner.skirtCollide;

        return defaultAffects;
    }

    static bool HasAnyCollisionFlag(PRISM.SwayString owner)
    {
        return owner != null &&
               (owner.headCollide || owner.headZCollide || owner.headXCollide ||
                owner.shoulderCollide || owner.spineCollide || owner.chestCollide ||
                owner.armCollide || owner.thighCollide || owner.skirtCollide ||
                owner.planeCollide || owner.sleeveCollide || owner.xzPlaneCollide ||
                owner.neckCollide || owner.collideBothUpper || owner.chestMoveCollide);
    }

    float WorldScalar(float localValue)
    {
        if(_collisionStepOpen&&_stepWorldScalars.TryGetValue(localValue,out var cached))return cached;
        var x = transform.TransformVector(Vector3.right * localValue).magnitude;
        var y = transform.TransformVector(Vector3.up * localValue).magnitude;
        var z = transform.TransformVector(Vector3.forward * localValue).magnitude;
        var result=Mathf.Max(x, Mathf.Max(y, z));
        if(_collisionStepOpen)_stepWorldScalars[localValue]=result;
        return result;
    }

    void ApplyRestoredSwayParameters()
    {
        var swayStrings = GetComponentsInChildren<PRISM.SwayString>(true)
            .Where(sway => sway != null && sway.rootBone != null)
            .OrderByDescending(sway => GetDepth(sway.rootBone))
            .ThenBy(sway => GetTransformPath(sway.transform), System.StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (swayStrings == null || swayStrings.Length == 0) return;

        var maxDepthByOwner = new Dictionary<PRISM.SwayString, int>();

        foreach (var segment in segments)
        {
            PRISM.SwayString owner = null;
            foreach (var sway in swayStrings)
            {
                if (segment.bone == null) continue;
                if (segment.bone == sway.rootBone || segment.bone.IsChildOf(sway.rootBone))
                {
                    owner = sway;
                    break;
                }
            }
            if (owner == null) continue;
            segment.swayOwner = owner;
            AttachRestoredPoint(segment, owner);
            segment.gameAngleCap = owner.angleCap;
            segment.gamePointIndex = GetDynamicChainDepth(owner.rootBone, segment.bone) + 1;
            if (!maxDepthByOwner.TryGetValue(owner, out var maxOwnerDepth))
            {
                maxOwnerDepth = Mathf.Max(1, GetDynamicChainMaxDepth(owner.rootBone));
                maxDepthByOwner[owner] = maxOwnerDepth;
            }
            segment.gameChainRate = Mathf.Clamp01(GetDynamicChainDepth(owner.rootBone, segment.bone) / (float)maxOwnerDepth);
            if (owner.swayType == global::SwayString.Type.AccessoryBundle ||
                owner.swayType == global::SwayString.Type.AccessoryPendulum)
            {
                segment.accessory = true;
                segment.hair = true;
            }
            else if (owner.swayType == global::SwayString.Type.ClothBundle ||
                     owner.swayType == global::SwayString.Type.ClothPointed ||
                     owner.swayType == global::SwayString.Type.ClothSmooth)
            {
                segment.accessory = false;
                segment.hair = false;
            }

            if (owner.forceParam == null || owner.forceParam.Length == 0) continue;

            var main = GetForceParam(owner.forceParam, (int)owner.swayType, 0);
            if (main == null) continue;
            var secondary = GetForceParam(owner.forceParam, (int)owner.swaySubType, 1) ?? main;
            var rate = Mathf.Clamp01(owner.subRate);
            segment.hasGameForce = true;
            segment.gameBendStrength = Mathf.Lerp(main.bendStrength, secondary.bendStrength, rate);
            segment.gameBaseGravity = Mathf.Lerp(main.baseGravity, secondary.baseGravity, rate);
            segment.gameInertiaMoment = Mathf.Lerp(main.inertiaMoment, secondary.inertiaMoment, rate);
            segment.gameAirResistance = Mathf.Lerp(main.airResistance, secondary.airResistance, rate);
            segment.gameDeformResistance = Mathf.Lerp(main.deformResistance, secondary.deformResistance, rate);
            segment.gameGravityDirection = owner.RestoredGravityDirection.sqrMagnitude > 0.000001f
                ? owner.RestoredGravityDirection
                : (owner.RestoredLocalGravityDirection.sqrMagnitude > 0.000001f ? owner.RestoredLocalGravityDirection : Vector3.down);
            segment.gameNotRotate = main.notRotate || secondary.notRotate;
        }
    }

    static void AttachRestoredPoint(Segment segment, PRISM.SwayString owner)
    {
        segment.swayPoint = null;
        segment.swayParentPoint = null;

        var points = owner != null ? owner.RestoredPoints : null;
        if (segment == null || points == null || points.Count == 0)
            return;

        var target = segment.child != null ? segment.child : segment.bone;
        var targetIndex = -1;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point == null || point.transform == null)
                continue;
            if (point.transform != target)
                continue;

            segment.swayPoint = point;
            targetIndex = i;
            break;
        }

        if (segment.swayPoint == null && segment.bone != null)
        {
            for (var i = 0; i < points.Count; i++)
            {
                var point = points[i];
                if (point == null || point.transform != segment.bone)
                    continue;

                segment.swayParentPoint = point;
                break;
            }
            return;
        }

        var parentIndex = segment.swayPoint != null ? segment.swayPoint.parentIdx : -1;
        if (parentIndex >= 0 && parentIndex < points.Count)
            segment.swayParentPoint = points[parentIndex];
        else if (targetIndex > 0 && segment.bone != null)
        {
            for (var i = targetIndex - 1; i >= 0; i--)
            {
                var point = points[i];
                if (point == null || point.transform == null)
                    continue;
                if (point.transform != segment.bone)
                    continue;

                segment.swayParentPoint = point;
                break;
            }
        }
    }

    static int GetDynamicChainDepth(Transform root, Transform bone)
    {
        if (root == null || bone == null)
            return 0;
        var depth = 0;
        for (var current = bone; current != null && current != root; current = current.parent)
            if (IsDynamicBone(current.name))
                depth++;
        return depth;
    }

    static int GetDynamicChainMaxDepth(Transform root)
    {
        if (root == null)
            return 1;
        var max = 1;
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            if (transform == null || transform == root || !IsDynamicBone(transform.name))
                continue;
            max = Mathf.Max(max, GetDynamicChainDepth(root, transform));
        }
        return max;
    }

    sealed class MagicaProfile
    {
        public string sourceName;
        public string buildId;
        public readonly List<Transform> roots = new();
        public readonly HashSet<string> rootNames = new(System.StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<Transform> allowedColliderMarkers = new();
        public float animationPoseRatio;
        public float gravity;
        public Vector3 gravityDirection;
        public float gravityFalloff;
        public float blendWeight = 1f;
        public float damping;
        public float worldInertia;
        public float localInertia;
        public float friction;
        public float depthInertia;
        public float centrifugalAcceleration;
        public float stabilizationTimeAfterReset;
        public float windInfluence = 1f;
        public bool motionUseMaxDistance;
        public float motionMaxDistance;
        public bool motionUseBackstop;
        public int normalAxis = -1;
        public float backstopRadius;
        public float backstopDistance;
        public float motionStiffness;
        public bool springUse;
        public float springLimitDistance;
        public float springNormalLimitRatio;
        public float springNoise;
        public bool angleRestorationUse;
        public float angleRestorationStiffness;
        public float angleRestorationVelocityAttenuation;
        public float angleRestorationGravityFalloff;
        public bool angleLimitUse;
        public float angleLimitAngle;
        public float angleLimitAngleTip;
        public float angleLimitStiffness;
        public float tetherDistanceCompression;
        public float distanceStiffness;
        public float distanceStiffnessTip;
        public float distanceStiffnessRootWeight;
        public float angleRestorationStiffnessTip;
        public float triangleBendingStiffness;
        public int colliderCollisionMode;
        public int colliderListCount;
        public int collisionBoneCount;
        public float colliderLimitDistance;
        public bool particleSpeedLimitUse;
        public float particleSpeedLimit;
        public bool movementSpeedLimitUse;
        public float movementSpeedLimit;
        public bool rotationSpeedLimitUse;
        public float rotationSpeedLimit;
        public bool localMovementSpeedLimitUse;
        public float localMovementSpeedLimit;
        public bool localRotationSpeedLimitUse;
        public float localRotationSpeedLimit;
        public float movementInertiaSmoothing;
        public int teleportMode;
        public bool teleportDistanceUse;
        public float teleportDistance;
        public bool teleportRotationUse;
        public float teleportRotation;
        public int selfCollisionMode;
        public float selfSurfaceThickness;
        public float selfClothMass;
        public float springPower = -1f;
        public float controllerInertia = -1f;
        public float radius = -1f;
        public float radiusTip = -1f;
        public bool radiusUseCurve;
        public float limitDistance = -1f;
    }

    int ApplyRestoredMagicaParameters()
    {
        var profiles = new List<MagicaProfile>();
        foreach (var component in GetComponentsInChildren<Component>(true))
        {
            if (component == null) continue;
            var typeName = component.GetType().FullName;
            if (typeName != "PRISM.Module.CustomMagicaCloth.MagicaClothController" &&
                typeName != "MagicaCloth2.MagicaCloth")
                continue;

            var magicaCloth = typeName == "MagicaCloth2.MagicaCloth"
                ? component
                : ReadObjectPropertyOrField(component, "MagicaCloth", "magicaCloth") as Component;
            if (magicaCloth == null) continue;

            var serializeData = ReadObjectPropertyOrField(magicaCloth, "SerializeData", "serializeData");
            if (serializeData == null) continue;

            var profile = new MagicaProfile
            {
                sourceName = magicaCloth.name,
                buildId = ReadMagicaBuildId(magicaCloth),
                animationPoseRatio = ReadFloatPropertyOrField(serializeData, "animationPoseRatio", 0.35f),
                stabilizationTimeAfterReset = ReadFloatPropertyOrField(serializeData, "stablizationTimeAfterReset", 0f),
                gravity = ReadFloatPropertyOrField(serializeData, "gravity", 0.35f),
                gravityDirection = ReadVector3PropertyOrField(serializeData, "gravityDirection", Vector3.down),
                gravityFalloff = ReadFloatPropertyOrField(serializeData, "gravityFalloff", 0f),
                blendWeight = ReadFloatPropertyOrField(
                    serializeData,
                    "blendWeight",
                    ReadFloatPropertyOrField(magicaCloth, "blendWeightProperty", 1f)),
                normalAxis = ReadEnumIntPropertyOrField(serializeData, "normalAxis", -1),
                damping = ReadCurveSerializeValue(
                    serializeData,
                    "damping",
                    ReadFloatPropertyOrField(magicaCloth, "dampingProperty", 0.12f)),
                worldInertia = ReadFloatPropertyOrField(magicaCloth, "worldInertiaProperty", 0.25f),
                localInertia = ReadFloatPropertyOrField(magicaCloth, "localInertiaProperty", 0.25f),
                radius = -1f,
            };
            ReadCurveSerializeData(serializeData, "radius", -1f, out profile.radius, out profile.radiusUseCurve, out profile.radiusTip);
            var inertiaConstraint = ReadObjectPropertyOrField(serializeData, "InertiaConstraint", "inertiaConstraint");
            if (inertiaConstraint != null)
            {
                profile.worldInertia = ReadFloatPropertyOrField(inertiaConstraint, "worldInertia", profile.worldInertia);
                profile.localInertia = ReadFloatPropertyOrField(inertiaConstraint, "localInertia", profile.localInertia);
                profile.movementInertiaSmoothing = ReadFloatPropertyOrField(inertiaConstraint, "movementInertiaSmoothing", 0f);
                profile.depthInertia = ReadFloatPropertyOrField(inertiaConstraint, "depthInertia", 0f);
                profile.centrifugalAcceleration = ReadFloatPropertyOrField(
                    inertiaConstraint,
                    "centrifugalAcceleration",
                    ReadFloatPropertyOrField(inertiaConstraint, "centrifualAcceleration", 0f));
                var particleSpeedLimit = ReadObjectPropertyOrField(inertiaConstraint, "ParticleSpeedLimit", "particleSpeedLimit");
                if (particleSpeedLimit != null)
                {
                    profile.particleSpeedLimitUse = ReadBoolPropertyOrField(particleSpeedLimit, "use", false);
                    profile.particleSpeedLimit = ReadFloatPropertyOrField(particleSpeedLimit, "value", 0f);
                }

                var movementSpeedLimit = ReadObjectPropertyOrField(inertiaConstraint, "MovementSpeedLimit", "movementSpeedLimit");
                if (movementSpeedLimit != null)
                {
                    profile.movementSpeedLimitUse = ReadBoolPropertyOrField(movementSpeedLimit, "use", false);
                    profile.movementSpeedLimit = ReadFloatPropertyOrField(movementSpeedLimit, "value", 0f);
                }

                var rotationSpeedLimit = ReadObjectPropertyOrField(inertiaConstraint, "RotationSpeedLimit", "rotationSpeedLimit");
                if (rotationSpeedLimit != null)
                {
                    profile.rotationSpeedLimitUse = ReadBoolPropertyOrField(rotationSpeedLimit, "use", false);
                    profile.rotationSpeedLimit = ReadFloatPropertyOrField(rotationSpeedLimit, "value", 0f);
                }

                var localMovementSpeedLimit = ReadObjectPropertyOrField(inertiaConstraint, "LocalMovementSpeedLimit", "localMovementSpeedLimit");
                if (localMovementSpeedLimit != null)
                {
                    profile.localMovementSpeedLimitUse = ReadBoolPropertyOrField(localMovementSpeedLimit, "use", false);
                    profile.localMovementSpeedLimit = ReadFloatPropertyOrField(localMovementSpeedLimit, "value", 0f);
                }

                var localRotationSpeedLimit = ReadObjectPropertyOrField(inertiaConstraint, "LocalRotationSpeedLimit", "localRotationSpeedLimit");
                if (localRotationSpeedLimit != null)
                {
                    profile.localRotationSpeedLimitUse = ReadBoolPropertyOrField(localRotationSpeedLimit, "use", false);
                    profile.localRotationSpeedLimit = ReadFloatPropertyOrField(localRotationSpeedLimit, "value", 0f);
                }

                profile.teleportMode = ReadEnumIntPropertyOrField(inertiaConstraint, "teleportMode", 0);

                // MagicaCloth2 stores teleportDistance/Rotation as plain floats on
                // InertiaConstraint.SerializeData (dump.cs / live dump: 0.5 / 90).
                // Older local stubs incorrectly used CheckSliderSerializeData; keep a
                // dual reader so both shapes remain recoverable.
                ReadMagicaTeleportThreshold(
                    inertiaConstraint,
                    "TeleportDistance",
                    "teleportDistance",
                    profile.teleportMode,
                    out profile.teleportDistanceUse,
                    out profile.teleportDistance);
                ReadMagicaTeleportThreshold(
                    inertiaConstraint,
                    "TeleportRotation",
                    "teleportRotation",
                    profile.teleportMode,
                    out profile.teleportRotationUse,
                    out profile.teleportRotation);
            }

            var colliderCollisionConstraint = ReadObjectPropertyOrField(serializeData, "ColliderCollisionConstraint", "colliderCollisionConstraint");
            if (colliderCollisionConstraint != null)
            {
                profile.colliderCollisionMode = ReadEnumIntPropertyOrField(colliderCollisionConstraint, "mode", 0);
                profile.friction = ReadFloatPropertyOrField(colliderCollisionConstraint, "friction", 0f);
                profile.colliderLimitDistance = ReadCurveSerializeValue(colliderCollisionConstraint, "limitDistance", 0f);
                var profileColliderMarkers = ReadComponentTransformList(colliderCollisionConstraint, "ColliderList", "colliderList")
                    .Where(marker => marker != null)
                    .Distinct()
                    .ToArray();
                profile.colliderListCount = profileColliderMarkers.Length;
                foreach (var marker in profileColliderMarkers)
                    profile.allowedColliderMarkers.Add(marker);
                profile.collisionBoneCount = ReadTransformList(colliderCollisionConstraint, "collisionBones")
                    .Count(marker => marker != null);
            }

            var selfCollisionConstraint = ReadObjectPropertyOrField(serializeData, "SelfCollisionConstraint", "selfCollisionConstraint");
            if (selfCollisionConstraint != null)
            {
                profile.selfCollisionMode = ReadEnumIntPropertyOrField(selfCollisionConstraint, "selfMode", 0);
                profile.selfSurfaceThickness = ReadCurveSerializeValue(selfCollisionConstraint, "surfaceThickness", 0f);
                profile.selfClothMass = ReadFloatPropertyOrField(selfCollisionConstraint, "clothMass", 0f);
            }

            var windSettings = ReadObjectPropertyOrField(serializeData, "Wind", "wind");
            if (windSettings != null)
                profile.windInfluence = Mathf.Max(0f, ReadFloatPropertyOrField(windSettings, "influence", 1f));

            var motionConstraint = ReadObjectPropertyOrField(serializeData, "MotionConstraint", "motionConstraint");
            if (motionConstraint != null)
            {
                profile.motionUseMaxDistance = ReadBoolPropertyOrField(motionConstraint, "useMaxDistance", false);
                profile.motionMaxDistance = ReadCurveSerializeValue(motionConstraint, "maxDistance", 0f);
                profile.motionUseBackstop = ReadBoolPropertyOrField(motionConstraint, "useBackstop", false);
                profile.backstopRadius = ReadFloatPropertyOrField(motionConstraint, "backstopRadius", 0f);
                profile.backstopDistance = ReadCurveSerializeValue(motionConstraint, "backstopDistance", 0f);
                profile.motionStiffness = ReadFloatPropertyOrField(motionConstraint, "stiffness", 0f);
            }

            var springConstraint = ReadObjectPropertyOrField(serializeData, "SpringConstraint", "springConstraint");
            if (springConstraint != null)
            {
                profile.springUse = ReadBoolPropertyOrField(springConstraint, "useSpring", false);
                profile.springPower = Mathf.Max(
                    profile.springPower,
                    ReadFloatPropertyOrField(springConstraint, "springPower", -1f));
                profile.springLimitDistance = ReadFloatPropertyOrField(springConstraint, "limitDistance", 0f);
                profile.springNormalLimitRatio = ReadFloatPropertyOrField(springConstraint, "normalLimitRatio", 0f);
                profile.springNoise = ReadFloatPropertyOrField(springConstraint, "springNoise", 0f);
            }

            var angleRestorationConstraint = ReadObjectPropertyOrField(serializeData, "AngleRestorationConstraint", "angleRestorationConstraint");
            if (angleRestorationConstraint != null)
            {
                profile.angleRestorationUse = ReadBoolPropertyOrField(angleRestorationConstraint, "useAngleRestoration", false);
                // MagicaCloth2 stores angle restoration stiffness as CurveSerializeData.
                ReadCurveSerializeData(
                    angleRestorationConstraint,
                    "stiffness",
                    0f,
                    out profile.angleRestorationStiffness,
                    out _,
                    out profile.angleRestorationStiffnessTip);
                profile.angleRestorationVelocityAttenuation = ReadFloatPropertyOrField(angleRestorationConstraint, "velocityAttenuation", 0f);
                profile.angleRestorationGravityFalloff = ReadFloatPropertyOrField(angleRestorationConstraint, "gravityFalloff", 0f);
            }

            var angleLimitConstraint = ReadObjectPropertyOrField(serializeData, "AngleLimitConstraint", "angleLimitConstraint");
            if (angleLimitConstraint != null)
            {
                profile.angleLimitUse = ReadBoolPropertyOrField(angleLimitConstraint, "useAngleLimit", false);
                // limitAngle is CurveSerializeData in MagicaCloth2 (degrees-like).
                // Evaluate root and tip so long hair/skirt chains do not inherit
                // only the root multiplier (e.g. 90 * 0.1 => 9 deg locking the whole skirt).
                ReadCurveSerializeData(
                    angleLimitConstraint,
                    "limitAngle",
                    0f,
                    out profile.angleLimitAngle,
                    out _,
                    out profile.angleLimitAngleTip);
                profile.angleLimitStiffness = ReadFloatPropertyOrField(angleLimitConstraint, "stiffness", 0f);
            }

            var tetherConstraint = ReadObjectPropertyOrField(serializeData, "TetherConstraint", "tetherConstraint");
            if (tetherConstraint != null)
                profile.tetherDistanceCompression = ReadFloatPropertyOrField(tetherConstraint, "distanceCompression", 0f);

            var distanceConstraint = ReadObjectPropertyOrField(serializeData, "DistanceConstraint", "distanceConstraint");
            if (distanceConstraint != null)
            {
                // distance stiffness is CurveSerializeData; root weight may be float or curve.
                ReadCurveSerializeData(
                    distanceConstraint,
                    "stiffness",
                    0f,
                    out profile.distanceStiffness,
                    out _,
                    out profile.distanceStiffnessTip);
                profile.distanceStiffnessRootWeight = ReadFloatOrCurveSerializeValue(distanceConstraint, "stiffnessRootWeight", 0f);
            }

            var triangleBendingConstraint = ReadObjectPropertyOrField(serializeData, "TriangleBendingConstraint", "triangleBendingConstraint");
            if (triangleBendingConstraint != null)
                profile.triangleBendingStiffness = ReadFloatPropertyOrField(triangleBendingConstraint, "stiffness", 0f);

            foreach (var root in ReadTransformList(serializeData, "rootBones"))
            {
                if (root != null && !profile.roots.Contains(root))
                    profile.roots.Add(root);
                AddBoneNameAliases(profile.rootNames, root != null ? root.name : null);
            }

            if (typeName == "PRISM.Module.CustomMagicaCloth.MagicaClothController")
            {
                var controllerSpringPower = ReadBodyParamFloat(component, "SpringPower", "springPower", -1f);
                if (controllerSpringPower >= 0f)
                    profile.springPower = controllerSpringPower;
                profile.controllerInertia = ReadBodyParamFloat(component, "Inertia", "inertia", -1f);
                // MagicaClothController.Radius/LimitDistance are BodyParam properties.
                // Live MagicaCloth.serializeData.radius is the real particle radius.
                // Do not let a disabled/zero controller body-param wipe authored curve
                // values (that previously left hair magicaTune=0 and empty teleport).
                var controllerRadius = ReadBodyParamFloat(component, "Radius", "radius", -1f);
                if (controllerRadius > 0f && profile.radius <= 0f)
                    profile.radius = controllerRadius;
                var controllerLimitDistance = ReadBodyParamFloat(component, "LimitDistance", "limitDistance", -1f);
                if (controllerLimitDistance > 0f && profile.limitDistance <= 0f)
                    profile.limitDistance = controllerLimitDistance;
                foreach (var marker in ReadMagicaLoadedColliderMarkers(component))
                    profile.allowedColliderMarkers.Add(marker);
                if (profile.allowedColliderMarkers.Count == 0)
                    foreach (var marker in ReadMagicaCategoryColliderMarkers(component))
                        profile.allowedColliderMarkers.Add(marker);
                // Some recovered controllers deserialize with empty collideCategories
                // even though live dumps show Head (front hair/accessory) or other
                // body parts. Fill known live category sets, then resolve markers.
                // Cloth/skirt prefabs often recover only a 1-2 entry Magica
                // colliderList while SwayString still authors hips/legs/spine.
                // Treat very sparse cloth whitelists as incomplete and merge
                // live category fallbacks so exclusive Magica filtering does
                // not drop the body capsules that prevent skirt tunnelling.
                var sparseClothWhitelist =
                    LooksLikeClothOrSkirtProfile(profile) &&
                    profile.allowedColliderMarkers.Count > 0 &&
                    profile.allowedColliderMarkers.Count < 6;
                if (profile.allowedColliderMarkers.Count == 0 || sparseClothWhitelist)
                {
                    foreach (var marker in ReadMagicaFallbackCategoryColliderMarkers(component, profile))
                        profile.allowedColliderMarkers.Add(marker);
                }

                // Live back/side hair profiles still need head-area Magica shells
                // (Head/HairBack/HairFront) even when collideCategories omit them.
                foreach (var marker in ReadMagicaHeadAreaColliderMarkers(component, profile))
                    profile.allowedColliderMarkers.Add(marker);
            }

            // Apply live-observed defaults after roots/controller so fallback can
            // key off root bone names (HAIR_Back_*, Skirt_*) as well as buildId.
            ApplyKnownRuntimeMagicaFallback(profile);

            if (profile.roots.Count > 0 || !string.IsNullOrWhiteSpace(profile.buildId))
                profiles.Add(profile);
        }

        if (profiles.Count == 0)
            return 0;

        var applied = 0;
        var preservedSwayForces = 0;
        var matchedSegments = 0;
        var markerFilteredSegments = 0;
        var tunedSegments = 0;
        foreach (var segment in segments)
        {
            if (segment == null || segment.bone == null)
                continue;

            var profile = profiles
                .Where(value => OwnsBone(value, segment.bone) || OwnsBoneByName(value, segment.bone) || OwnsBoneByBuildId(value, segment.bone))
                .OrderByDescending(value => value.allowedColliderMarkers.Count)
                .ThenByDescending(value => value.roots.Count)
                .ThenByDescending(value => BuildIdMatchSpecificity(value.buildId, segment.bone))
                .FirstOrDefault();
            if (profile == null)
                continue;

            matchedSegments++;
            if (profile.allowedColliderMarkers.Count > 0)
            {
                segment.gameAllowedColliderMarkers = new HashSet<Transform>(profile.allowedColliderMarkers);
                markerFilteredSegments++;
            }

            var tunedThisSegment = false;
            if (profile.radius > 0f || profile.limitDistance > 0f)
            {
                segment.hasMagicaTuning = true;
                segment.magicaRadius = Mathf.Max(0f, profile.radius);
                segment.magicaRadiusTip = Mathf.Max(0f, profile.radiusTip > 0f ? profile.radiusTip : profile.radius);
                segment.magicaLimitDistance = Mathf.Max(0f, profile.limitDistance);
                tunedThisSegment = true;
            }

            if (profile.damping > 0f ||
                profile.gravity > 0f ||
                profile.gravityFalloff > 0f ||
                !Mathf.Approximately(profile.blendWeight, 1f) ||
                profile.animationPoseRatio > 0f ||
                profile.worldInertia > 0f ||
                profile.localInertia > 0f ||
                profile.friction > 0f ||
                profile.depthInertia > 0f ||
                profile.centrifugalAcceleration > 0f ||
                profile.movementInertiaSmoothing > 0f ||
                profile.stabilizationTimeAfterReset > 0f ||
                (profile.motionUseMaxDistance && profile.motionMaxDistance > 0f) ||
                profile.motionUseBackstop ||
                (profile.springUse && profile.springLimitDistance > 0f) ||
                (profile.angleRestorationUse && profile.angleRestorationStiffness > 0f) ||
                (profile.angleLimitUse && profile.angleLimitAngle > 0f) ||
                profile.tetherDistanceCompression > 0f ||
                profile.distanceStiffness > 0f ||
                profile.triangleBendingStiffness > 0f ||
                profile.colliderCollisionMode != 0 ||
                profile.colliderLimitDistance > 0f ||
                (profile.particleSpeedLimitUse && profile.particleSpeedLimit > 0f) ||
                (profile.movementSpeedLimitUse && profile.movementSpeedLimit > 0f) ||
                (profile.rotationSpeedLimitUse && profile.rotationSpeedLimit > 0f) ||
                (profile.localMovementSpeedLimitUse && profile.localMovementSpeedLimit > 0f) ||
                (profile.localRotationSpeedLimitUse && profile.localRotationSpeedLimit > 0f) ||
                profile.teleportMode != 0 ||
                (profile.teleportDistanceUse && profile.teleportDistance > 0f) ||
                (profile.teleportRotationUse && profile.teleportRotation > 0f) ||
                profile.selfCollisionMode != 0 ||
                profile.selfSurfaceThickness > 0f ||
                profile.selfClothMass > 0f)
            {
                segment.hasMagicaProfileTuning = true;
                segment.magicaProfileAnimationPoseRatio = Normalize01(profile.animationPoseRatio, 0f);
                segment.magicaProfileGravity = Mathf.Max(0f, profile.gravity);
                segment.magicaProfileGravityDirection = profile.gravityDirection.sqrMagnitude > 0.000001f
                    ? profile.gravityDirection.normalized
                    : Vector3.down;
                segment.magicaProfileGravityFalloff = Mathf.Max(0f, profile.gravityFalloff);
                segment.magicaProfileBlendWeight = Mathf.Clamp01(profile.blendWeight <= 0f ? 1f : profile.blendWeight);
                segment.magicaProfileDamping = Normalize01(profile.damping, 0f);
                segment.magicaProfileWorldInertia = Normalize01(profile.worldInertia, 0f);
                segment.magicaProfileLocalInertia = Normalize01(profile.localInertia, 0f);
                segment.magicaProfileFriction = Normalize01(profile.friction, 0f);
                segment.magicaProfileDepthInertia = Normalize01(profile.depthInertia, 0f);
                segment.magicaProfileCentrifugalAcceleration = Normalize01(profile.centrifugalAcceleration, 0f);
                segment.magicaProfileStabilizationTime = Mathf.Max(0f, profile.stabilizationTimeAfterReset);
                segment.magicaProfileWindInfluence = Mathf.Max(0f, profile.windInfluence);
                segment.magicaMotionUseMaxDistance = profile.motionUseMaxDistance && profile.motionMaxDistance > 0f;
                segment.magicaMotionMaxDistance = Mathf.Max(0f, profile.motionMaxDistance);
                segment.magicaMotionUseBackstop = profile.motionUseBackstop;
                segment.magicaNormalAxis = profile.normalAxis;
                segment.magicaBackstopRadius = Mathf.Max(0f, profile.backstopRadius);
                segment.magicaBackstopDistance = Mathf.Max(0f, profile.backstopDistance);
                segment.magicaMotionStiffness = Normalize01(profile.motionStiffness, 0f);
                segment.magicaSpringUse = profile.springUse;
                segment.magicaSpringPower = Mathf.Max(0f, profile.springPower);
                segment.magicaSpringLimitDistance = Mathf.Max(0f, profile.springLimitDistance);
                segment.magicaSpringNormalLimitRatio = Mathf.Max(0f, profile.springNormalLimitRatio);
                segment.magicaSpringNoise = Mathf.Max(0f, profile.springNoise);
                segment.magicaAngleRestorationUse = profile.angleRestorationUse;
                {
                    var arRoot = Mathf.Max(0f, profile.angleRestorationStiffness);
                    var arTip = profile.angleRestorationStiffnessTip > 0f
                        ? Mathf.Max(0f, profile.angleRestorationStiffnessTip)
                        : arRoot;
                    // Store root sample; solvers re-lerp with live chainRate.
                    segment.magicaAngleRestorationStiffness = arRoot;
                    segment.magicaAngleRestorationStiffnessTip = arTip;
                }
                segment.magicaAngleRestorationVelocityAttenuation = Mathf.Max(0f, profile.angleRestorationVelocityAttenuation);
                segment.magicaAngleRestorationGravityFalloff = Mathf.Max(0f, profile.angleRestorationGravityFalloff);
                segment.magicaAngleLimitUse = profile.angleLimitUse;
                {
                    var alRoot = Mathf.Max(0f, profile.angleLimitAngle);
                    var alTip = profile.angleLimitAngleTip > 0f
                        ? Mathf.Max(0f, profile.angleLimitAngleTip)
                        : alRoot;
                    // Keep root/tip authored samples; ApplyMagicaAngleLimitCap
                    // interpolates by chain depth so skirts are not hard-locked
                    // by the root multiplier alone.
                    segment.magicaAngleLimitAngle = alRoot;
                    segment.magicaAngleLimitAngleTip = alTip;
                }
                segment.magicaAngleLimitStiffness = Mathf.Max(0f, profile.angleLimitStiffness);
                segment.magicaTetherDistanceCompression = Mathf.Max(0f, profile.tetherDistanceCompression);
                {
                    var dsRoot = Mathf.Max(0f, profile.distanceStiffness);
                    var dsTip = profile.distanceStiffnessTip > 0f
                        ? Mathf.Max(0f, profile.distanceStiffnessTip)
                        : dsRoot;
                    segment.magicaDistanceStiffness = dsRoot;
                    segment.magicaDistanceStiffnessTip = dsTip;
                }
                segment.magicaDistanceStiffnessRootWeight = Mathf.Max(0f, profile.distanceStiffnessRootWeight);
                segment.magicaTriangleBendingStiffness = Mathf.Max(0f, profile.triangleBendingStiffness);
                segment.magicaColliderCollisionMode = profile.colliderCollisionMode;
                segment.magicaColliderListCount = profile.colliderListCount;
                segment.magicaCollisionBoneCount = profile.collisionBoneCount;
                segment.magicaColliderLimitDistance = Mathf.Max(0f, profile.colliderLimitDistance);
                segment.magicaParticleSpeedLimitUse = profile.particleSpeedLimitUse && profile.particleSpeedLimit > 0f;
                segment.magicaParticleSpeedLimit = Mathf.Max(0f, profile.particleSpeedLimit);
                segment.magicaMovementSpeedLimitUse = profile.movementSpeedLimitUse && profile.movementSpeedLimit > 0f;
                segment.magicaMovementSpeedLimit = Mathf.Max(0f, profile.movementSpeedLimit);
                segment.magicaRotationSpeedLimitUse = profile.rotationSpeedLimitUse && profile.rotationSpeedLimit > 0f;
                segment.magicaRotationSpeedLimit = Mathf.Max(0f, profile.rotationSpeedLimit);
                segment.magicaLocalMovementSpeedLimitUse = profile.localMovementSpeedLimitUse && profile.localMovementSpeedLimit > 0f;
                segment.magicaLocalMovementSpeedLimit = Mathf.Max(0f, profile.localMovementSpeedLimit);
                segment.magicaLocalRotationSpeedLimitUse = profile.localRotationSpeedLimitUse && profile.localRotationSpeedLimit > 0f;
                segment.magicaLocalRotationSpeedLimit = Mathf.Max(0f, profile.localRotationSpeedLimit);
                segment.magicaMovementInertiaSmoothing = Mathf.Max(0f, profile.movementInertiaSmoothing);
                segment.magicaTeleportMode = Mathf.Max(0, profile.teleportMode);
                segment.magicaTeleportDistanceUse = profile.teleportDistanceUse && profile.teleportDistance > 0f;
                segment.magicaTeleportDistance = Mathf.Max(0f, profile.teleportDistance);
                segment.magicaTeleportRotationUse = profile.teleportRotationUse && profile.teleportRotation > 0f;
                segment.magicaTeleportRotation = Mathf.Max(0f, profile.teleportRotation);
                segment.magicaSelfCollisionMode = profile.selfCollisionMode;
                segment.magicaSelfSurfaceThickness = Mathf.Max(0f, profile.selfSurfaceThickness);
                segment.magicaSelfClothMass = Mathf.Max(0f, profile.selfClothMass);
                tunedThisSegment = true;
            }
            if (tunedThisSegment)
                tunedSegments++;

            // Prefabs that still contain PRISM.SwayString have the game's
            // authored forceParam values (bend/gravity/inertia/air/deform).
            // Keep those authored values, but still preserve Magica group
            // damping/gravity as a secondary modifier above.  The game's
            // runtime uses both systems; treating them as mutually exclusive
            // made all matched segments report tunedSegments=0 even when live
            // Magica profiles carried distinct damping/gravity values.
            if (HasAuthoredSwayForce(segment))
            {
                preservedSwayForces++;
                continue;
            }

            var poseRatio = Normalize01(profile.animationPoseRatio, 0.35f);
            var springPower = profile.springPower >= 0f ? Normalize01(profile.springPower, poseRatio) : poseRatio;
            var inertia = Mathf.Max(
                Normalize01(profile.worldInertia, 0.25f),
                Normalize01(profile.localInertia, 0.25f));
            if (profile.controllerInertia >= 0f)
                inertia = Mathf.Max(inertia, Normalize01(profile.controllerInertia, inertia));

            var damping = Normalize01(profile.damping, segment.hair ? 0.18f : 0.24f);
            var retainedVelocity = Mathf.Clamp(
                1f - damping,
                0.25f,
                segment.hair ? hairGameAirResistanceMax : skirtGameAirResistanceMax);

            segment.hasGameForce = true;
            segment.gameBendStrength = Mathf.Lerp(segment.hair ? 8f : 12f, segment.hair ? 22f : 30f, Mathf.Max(poseRatio, springPower));
            segment.gameDeformResistance = Mathf.Lerp(segment.hair ? 2f : 4f, segment.hair ? 7f : 9f, springPower);
            segment.gameBaseGravity = Mathf.Clamp(profile.gravity, segment.hair ? 0f : 0.35f, segment.hair ? 1.5f : 2.5f);
            segment.gameInertiaMoment = inertia;
            segment.gameAirResistance = retainedVelocity;
            var gdir = profile.gravityDirection.sqrMagnitude > 0.000001f
                ? profile.gravityDirection.normalized
                : Vector3.down;
            // Never allow cloth gravity to point upward in preview.
            if (!segment.hair && gdir.y > -0.2f)
                gdir = Vector3.down;
            segment.gameGravityDirection = gdir;
            segment.gameNotRotate = false;
            applied++;
        }

        if (Application.isBatchMode || logRebuildSummary)
        {
            var profilesWithMarkers = profiles.Count(profile => profile.allowedColliderMarkers.Count > 0);
            Debug.Log(
                $"[SpringPhysics][MagicaProfiles] profiles={profiles.Count}, profilesWithMarkers={profilesWithMarkers}, " +
                $"matchedSegments={matchedSegments}/{segments.Count}, markerFilteredSegments={markerFilteredSegments}, " +
                $"tunedSegments={tunedSegments}, forceApplied={applied}, preservedSwayForces={preservedSwayForces}");
        }

        return applied;
    }

    static bool HasAuthoredSwayForce(Segment segment)
    {
        var owner = segment != null ? segment.swayOwner : null;
        return segment != null &&
               segment.hasGameForce &&
               owner != null &&
               owner.forceParam != null &&
               owner.forceParam.Length > 0;
    }

    void EnsureMagicaColliderControllersLoaded()
    {
        foreach (var component in GetComponentsInChildren<Component>(true))
        {
            if (component == null)
                continue;

            var typeName = component.GetType().FullName;
            if (typeName == "PRISM.Module.CustomMagicaCloth.MagicaClothGroup")
            {
                var initialize = component.GetType().GetMethod(
                    "Initialize",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic,
                    null,
                    System.Type.EmptyTypes,
                    null);
                if (initialize != null)
                {
                    initialize.Invoke(component, null);
                    continue;
                }
            }

            if (typeName == "PRISM.Module.CustomMagicaCloth.MagicaClothController")
            {
                var load = component.GetType().GetMethod(
                    "LoadColliders",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic,
                    null,
                    System.Type.EmptyTypes,
                    null);
                load?.Invoke(component, null);
            }
        }
    }

    int ApplyRestoredMagicaBodyParams()
    {
        if (!applyNeutralMagicaBodyParams)
            return 0;

        var applied = 0;
        foreach (var component in GetComponentsInChildren<Component>(true))
        {
            if (component == null ||
                component.GetType().FullName != "PRISM.Module.CustomMagicaCloth.MagicaClothGroup")
                continue;

            var method = component.GetType().GetMethod(
                "ApplyBodyParam",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic,
                null,
                new[] { typeof(float), typeof(float), typeof(float) },
                null);
            if (method == null)
                continue;

            // Per-id body params from MstCharacterInfo (HeightScale/Shape/HeadShape).
            var body = PrismCharacterBodyParams.Get(MagicaClothRuntimeActivator.CurrentCharacterId);
            method.Invoke(component, new object[] { body.Height, body.Bust, body.Head });
            applied++;
        }

        return applied;
    }

    static bool OwnsBone(MagicaProfile profile, Transform bone)
    {
        if (profile == null || bone == null || profile.roots == null) return false;
        foreach (var root in profile.roots)
            if (root != null && (bone == root || bone.IsChildOf(root)))
                return true;
        return false;
    }

    static bool OwnsBoneByName(MagicaProfile profile, Transform bone)
    {
        if (profile == null || bone == null || profile.rootNames == null || profile.rootNames.Count == 0)
            return false;

        var depth = 0;
        for (var current = bone; current != null && depth < 32; current = current.parent, depth++)
        {
            if (!IsDynamicBone(current.name))
                continue;

            if (profile.rootNames.Contains(current.name))
                return true;

            var canonical = CanonicalDynamicBoneName(current.name);
            if (!string.IsNullOrEmpty(canonical) && profile.rootNames.Contains(canonical))
                return true;
        }

        return false;
    }

    static bool OwnsBoneByBuildId(MagicaProfile profile, Transform bone)
    {
        return BuildIdMatchSpecificity(profile != null ? profile.buildId : null, bone) > 0;
    }

    static int BuildIdMatchSpecificity(string buildId, Transform bone)
    {
        if (string.IsNullOrWhiteSpace(buildId) || bone == null)
            return 0;

        var id = buildId.Trim().ToLowerInvariant();
        var best = 0;
        for (var current = bone; current != null; current = current.parent)
        {
            if (!IsDynamicBone(current.name))
                continue;

            var name = CanonicalDynamicBoneName(current.name).ToLowerInvariant();
            var normalized = name.Replace("__", "_");
            if (normalized == id)
                best = Mathf.Max(best, 100);

            if (id.StartsWith("hair_", System.StringComparison.Ordinal))
            {
                if (!normalized.StartsWith("hair_", System.StringComparison.Ordinal))
                    continue;

                if (id.Contains("inback") && normalized.Contains("inback"))
                    best = Mathf.Max(best, 92);
                else if (id.Contains("pony") && normalized.Contains("pony"))
                    best = Mathf.Max(best, 90);
                else if (id.Contains("front") && normalized.Contains("front"))
                    best = Mathf.Max(best, id.Contains("_r_") || id.Contains("_l_") ? 88 : 82);
                else if (id.Contains("side") && normalized.Contains("side"))
                    best = Mathf.Max(best, 84);
                else if (id.Contains("back") && normalized.Contains("back"))
                    best = Mathf.Max(best, id.Contains("side") ? 86 : 80);
            }
            else if (id.StartsWith("skirt", System.StringComparison.Ordinal) && normalized.StartsWith("skirt", System.StringComparison.Ordinal))
            {
                best = Mathf.Max(best, 90);
            }
            else if (id.StartsWith("opai", System.StringComparison.Ordinal) &&
                     (normalized.Contains("opai") || normalized.Contains("breast") || normalized.Contains("bust")))
            {
                best = Mathf.Max(best, 90);
            }
        }

        return best;
    }

    static string ReadMagicaBuildId(object magicaCloth)
    {
        var serializeData2 = ReadObjectPropertyOrField(magicaCloth, "SerializeData2", "serializeData2");
        var preBuildData = ReadObjectPropertyOrField(serializeData2, "PreBuildData", "preBuildData");
        return ReadStringPropertyOrField(preBuildData, "BuildId", "buildId", null);
    }

    static void ApplyKnownRuntimeMagicaFallback(MagicaProfile profile)
    {
        if (profile == null)
            return;

        var keyBuilder = new System.Text.StringBuilder();
        keyBuilder.Append(profile.buildId ?? string.Empty);
        keyBuilder.Append(' ');
        keyBuilder.Append(profile.sourceName ?? string.Empty);
        if (profile.rootNames != null)
        {
            foreach (var rootName in profile.rootNames)
            {
                if (string.IsNullOrWhiteSpace(rootName))
                    continue;
                keyBuilder.Append(' ');
                keyBuilder.Append(rootName);
            }
        }
        if (profile.roots != null)
        {
            foreach (var root in profile.roots)
            {
                if (root == null || string.IsNullOrWhiteSpace(root.name))
                    continue;
                keyBuilder.Append(' ');
                keyBuilder.Append(root.name);
            }
        }
        var key = keyBuilder.ToString().Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(key))
            return;

        // SONG for PRISM writes these MagicaCloth property values at runtime.
        // In the recovered viewer prefabs they often remain zero even though
        // live dumps show stable group defaults.  Use the live-observed values
        // only when the prefab did not provide a positive value.
        if (profile.damping <= 0f)
        {
            if (key.Contains("front_side"))
                profile.damping = 0.5f;
            else if (key.Contains("hair_back") || key.Contains("hair back") || key.Contains("hair_back"))
                profile.damping = 0.4f;
            else if (key.Contains("hair_side") || key.Contains("hair side"))
                profile.damping = 0.2f;
            else if (key.Contains("hair_front") || key.Contains("hair front"))
                profile.damping = 0.1f;
            else if (key.Contains("hair_pony") || key.Contains("hair pony") || key.Contains("pony"))
                profile.damping = 0.005f;
            else if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.damping = 0.3f;
            else if (key.Contains("skirt") || key.Contains("cloth"))
                profile.damping = 0.1f;
        }

        if (profile.localInertia <= 0f)
        {
            if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.localInertia = 0.6f;
            else if (key.Contains("hair") || key.Contains("skirt") || key.Contains("cloth"))
                profile.localInertia = 1f;
        }

        if (profile.friction <= 0f)
        {
            if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.friction = 0.2f;
            else if (key.Contains("hair_pony") || key.Contains("front_side") || key.Contains("hair_front") ||
                     key.Contains("skirt") || key.Contains("cloth"))
                profile.friction = 0.05f;
        }

        if (profile.radius <= 0f)
        {
            if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.radius = 0.002f;
            else if (key.Contains("hair_back") || key.Contains("hair back"))
                profile.radius = 0.04f;
            else if (key.Contains("hair_side") || key.Contains("hair side"))
                profile.radius = 0.02f;
            else if (key.Contains("hair_pony") || key.Contains("hair pony") || key.Contains("pony"))
                profile.radius = 0.015f;
            else if (key.Contains("hair_front") || key.Contains("hair front") || key.Contains("front_side"))
                profile.radius = 0.005f;
            else if (key.Contains("skirt") || key.Contains("cloth"))
                profile.radius = 0.03f;
        }

        if (profile.colliderLimitDistance <= 0f &&
            (key.Contains("hair") || key.Contains("skirt") || key.Contains("cloth") ||
             key.Contains("opai") || key.Contains("breast") || key.Contains("bust")))
        {
            profile.colliderLimitDistance = 0.05f;
        }

        if (!profile.springUse &&
            (key.Contains("hair") || key.Contains("skirt") || key.Contains("cloth") ||
             key.Contains("opai") || key.Contains("breast") || key.Contains("bust")))
        {
            profile.springUse = true;
        }

        // Live MagicaCloth dumps enable angle restoration on hair/skirt groups.
        // Prefab CurveSerializeData stiffness can deserialize empty; fill mild
        // live-observed baselines so the constraint is not silently zero.
        if (profile.angleRestorationUse && profile.angleRestorationStiffness <= 0f)
        {
            if (key.Contains("hair_front") || key.Contains("front_side"))
                profile.angleRestorationStiffness = 0.35f;
            else if (key.Contains("hair_side"))
                profile.angleRestorationStiffness = 0.30f;
            else if (key.Contains("hair_pony") || key.Contains("pony"))
                profile.angleRestorationStiffness = 0.25f;
            else if (key.Contains("hair"))
                profile.angleRestorationStiffness = 0.28f;
            else if (key.Contains("skirt") || key.Contains("cloth"))
                profile.angleRestorationStiffness = 0.40f;
            else if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.angleRestorationStiffness = 0.45f;
            else
                profile.angleRestorationStiffness = 0.22f;
        }
        if (profile.angleRestorationUse && profile.angleRestorationVelocityAttenuation <= 0f)
        {
            if (key.Contains("hair_front") && !key.Contains("front_side"))
                profile.angleRestorationVelocityAttenuation = 0.10f;
            else if (key.Contains("front_side"))
                profile.angleRestorationVelocityAttenuation = 0.80f;
            else if (key.Contains("hair_side"))
                profile.angleRestorationVelocityAttenuation = 0.60f;
            else if (key.Contains("hair_pony") || key.Contains("pony"))
                profile.angleRestorationVelocityAttenuation = 0.40f;
            else if (key.Contains("hair_back") || key.Contains("hair back"))
                profile.angleRestorationVelocityAttenuation = 0.50f;
            else if (key.Contains("skirt") || key.Contains("cloth"))
                profile.angleRestorationVelocityAttenuation = 0.70f;
            else if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.angleRestorationVelocityAttenuation = 0.80f;
        }
        if (profile.angleLimitUse && profile.angleLimitAngle <= 0f)
        {
            if (key.Contains("hair_front") || key.Contains("front_side"))
                profile.angleLimitAngle = 35f;
            else if (key.Contains("hair_side"))
                profile.angleLimitAngle = 48f;
            else if (key.Contains("hair"))
                profile.angleLimitAngle = 55f;
            else if (key.Contains("skirt") || key.Contains("cloth"))
                profile.angleLimitAngle = 40f;
            else if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                profile.angleLimitAngle = 25f;
        }
        // When only a root multiplier survived deserialization (e.g. 0.1..2 without
        // the authored base degrees), expand using live-observed ranges so skirts
        // are not locked to ~9deg while Magica authoring is 60/90/120 with curves.
        if (profile.angleLimitUse &&
            profile.angleLimitAngle > 0f &&
            profile.angleLimitAngle < 3f &&
            (profile.angleLimitAngleTip <= 0f || profile.angleLimitAngleTip < 3f))
        {
            var mulRoot = Mathf.Clamp(profile.angleLimitAngle, 0.05f, 1f);
            var mulTip = profile.angleLimitAngleTip > 0f
                ? Mathf.Clamp(profile.angleLimitAngleTip, 0.05f, 1.5f)
                : 1f;
            float baseDeg;
            if (key.Contains("skirt") || key.Contains("cloth"))
                baseDeg = 90f;
            else if (key.Contains("hair_front") || key.Contains("front_side"))
                baseDeg = 60f;
            else if (key.Contains("hair"))
                baseDeg = 90f;
            else if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                baseDeg = 10f;
            else if (key.Contains("wing") || key.Contains("acce") || key.Contains("ribbon"))
                baseDeg = 60f;
            else
                baseDeg = 60f;
            profile.angleLimitAngle = baseDeg * mulRoot;
            profile.angleLimitAngleTip = baseDeg * mulTip;
        }
        if (profile.angleLimitUse &&
            profile.angleLimitAngleTip <= 0f &&
            profile.angleLimitAngle > 0f)
        {
            profile.angleLimitAngleTip = profile.angleLimitAngle;
        }
        // Prefab curves sometimes only recover a low root sample for skirts
        // (e.g. 90deg * 0.1 => ~9deg). Live Magica curves free up toward the tip
        // (often full authored degrees). Expand tip when recovered tip is still
        // well below the live-observed group target.
        if (profile.angleLimitUse && profile.angleLimitAngle > 0f)
        {
            float tipTarget = 0f;
            if (key.Contains("skirt") || key.Contains("cloth"))
                tipTarget = 90f;
            else if (key.Contains("hair_front") || key.Contains("front_side"))
                tipTarget = 60f;
            else if (key.Contains("hair_side"))
                tipTarget = 90f;
            else if (key.Contains("hair"))
                tipTarget = 90f;
            else if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                tipTarget = 20f;
            else if (key.Contains("wing"))
                tipTarget = 35f;
            else if (key.Contains("ribbon") || key.Contains("acce"))
                tipTarget = 60f;

            if (tipTarget > 0f)
            {
                var tip = profile.angleLimitAngleTip > 0f
                    ? profile.angleLimitAngleTip
                    : profile.angleLimitAngle;
                // Expand when tip is still a partial curve sample (< 55% of live target)
                // or when root is tight and tip barely rose.
                var needsExpand =
                    tip < tipTarget * 0.55f ||
                    (profile.angleLimitAngle <= 25f && tip <= profile.angleLimitAngle * 1.5f);
                if (needsExpand && tipTarget > tip)
                    profile.angleLimitAngleTip = tipTarget;
            }
        }
        if (profile.distanceStiffness <= 0f &&
            (key.Contains("hair") || key.Contains("skirt") || key.Contains("cloth") ||
             key.Contains("opai") || key.Contains("breast") || key.Contains("bust")))
        {
            profile.distanceStiffness = key.Contains("opai") || key.Contains("breast") || key.Contains("bust")
                ? 0.35f
                : (key.Contains("skirt") || key.Contains("cloth") ? 0.28f : 0.18f);
        }

        // Live MagicaCloth2 dumps consistently use Reset teleport with
        // distance=0.5 and rotation=90 on character cloth/hair/accessory profiles.
        // Some recovered accessory groups only expose partial inertia data; if they
        // already match as Magica profiles, fill the common live defaults.
        var looksLikeCharacterCloth =
            key.Contains("hair") || key.Contains("skirt") || key.Contains("cloth") ||
            key.Contains("acce") || key.Contains("accessory") || key.Contains("ribbon") ||
            key.Contains("wing") || key.Contains("opai") || key.Contains("breast") || key.Contains("bust");
        if (profile.teleportMode == 0 && looksLikeCharacterCloth &&
            (profile.radius > 0f || profile.damping > 0f || profile.gravity > 0f || profile.springUse))
        {
            profile.teleportMode = 1; // Reset
        }
        if (profile.teleportMode != 0)
        {
            if (!profile.teleportDistanceUse || profile.teleportDistance <= 0f)
            {
                profile.teleportDistance = 0.5f;
                profile.teleportDistanceUse = true;
            }
            if (!profile.teleportRotationUse || profile.teleportRotation <= 0f)
            {
                profile.teleportRotation = 90f;
                profile.teleportRotationUse = true;
            }
        }

        if (profile.springUse)
        {
            if (profile.springPower < 0f)
            {
                if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                    profile.springPower = 0.15f;
                else if (key.Contains("skirt") || key.Contains("cloth"))
                    profile.springPower = 0.03f;
                else
                    profile.springPower = 0.04f;
            }

            if (profile.springLimitDistance <= 0f)
            {
                if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
                    profile.springLimitDistance = 0.0015f;
                else if (key.Contains("skirt") || key.Contains("cloth"))
                    profile.springLimitDistance = 0.05f;
                else
                    profile.springLimitDistance = 0.1f;
            }

            if (profile.springNormalLimitRatio <= 0f &&
                !(key.Contains("opai") || key.Contains("breast") || key.Contains("bust")))
            {
                profile.springNormalLimitRatio = 1f;
            }
        }

        if (!profile.particleSpeedLimitUse &&
            (key.Contains("hair_pony") || key.Contains("front_side") || key.Contains("hair_front") ||
             key.Contains("skirt") || key.Contains("cloth") ||
             key.Contains("opai") || key.Contains("breast") || key.Contains("bust")))
        {
            profile.particleSpeedLimitUse = true;
            profile.particleSpeedLimit = profile.particleSpeedLimit > 0f ? profile.particleSpeedLimit : 4f;
        }

        if (!profile.movementSpeedLimitUse &&
            (key.Contains("hair") || key.Contains("skirt") || key.Contains("cloth") ||
             key.Contains("opai") || key.Contains("breast") || key.Contains("bust")))
        {
            profile.movementSpeedLimitUse = true;
            if (profile.movementSpeedLimit <= 0f)
                profile.movementSpeedLimit = key.Contains("opai") || key.Contains("breast") || key.Contains("bust") ? 1f : 5f;
        }

        if (profile.depthInertia <= 0f)
        {
            if (key.Contains("front_side") || key.Contains("hair_side"))
                profile.depthInertia = 1f;
            else if (key.Contains("skirt") || key.Contains("cloth"))
                profile.depthInertia = 0.25f;
        }

        if (profile.centrifugalAcceleration <= 0f)
        {
            if (key.Contains("front_side") || key.Contains("skirt") || key.Contains("cloth"))
                profile.centrifugalAcceleration = 0.1f;
        }
    }

    static void AddBoneNameAliases(HashSet<string> names, string name)
    {
        if (names == null || string.IsNullOrWhiteSpace(name))
            return;

        names.Add(name);
        var canonical = CanonicalDynamicBoneName(name);
        if (!string.IsNullOrWhiteSpace(canonical))
            names.Add(canonical);
    }

    static string CanonicalDynamicBoneName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return name;

        var text = name.Trim();
        if (text.EndsWith("_acce", System.StringComparison.OrdinalIgnoreCase))
            text = text.Substring(0, text.Length - "_acce".Length);

        var helperIndex = text.LastIndexOf("_Helper", System.StringComparison.OrdinalIgnoreCase);
        if (helperIndex >= 0)
            text = text.Substring(0, helperIndex);

        var underscore = text.LastIndexOf('_');
        if (underscore > 0 && underscore < text.Length - 1)
        {
            var numericSuffix = true;
            for (var i = underscore + 1; i < text.Length; i++)
                if (!char.IsDigit(text[i]))
                {
                    numericSuffix = false;
                    break;
                }

            if (numericSuffix && IsDynamicBone(text.Substring(0, underscore)))
                text = text.Substring(0, underscore);
        }

        return text;
    }

    static float Normalize01(float value, float fallback)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return Mathf.Clamp01(fallback);
        if (value < 0f)
            return Mathf.Clamp01(fallback);
        if (value <= 1f)
            return Mathf.Clamp01(value);
        return Mathf.Clamp01(value / 100f);
    }

    static void ReadMagicaTeleportThreshold(
        object inertiaConstraint,
        string propertyName,
        string fieldName,
        int teleportMode,
        out bool use,
        out float value)
    {
        use = false;
        value = 0f;
        if (inertiaConstraint == null)
            return;

        // Prefer the real MagicaCloth2 float layout first.
        var direct = ReadFloatPropertyOrField(inertiaConstraint, fieldName, float.NaN);
        if (!float.IsNaN(direct))
        {
            value = Mathf.Max(0f, direct);
            use = teleportMode != 0 && value > 0f;
            return;
        }

        var boxed = ReadObjectPropertyOrField(inertiaConstraint, propertyName, fieldName);
        if (boxed == null)
            return;

        if (boxed is float floatValue)
        {
            value = Mathf.Max(0f, floatValue);
            use = teleportMode != 0 && value > 0f;
            return;
        }

        if (boxed is double doubleValue)
        {
            value = Mathf.Max(0f, (float)doubleValue);
            use = teleportMode != 0 && value > 0f;
            return;
        }

        // Legacy/local CheckSliderSerializeData compatibility path.
        use = ReadBoolPropertyOrField(boxed, "use", false);
        value = Mathf.Max(0f, ReadFloatPropertyOrField(boxed, "value", 0f));
        if (!use && teleportMode != 0 && value > 0f)
            use = true;
    }

    static object ReadObjectPropertyOrField(object source, string propertyName, string fieldName)
    {
        if (source == null) return null;
        var type = source.GetType();
        var property = type.GetProperty(propertyName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null)
            return property.GetValue(source);

        var field = FindField(type, fieldName);
        return field != null ? field.GetValue(source) : null;
    }

    static float ReadFloatPropertyOrField(object source, string name, float fallback)
    {
        if (source == null) return fallback;
        var type = source.GetType();
        var property = type.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null && property.GetValue(source) is float propertyValue)
            return propertyValue;

        var field = FindField(type, name);
        return field != null && field.GetValue(source) is float fieldValue ? fieldValue : fallback;
    }

    static float ReadCurveSerializeValue(object source, string name, float fallback)
    {
        ReadCurveSerializeData(source, name, fallback, out var value, out _, out _);
        return value;
    }

    static float ReadFloatOrCurveSerializeValue(object source, string name, float fallback)
    {
        if (source == null)
            return fallback;

        var boxed = ReadObjectPropertyOrField(source, name, name);
        if (boxed == null)
        {
            // Some stubs historically stored the field as a plain float.
            return ReadFloatPropertyOrField(source, name, fallback);
        }

        if (boxed is float f)
            return f;
        if (boxed is double d)
            return (float)d;
        if (boxed is int i)
            return i;
        if (boxed is AnimationCurve directCurve)
        {
            if (directCurve == null || directCurve.length <= 0)
                return fallback;
            return directCurve.Evaluate(0f);
        }

        // CurveSerializeData or similar object shape.
        var asFloat = ReadFloatPropertyOrField(boxed, "value", float.NaN);
        if (!float.IsNaN(asFloat))
        {
            var useCurve = ReadBoolPropertyOrField(boxed, "useCurve", false);
            if (useCurve)
            {
                var animationCurve = ReadObjectPropertyOrField(boxed, "Curve", "curve") as AnimationCurve;
                if (animationCurve != null && animationCurve.length > 0)
                {
                    var mul = animationCurve.Evaluate(0f);
                    if (Mathf.Abs(mul) > 0.0000001f)
                        return asFloat * mul;
                }
            }
            return asFloat;
        }

        return ReadFloatPropertyOrField(source, name, fallback);
    }

    static void ReadCurveSerializeData(
        object source,
        string name,
        float fallback,
        out float value,
        out bool useCurve,
        out float tipValue)
    {
        value = fallback;
        useCurve = false;
        tipValue = fallback;
        var curveData = ReadObjectPropertyOrField(source, name, name);
        if (curveData == null)
        {
            // Backward-compatible plain float field (older local stubs).
            value = ReadFloatPropertyOrField(source, name, fallback);
            tipValue = value;
            return;
        }

        if (curveData is float plainFloat)
        {
            value = plainFloat;
            tipValue = plainFloat;
            return;
        }

        if (curveData is AnimationCurve onlyCurve)
        {
            if (onlyCurve != null && onlyCurve.length > 0)
            {
                useCurve = true;
                value = onlyCurve.Evaluate(0f);
                tipValue = onlyCurve.Evaluate(1f);
            }
            return;
        }

        // MagicaCloth2 CurveSerializeData.Evaluate(time) uses the base value and,
        // when useCurve is on, multiplies by the AnimationCurve (default Linear 1..1).
        // Reading only the curve keys drops authored degrees/stiffness (e.g. 90 * 0.2
        // was incorrectly recovered as 0.2 and locked skirts/hair).
        value = ReadFloatPropertyOrField(curveData, "value", fallback);
        tipValue = value;
        useCurve = ReadBoolPropertyOrField(curveData, "useCurve", false);
        if (!useCurve)
            return;

        var animationCurve = ReadObjectPropertyOrField(curveData, "Curve", "curve") as AnimationCurve;
        if (animationCurve == null || animationCurve.length <= 0)
            return;

        var rootMul = animationCurve.Evaluate(0f);
        var tipMul = animationCurve.Evaluate(1f);
        // Guard against empty/default curves that evaluate to 0 and wipe the value.
        if (Mathf.Abs(rootMul) <= 0.0000001f && Mathf.Abs(tipMul) <= 0.0000001f)
            return;
        value = value * rootMul;
        tipValue = tipValue * tipMul;
        if (value < 0f && fallback >= 0f)
            value = fallback;
        if (tipValue < 0f)
            tipValue = value;
    }

    static string ReadStringPropertyOrField(object source, string propertyName, string fieldName, string fallback)
    {
        if (source == null) return fallback;
        var type = source.GetType();
        var property = type.GetProperty(propertyName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null && property.GetValue(source) is string propertyValue)
            return propertyValue;

        var field = FindField(type, fieldName);
        return field != null && field.GetValue(source) is string fieldValue ? fieldValue : fallback;
    }

    static bool ReadBoolPropertyOrField(object source, string name, bool fallback)
    {
        if (source == null) return fallback;
        var type = source.GetType();
        var property = type.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null && property.GetValue(source) is bool propertyValue)
            return propertyValue;

        var field = FindField(type, name);
        return field != null && field.GetValue(source) is bool fieldValue ? fieldValue : fallback;
    }

    static int ReadEnumIntPropertyOrField(object source, string name, int fallback)
    {
        if (source == null) return fallback;
        var type = source.GetType();
        var property = type.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null)
            return ConvertEnumLikeToInt(property.GetValue(source), fallback);

        var field = FindField(type, name);
        return field != null ? ConvertEnumLikeToInt(field.GetValue(source), fallback) : fallback;
    }

    static int ConvertEnumLikeToInt(object value, int fallback)
    {
        if (value == null)
            return fallback;
        if (value is int intValue)
            return intValue;
        if (value is byte byteValue)
            return byteValue;
        if (value is short shortValue)
            return shortValue;
        if (value.GetType().IsEnum)
            return System.Convert.ToInt32(value);
        return fallback;
    }

    static Vector3 ReadVector3PropertyOrField(object source, string name, Vector3 fallback)
    {
        if (source == null) return fallback;
        var type = source.GetType();
        var property = type.GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null && property.GetValue(source) is Vector3 propertyValue)
            return propertyValue;

        var field = FindField(type, name);
        return field != null && field.GetValue(source) is Vector3 fieldValue ? fieldValue : fallback;
    }

    static IEnumerable<Transform> ReadTransformList(object source, string fieldName)
    {
        if (source == null) yield break;
        var field = FindField(source.GetType(), fieldName);
        if (field?.GetValue(source) is not System.Collections.IEnumerable values)
            yield break;

        foreach (var value in values)
            if (value is Transform transform)
                yield return transform;
    }

    static IEnumerable<Transform> ReadComponentTransformList(object source, params string[] names)
    {
        if (source == null || names == null)
            yield break;

        System.Collections.IEnumerable values = null;
        foreach (var name in names)
        {
            var candidate = ReadObjectPropertyOrField(source, name, name);
            if (candidate is System.Collections.IEnumerable enumerable)
            {
                values = enumerable;
                break;
            }
        }

        if (values == null)
            yield break;

        foreach (var value in values)
        {
            // Unity destroyed objects are fake-null; must check (bool) before .transform
            // or MissingReferenceException freezes Play during Rebuild.
            if (value is Component component)
            {
                if (component == null)
                    continue;
                Transform tr = null;
                try { tr = component.transform; }
                catch { continue; }
                if (tr != null)
                    yield return tr;
            }
            else if (value is Transform transform && transform != null)
            {
                yield return transform;
            }
        }
    }

    static IEnumerable<Transform> ReadMagicaLoadedColliderMarkers(object controller)
    {
        var loaded = ReadObjectPropertyOrField(controller, "LoadedColliderControllers", "loadedColliderControllers");
        if (loaded is not System.Collections.IEnumerable values)
            yield break;

        foreach (var value in values)
        {
            if (value == null)
                continue;

            var collider = ReadObjectPropertyOrField(value, "Collider", "collider") as Component;
            if (collider == null) continue;
            Transform tr = null;
            try { tr = collider.transform; } catch { continue; }
            if (tr != null)
                yield return tr;
        }
    }

    static IEnumerable<Transform> ReadMagicaCategoryColliderMarkers(object controller)
    {
        if (controller == null)
            yield break;

        var categories = ReadStringEnumerable(ReadObjectPropertyOrField(controller, "CollideCategories", "collideCategories"))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(System.StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (categories.Length == 0)
            yield break;

        var emitted = new HashSet<Transform>();

        // Prefer the game group API (fuzzy category matching + supplemental search).
        var group = ReadObjectPropertyOrField(controller, "ClothGroup", "clothGroup");
        if (group != null)
        {
            var getControllers = group.GetType().GetMethod(
                "GetColliderControllers",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic,
                null,
                new[] { typeof(string) },
                null);
            if (getControllers != null)
            {
                foreach (var category in categories)
                {
                    if (getControllers.Invoke(group, new object[] { category }) is not System.Collections.IEnumerable controllers)
                        continue;
                    foreach (var colliderController in controllers)
                    {
                        if (colliderController == null)
                            continue;
                        var collider = ReadObjectPropertyOrField(colliderController, "Collider", "collider") as Component;
                        if (collider == null)
                            collider = colliderController as Component;
                        if (collider == null || collider.transform == null || !emitted.Add(collider.transform))
                            continue;
                        yield return collider.transform;
                    }
                }
            }
        }

        // Direct category-data walk with fuzzy name matching as a second path.
        var categoryDatas = ReadObjectPropertyOrField(group, "ColliderCategoryDatas", "colliderCategoryDatas");
        if (categoryDatas is System.Collections.IEnumerable dataList)
        {
            foreach (var data in dataList)
            {
                if (data == null)
                    continue;

                var category = ReadStringPropertyOrField(data, "Category", "category", null);
                if (string.IsNullOrWhiteSpace(category) ||
                    !categories.Any(requested => MagicaCategoryNameMatches(requested, category)))
                    continue;

                var colliderControllers = ReadObjectPropertyOrField(data, "ColliderControllers", "colliderControllers");
                if (colliderControllers is not System.Collections.IEnumerable controllers)
                    continue;

                foreach (var colliderController in controllers)
                {
                    if (colliderController == null)
                        continue;

                    var collider = ReadObjectPropertyOrField(colliderController, "Collider", "collider") as Component;
                    if (collider == null)
                        collider = colliderController as Component;
                    if (collider == null || collider.transform == null || !emitted.Add(collider.transform))
                        continue;

                    yield return collider.transform;
                }
            }
        }

        // Final fallback: map authored category names onto collider transforms in
        // the same character hierarchy (Head -> Head_Collider, LeftArm -> ...).
        if (emitted.Count == 0 && controller is Component host)
        {
            var root = host.transform != null ? host.transform.root : null;
            if (root != null)
            {
                foreach (var marker in root.GetComponentsInChildren<Transform>(true))
                {
                    if (marker == null || string.IsNullOrEmpty(marker.name))
                        continue;
                    if (!marker.name.EndsWith("Collider", System.StringComparison.OrdinalIgnoreCase) &&
                        !marker.name.Contains("Collider", System.StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!categories.Any(requested => MagicaCategoryNameMatches(requested, marker.name)))
                        continue;
                    if (!emitted.Add(marker))
                        continue;
                    yield return marker;
                }
            }
        }
    }

    static bool MagicaCategoryNameMatches(string requested, string actual)
    {
        var request = NormalizeMagicaCategoryName(requested);
        var value = NormalizeMagicaCategoryName(actual);
        if (string.IsNullOrEmpty(request) || string.IsNullOrEmpty(value))
            return false;
        if (request == value || value.Contains(request) || request.Contains(value))
            return true;

        return request switch
        {
            "head" => value.Contains("head") || value.Contains("neck") || value.Contains("hairfront") || value.Contains("hairback"),
            "hairfront" => value.Contains("hairfront") || value.Contains("head"),
            "hairback" => value.Contains("hairback") || value.Contains("head"),
            "spine" => value.Contains("spine") || value.Contains("neck") || value.Contains("chest") || value.Contains("bust") || value.Contains("hips"),
            "chest" => value.Contains("chest") || value.Contains("bust") || value.Contains("spine1") || value.Contains("spine2"),
            "shoulder" => value.Contains("shoulder") || value.Contains("clavicle"),
            "leftarm" => value.Contains("leftarm") || value.Contains("leftupperarm") || value.Contains("leftshoulder"),
            "rightarm" => value.Contains("rightarm") || value.Contains("rightupperarm") || value.Contains("rightshoulder"),
            "leftforearm" => value.Contains("leftforearm") || value.Contains("lefthand"),
            "rightforearm" => value.Contains("rightforearm") || value.Contains("righthand"),
            "leftleg" => value.Contains("leftleg") || value.Contains("leftupleg") || value.Contains("leftfoot"),
            "rightleg" => value.Contains("rightleg") || value.Contains("rightupleg") || value.Contains("rightfoot"),
            "hips" => value.Contains("hips") || value.Contains("skirt"),
            "skirt" => value.Contains("skirt") || value.Contains("hips"),
            _ => false,
        };
    }

    static string NormalizeMagicaCategoryName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        return value
            .Replace("_", string.Empty)
            .Replace("-", string.Empty)
            .Replace(" ", string.Empty)
            .Replace("Collider", string.Empty, System.StringComparison.OrdinalIgnoreCase)
            .ToLowerInvariant();
    }

    static IEnumerable<Transform> ReadMagicaFallbackCategoryColliderMarkers(object controller, MagicaProfile profile)
    {
        var categories = GetLiveMagicaFallbackCategories(profile);
        if (categories == null || categories.Length == 0 || controller is not Component host)
            yield break;

        var root = host.transform != null ? host.transform.root : null;
        if (root == null)
            yield break;

        var emitted = new HashSet<Transform>();
        foreach (var marker in root.GetComponentsInChildren<Transform>(true))
        {
            if (marker == null || string.IsNullOrEmpty(marker.name))
                continue;
            if (!marker.name.Contains("Collider", System.StringComparison.OrdinalIgnoreCase))
                continue;
            if (!categories.Any(requested => MagicaCategoryNameMatches(requested, marker.name)))
                continue;
            if (!emitted.Add(marker))
                continue;
            yield return marker;
        }
    }


    static IEnumerable<Transform> ReadMagicaHeadAreaColliderMarkers(object controller, MagicaProfile profile)
    {
        if (controller is not Component host || profile == null)
            yield break;

        var keyBuilder = new System.Text.StringBuilder();
        keyBuilder.Append(profile.buildId ?? string.Empty);
        keyBuilder.Append(' ');
        keyBuilder.Append(profile.sourceName ?? string.Empty);
        if (profile.rootNames != null)
        {
            foreach (var rootName in profile.rootNames)
            {
                if (!string.IsNullOrWhiteSpace(rootName))
                {
                    keyBuilder.Append(' ');
                    keyBuilder.Append(rootName);
                }
            }
        }
        var key = keyBuilder.ToString().ToLowerInvariant();
        var isHair = key.Contains("hair") || key.Contains("pony") || key.Contains("front") || key.Contains("side") || key.Contains("back");
        var isAccessory = key.Contains("acce") || key.Contains("accessory") || key.Contains("ribbon") || key.Contains("wing") || key.Contains("hracce");
        if (!isHair && !isAccessory)
            yield break;

        var root = host.transform != null ? host.transform.root : null;
        if (root == null)
            yield break;

        foreach (var marker in root.GetComponentsInChildren<Transform>(true))
        {
            if (marker == null || string.IsNullOrEmpty(marker.name))
                continue;
            var name = marker.name.ToLowerInvariant();
            if (!(name.Contains("head_collider") ||
                  name.Contains("hairback_collider") ||
                  name.Contains("hairfront_collider") ||
                  name.Contains("neck_collider")))
                continue;
            yield return marker;
        }
    }

    static bool LooksLikeClothOrSkirtProfile(MagicaProfile profile)
    {
        if (profile == null)
            return false;
        var keyBuilder = new System.Text.StringBuilder();
        keyBuilder.Append(profile.buildId ?? string.Empty);
        keyBuilder.Append(' ');
        keyBuilder.Append(profile.sourceName ?? string.Empty);
        if (profile.rootNames != null)
        {
            foreach (var rootName in profile.rootNames)
            {
                if (!string.IsNullOrWhiteSpace(rootName))
                {
                    keyBuilder.Append(' ');
                    keyBuilder.Append(rootName);
                }
            }
        }
        var key = keyBuilder.ToString().ToLowerInvariant();
        return key.Contains("skirt") || key.Contains("cloth") || key.Contains("dress");
    }

    static string[] GetLiveMagicaFallbackCategories(MagicaProfile profile)
    {
        if (profile == null)
            return System.Array.Empty<string>();

        var keyBuilder = new System.Text.StringBuilder();
        keyBuilder.Append(profile.buildId ?? string.Empty);
        keyBuilder.Append(' ');
        keyBuilder.Append(profile.sourceName ?? string.Empty);
        if (profile.rootNames != null)
        {
            foreach (var rootName in profile.rootNames)
            {
                if (!string.IsNullOrWhiteSpace(rootName))
                {
                    keyBuilder.Append(' ');
                    keyBuilder.Append(rootName);
                }
            }
        }
        var key = keyBuilder.ToString().Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(key))
            return System.Array.Empty<string>();

        // Live MagicaClothController.collideCategories samples for 018/019.
        if (key.Contains("hair_front") || key.Contains("front_side") || key.Contains("hair_front"))
            return new[] { "Head", "HairFront", "HairBack" };
        if (key.Contains("hair_back") || key.Contains("hair back") || key.Contains("back_side"))
            return new[] { "Head", "HairBack", "HairFront", "Spine", "Shoulder" };
        if (key.Contains("hair_side") || key.Contains("hair side"))
            return new[] { "Head", "HairFront", "Spine", "Chest", "Shoulder", "LeftArm", "RightArm", "LeftForeArm", "RightForeArm" };
        if (key.Contains("acce") || key.Contains("accessory") || key.Contains("ribbon") || key.Contains("wing") || key.Contains("hracce"))
            return new[] { "Head", "HairFront", "HairBack" };
        if (key.Contains("hair_pony") || key.Contains("pony"))
            return new[] { "Head", "HairBack", "Spine", "Shoulder" };
        if (key.Contains("opai") || key.Contains("breast") || key.Contains("bust"))
            return new[] { "LeftForeArm", "RightForeArm" };
        // Cloth/skirt groups often recover only a short Magica colliderList while
        // SwayString still authors hips/legs/spine. Without category fallback the
        // exclusive Magica whitelist (allowedColliders=2) drops body capsules and
        // skirts tunnel through legs.
        if (key.Contains("skirt") || key.Contains("cloth") || key.Contains("dress"))
            return new[] { "Hips", "LeftLeg", "RightLeg", "Spine", "Chest", "LeftArm", "RightArm" };
        return System.Array.Empty<string>();
    }

    static IEnumerable<string> ReadStringEnumerable(object source)
    {
        if (source is not System.Collections.IEnumerable values)
            yield break;

        foreach (var value in values)
            if (value is string text)
                yield return text;
    }

    static float ReadBodyParamFloat(object source, string propertyName, string fieldName, float fallback)
    {
        var property = ReadObjectPropertyOrField(source, propertyName, fieldName);
        if (property == null)
            return fallback;

        if (!ReadBoolPropertyOrField(property, "IsEnable", false))
            return fallback; // Disabled controller properties do not overwrite serialized cloth data.
        var max = ReadFloatPropertyOrField(property, "MaxValue", fallback);
        var min = ReadFloatPropertyOrField(property, "MinValue", max);
        if (max < 0f)
            return min >= 0f ? min : fallback;
        if (source is PRISM.Module.CustomMagicaCloth.IAffectedByBodyParam target)
        {
            var body = MagicaClothRuntimeActivator.ResolveBodyParams();
            if (PRISM.Module.CustomMagicaCloth.AffectedByBodyParamExtensions.TryGetInterpolation(
                target, body.Height, body.Bust, body.Head, out var t))
                return Mathf.Lerp(min, max, t);
        }
        return fallback; // No invented midpoint when the game's receiver is unavailable.
    }

    static global::SwayString.ForceParam GetForceParam(
        global::SwayString.ForceParam[] values, int requestedIndex, int fallbackIndex)
    {
        if (values == null || values.Length == 0) return null;
        if (requestedIndex >= 0 && requestedIndex < values.Length && values[requestedIndex] != null)
            return values[requestedIndex];
        if (fallbackIndex >= 0 && fallbackIndex < values.Length && values[fallbackIndex] != null)
            return values[fallbackIndex];
        return values.FirstOrDefault(value => value != null);
    }

    void RestoreGroundPlane()
    {
        hasRestoredGroundPlane = false;
        restoredGroundPlane = default;
        foreach (var swayBone in GetComponentsInChildren<PRISM.SwayBone>(true))
        {
            if (swayBone == null) continue;
            var plane = swayBone.groundPlane;
            if (new Vector3(plane.x, plane.y, plane.z).sqrMagnitude < 0.000001f) continue;
            restoredGroundPlane = plane;
            hasRestoredGroundPlane = true;
            return;
        }
    }

    static float ExactPlaneCollide(ref Vector3 pos, Vector4 plane, float radius)
    {
        var normal = new Vector3(plane.x, plane.y, plane.z);
        var distance = Vector3.Dot(pos, normal) - plane.w - radius;
        if (distance >= 0f) return 0f;
        pos -= normal * distance;
        return -distance;
    }

    // Reconstructed from SwayBoneCollider.CapsuleCollide, token 0x06000133.
    static float ExactCapsuleCollide(in Vector3 posIn, out Vector3 pos,
        Vector3 point0, Vector3 point1, float radius0, float radius1)
    {
        pos = posIn;
        var axis = point1 - point0;
        var radial = posIn - point0;
        var projection = Vector3.Dot(radial, axis);

        if (projection <= 0f)
            return ExactSphereCollide(posIn, out pos, point0, radius0);

        var axisLengthSquared = axis.sqrMagnitude;
        if (projection >= axisLengthSquared)
            return ExactSphereCollide(posIn, out pos, point1, radius1);
        if (axisLengthSquared <= 0f)
            return -1f;

        var rate = projection / axisLengthSquared;
        radial -= axis * rate;
        var radius = radius0 * (1f - rate) + radius1 * rate;
        var distanceSquared = radial.sqrMagnitude;
        if (distanceSquared <= 0f || radius * radius <= distanceSquared)
            return -1f;

        var distance = Mathf.Sqrt(distanceSquared);
        pos += radial * (radius / distance - 1f);
        return radius - distance;
    }

    static float ExactSphereCollide(in Vector3 posIn, out Vector3 pos, Vector3 center, float radius)
    {
        pos = posIn;
        var radial = posIn - center;
        var distanceSquared = radial.sqrMagnitude;
        if (distanceSquared <= 0f || radius * radius <= distanceSquared)
            return -1f;
        var distance = Mathf.Sqrt(distanceSquared);
        pos = center + radial * (radius / distance);
        return radius - distance;
    }

    static void TryReadOriginalCapsule(Transform marker, CollisionProxy proxy)
    {
        foreach (var component in marker.GetComponents<Component>())
        {
            if (component == null || component.GetType().Name != "SwayBoneCollider") continue;
            var type = component.GetType();
            var c0 = type.GetField("C0");
            var r0 = type.GetField("R0");
            var c1 = type.GetField("C1");
            var r1 = type.GetField("R1");
            if (c0 == null || r0 == null || c1 == null || r1 == null) continue;

            proxy.localPoint0 = (Vector3)c0.GetValue(component);
            proxy.originalRadius0 = (float)r0.GetValue(component);
            proxy.localPoint1 = (Vector3)c1.GetValue(component);
            proxy.originalRadius1 = (float)r1.GetValue(component);
            proxy.hasOriginalCapsule = proxy.originalRadius0 > 0f || proxy.originalRadius1 > 0f;
            return;
        }
    }

    static float WorldRadius(Transform marker, float localRadius)
    {
        var x = marker.TransformVector(Vector3.right * localRadius).magnitude;
        var y = marker.TransformVector(Vector3.up * localRadius).magnitude;
        var z = marker.TransformVector(Vector3.forward * localRadius).magnitude;
        return Mathf.Max(x, Mathf.Max(y, z));
    }

    static bool IsUsableColliderRadius(CollisionProxy proxy, float height)
    {
        if (proxy == null || proxy.marker == null)
            return false;
        if (proxy.isPlane)
            return proxy.localPlaneNormal.sqrMagnitude > 0.000001f;

        var maxReasonable = Mathf.Max(0.03f, height * 0.18f);
        if (proxy.hasOriginalCapsule)
        {
            var r0 = WorldRadius(proxy.marker, proxy.originalRadius0);
            var r1 = WorldRadius(proxy.marker, proxy.originalRadius1);
            var max = Mathf.Max(r0, r1);
            return max > 0.0005f && max <= maxReasonable;
        }

        return proxy.radius > 0.0005f && proxy.radius <= maxReasonable;
    }

    float GetCollisionRadius(CollisionProxy proxy, bool firstPoint, bool hair, float particleRadius)
    {
        if (proxy == null)
            return 0f;

        if (proxy.hasOriginalCapsule)
        {
            var localRadius = firstPoint ? proxy.originalRadius0 : proxy.originalRadius1;
            var worldRadius = proxy.stepCacheValid ? (firstPoint ? proxy.stepRadius0 : proxy.stepRadius1) : WorldRadius(proxy.marker, localRadius);
            // Magica HairFront/HairBack shells are large volumetric capsules for
            // particle mesh cloth. Bone-chain previews need a slightly tighter
            // contact radius so hair can rest closer before correction starts.
            if (IsMagicaHairAreaShell(proxy))
                worldRadius *= 0.78f;
            return Mathf.Max(0f, worldRadius + particleRadius + GetDynamicCollisionRadius(proxy));
        }

        var scale = collisionRadiusScale * (hair ? hairCollisionRadiusScale : 1f);
        return Mathf.Max(0f, proxy.radius * scale + particleRadius + GetDynamicCollisionRadius(proxy));
    }

    static float GetDynamicCollisionRadius(CollisionProxy proxy)
    {
        if(proxy!=null&&proxy.stepCacheValid)return proxy.stepDynamicRadius;
        if (proxy == null || proxy.dynamicRadius <= 0f)
            return 0f;

        var key = (proxy.key ?? string.Empty).ToLowerInvariant();
        if (key.Contains("head") || key.Contains("neck") || key.Contains("hips") || key.Contains("leg") || key.Contains("thigh"))
            return 0f;

        return proxy.dynamicRadius;
    }

    void CountRestoredSwayData(out int swayStringCount, out int forceParamCount)
    {
        swayStringCount = 0;
        forceParamCount = 0;
        foreach (var behaviour in GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (behaviour == null || behaviour.GetType().FullName != "PRISM.SwayString") continue;
            swayStringCount++;
            var field = behaviour.GetType().GetField("forceParam");
            if (field?.GetValue(behaviour) is System.Array values)
                forceParamCount += values.Length;
        }
    }

    float EstimateModelHeight()
    {
        var hasBounds = false;
        var bounds = new Bounds(transform.position, Vector3.zero);
        foreach (var renderer in GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || !renderer.enabled) continue;
            if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        return Mathf.Clamp(hasBounds ? bounds.size.y : 1.6f, 0.5f, 4f);
    }

    static bool IsGameCollider(string name)
    {
        return !string.IsNullOrEmpty(name) && name.IndexOf("Collider", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static float EstimateColliderRadius(string key, float height)
    {
        if (key.Contains("head")) return height * 0.065f;
        if (key.Contains("hair")) return height * 0.035f;
        if (key.Contains("skirt")) return height * 0.055f;
        if (key.Contains("hips")) return height * 0.075f;
        if (key.Contains("upleg")) return height * 0.052f;
        if (key.Contains("leg")) return height * 0.043f;
        if (key.Contains("chest") || key.Contains("spine")) return height * 0.052f;
        if (key.Contains("shoulder")) return height * 0.035f;
        if (key.Contains("forearm") || key.Contains("arm")) return height * 0.028f;
        if (key.Contains("hand")) return height * 0.025f;
        if (key.Contains("neck")) return height * 0.030f;
        return height * 0.025f;
    }

    static bool WhitelistContainsProxyMarker(Segment segment, CollisionProxy proxy)
    {
        if (segment?.gameAllowedColliderMarkers == null ||
            segment.gameAllowedColliderMarkers.Count == 0 ||
            proxy?.marker == null)
        {
            return false;
        }

        if (segment.gameAllowedColliderMarkers.Contains(proxy.marker))
            return true;

        var proxyName = proxy.marker.name;
        if (string.IsNullOrEmpty(proxyName))
            return false;

        foreach (var marker in segment.gameAllowedColliderMarkers)
        {
            if (marker == null || string.IsNullOrEmpty(marker.name))
                continue;
            if (string.Equals(marker.name, proxyName, System.StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    static bool HasMagicaHeadAreaWhitelist(Segment segment)
    {
        if (segment?.gameAllowedColliderMarkers == null || segment.gameAllowedColliderMarkers.Count == 0)
            return false;

        foreach (var marker in segment.gameAllowedColliderMarkers)
        {
            if (marker == null || string.IsNullOrEmpty(marker.name))
                continue;
            var name = marker.name.ToLowerInvariant();
            if (name.Contains("head_collider") ||
                name.Contains("hairback_collider") ||
                name.Contains("hairfront_collider") ||
                name.Contains("neck_collider"))
                return true;
        }

        return false;
    }

    static bool IsMagicaHairAreaShell(CollisionProxy proxy)
    {
        if(proxy!=null&&proxy.stepCacheValid)return proxy.stepHairShell;
        if (proxy?.marker == null)
            return false;
        var key = (proxy.key ?? string.Empty).ToLowerInvariant();
        var name = proxy.marker.name.ToLowerInvariant();
        return key.Contains("hairback") || key.Contains("hairfront") ||
               name.Contains("hairback_collider") || name.Contains("hairfront_collider");
    }

    void ResolveSoftHairTipSelfSeparation(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength)
    {
        if (segment == null || segments == null || segments.Count == 0)
            return;

        // Live dumps keep selfMode disabled and only surfaceThickness authored.
        // Treat thickness as a soft minimum spacing between free tips of nearby
        // hair segments owned by the same character rebuild.
        var skin = GetMagicaSelfCollisionSkin(segment, true);
        if (skin <= 0f)
            skin = modelHeight * 0.0025f;
        var minDist = Mathf.Max(skin * 2.2f, modelHeight * 0.0035f);
        var minDistSq = minDist * minDist;

        var push = Vector3.zero;
        var hits = 0;
        foreach (var other in segments)
        {
            if (other == null || other == segment || !other.hair || !other.initialized)
                continue;
            // Prefer neighboring strands: same depth band and not parent/child.
            if (other.bone == segment.bone || other.child == segment.bone || other.bone == segment.child)
                continue;
            if (Mathf.Abs(other.gameChainRate - segment.gameChainRate) > 0.35f)
                continue;

            var delta = candidate - other.tip;
            var distSq = delta.sqrMagnitude;
            if (distSq <= 0.0000000001f || distSq >= minDistSq)
                continue;

            var dist = Mathf.Sqrt(distSq);
            var separation = (minDist - dist) * 0.5f;
            push += delta / dist * separation;
            hits++;
            if (hits >= 4)
                break;
        }

        if (hits == 0 || push.sqrMagnitude <= 0.0000000001f)
            return;

        // Mild blend keeps this from fighting body collision or launching hair.
        candidate += push * 0.55f;
        var fromBase = candidate - basePosition;
        if (fromBase.sqrMagnitude > 0.00000001f)
            candidate = basePosition + fromBase.normalized * boneLength;
    }

    // A skirt attachment may be authored inside the hip capsule. Its fixed
    // base cannot be ejected by rotating the child; forcing the whole edge
    // outside that capsule flips the garment. Keep point/tip collision active.
    static bool CapsuleContainsPoint(Vector3 point, Vector3 p0, Vector3 p1, float r0, float r1)
    {
        var axis = p1 - p0;
        var t = axis.sqrMagnitude > .00000001f ? Mathf.Clamp01(Vector3.Dot(point - p0, axis) / axis.sqrMagnitude) : 0f;
        var radius = Mathf.Lerp(r0, r1, t);
        return radius > 0f && (point - Vector3.Lerp(p0, p1, t)).sqrMagnitude < radius * radius;
    }

    static bool SkipPinnedClothEdgeSample(Segment segment, Vector3 origin, Vector3 p0, Vector3 p1, float r0, float r1, float rate) =>
        segment != null && !segment.hair && !segment.accessory && rate < .999f && CapsuleContainsPoint(origin, p0, p1, r0, r1);

    bool TryHardEdgeCapsuleEject(
        Vector3 basePosition,
        ref Vector3 tip,
        float boneLength,
        Vector3 capsulePoint0,
        Vector3 capsulePoint1,
        float radius0,
        float radius1)
    {
        if (CapsuleContainsPoint(basePosition, capsulePoint0, capsulePoint1, radius0, radius1))
            return false;
        var edge = tip - basePosition;
        if (edge.sqrMagnitude < 0.00000001f || boneLength <= 0.00001f)
            return false;

        ClosestSegmentParameters(
            basePosition,
            tip,
            capsulePoint0,
            capsulePoint1,
            out var edgeRate,
            out var capsuleRate);

        if (edgeRate <= 0.04f || edgeRate >= 0.995f)
            return false;

        var edgePoint = Vector3.LerpUnclamped(basePosition, tip, edgeRate);
        var capsulePoint = Vector3.LerpUnclamped(capsulePoint0, capsulePoint1, capsuleRate);
        var radius = Mathf.Lerp(radius0, radius1, Mathf.Clamp01(capsuleRate));
        if (radius <= 0f)
            return false;

        var radial = edgePoint - capsulePoint;
        var distanceSquared = radial.sqrMagnitude;
        if (distanceSquared <= 0.0000000001f || distanceSquared >= radius * radius)
            return false;

        var distance = Mathf.Sqrt(distanceSquared);
        var correction = radial * (radius / distance - 1f);
        // Full hard eject of the contact point, converted to tip motion.
        var endpoint = correction / Mathf.Max(0.22f, edgeRate);
        if (endpoint.sqrMagnitude > boneLength * boneLength)
            endpoint = endpoint.normalized * boneLength;
        tip += endpoint;
        var fromBase = tip - basePosition;
        if (fromBase.sqrMagnitude > 0.00000001f)
            tip = basePosition + fromBase.normalized * boneLength;
        return true;
    }

    void ResolveSoftClothTipSelfSeparation(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength)
    {
        if (segment == null || segments == null || segments.Count == 0)
            return;

        // Magica cloth selfMode is usually off; surfaceThickness (~0.005) is still
        // authored. Use a very mild tip spacing so neighboring skirt roots do not
        // fully collapse after body contact (not full Magica self-collision).
        var skin = GetMagicaSelfCollisionSkin(segment, false);
        if (skin <= 0f)
            skin = modelHeight * 0.0020f;
        var minDist = Mathf.Max(skin * 1.8f, modelHeight * 0.0028f);
        var minDistSq = minDist * minDist;

        var push = Vector3.zero;
        var hits = 0;
        foreach (var other in segments)
        {
            if (other == null || other == segment || other.hair || other.accessory || !other.initialized)
                continue;
            if (other.bone == segment.bone || other.child == segment.bone || other.bone == segment.child)
                continue;
            if (Mathf.Abs(other.gameChainRate - segment.gameChainRate) > 0.40f)
                continue;

            var delta = candidate - other.tip;
            var distSq = delta.sqrMagnitude;
            if (distSq <= 0.0000000001f || distSq >= minDistSq)
                continue;

            var dist = Mathf.Sqrt(distSq);
            var separation = (minDist - dist) * 0.28f;
            push += delta / dist * separation;
            hits++;
            if (hits >= 3)
                break;
        }

        if (hits == 0 || push.sqrMagnitude <= 0.0000000001f)
            return;

        candidate += push * 0.28f;
        var fromBase = candidate - basePosition;
        if (fromBase.sqrMagnitude > 0.00000001f)
            candidate = basePosition + fromBase.normalized * boneLength;
    }

    // Deep body eject should clear Sway/Magica body capsules without stacking
    // Magica particle-mesh skin (magicaRadius/selfThickness). Those values are
    // authored for the full Magica particle solver; adding them on bone-chain
    // deep resolve recreates early bounce and board-hard skirts.
    float GetDeepEjectParticleRadius(Segment segment, float rate, bool hair)
    {
        if (segment == null)
            return 0f;

        var owner = segment.swayOwner;
        var authored = 0f;
        if (owner != null)
        {
            var root = Mathf.Max(0f, WorldScalar(owner.RestoredAdditionalCollisionRoot));
            var end = Mathf.Max(0f, WorldScalar(owner.RestoredAdditionalCollisionEnd));
            authored = Mathf.Lerp(root, end, Mathf.Clamp01(rate));
        }

        // Tiny contact skin only. Cloth uses slightly more so mid-leg samples
        // still leave the thigh surface instead of resting flush-through.
        var baseSkin = modelHeight * (hair || segment.accessory ? 0.0008f : 0.0014f);
        var maxSkin = modelHeight * (hair || segment.accessory ? 0.004f : 0.0055f);
        return Mathf.Min(baseSkin + authored, maxSkin);
    }

    void ResolveClothTipHardEject(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength)
    {
        if (segment == null || segment.hair || segment.accessory || boneLength <= 0.00001f)
            return;

        // Tip-only multi-pass residual clear. Mid-chain free-half recovery stays in
        // ResolveDeepSwayStringPenetration / ResolveDeepCapsulePenetration. Final
        // tip residual uses a slightly larger contact skin so probe tips leave the
        // thigh surface after mid-chain rotation re-introduced micro clips.
        var particle = Mathf.Max(
            GetDeepEjectParticleRadius(segment, 1f, false),
            modelHeight * 0.0022f);

        for (var pass = 0; pass < 3; pass++)
        {
            var tip = candidate;
            var moved = false;

            if (collisionProxies != null)
            {
                foreach (var proxy in GetAffectingCollisionProxies(segment,false))
                {
                    if (proxy?.marker == null || proxy.isPlane || !ShouldProxyAffectSegment(proxy, segment, false))
                        continue;
                    if (IsMagicaHairAreaShell(proxy))
                        continue;

                    GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                    var radius0 = GetCollisionRadius(proxy, true, false, 0f) + particle;
                    var radius1 = GetCollisionRadius(proxy, false, false, 0f) + particle;

                    // Pure radial tip push first (not length-locked).
                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth >= 0f)
                    {
                        var raw = resolved - tip;
                        if (raw.sqrMagnitude > 0.0000000001f && raw.magnitude >= modelHeight * 0.0003f)
                        {
                            tip += raw;
                            moved = true;
                        }
                    }

                    // Then fixed-length sphere search for remaining tip clips.
                    if (TryFixedLengthCapsuleTipEject(basePosition, ref tip, boneLength, point0, point1, radius0, radius1))
                        moved = true;
                }
            }

            var owner = segment.swayOwner;
            var parameters = owner != null && owner.calcedParam != null && owner.calcedParam.Length > 0
                ? owner.calcedParam
                : (owner != null ? owner.colliderParam : null);
            if (parameters != null)
            {
                var first = GetRestoredColliderStart(segment, owner, parameters.Length);
                for (var i = first; i < parameters.Length; i++)
                {
                    var param = parameters[i];
                    if (param == null || !param.on)
                        continue;
                    var markerTransform = param.runtimeMarker;
                    GetSwayCapsuleGeometry(param,out var point0,out var point1,out var radius0,out var radius1);
                    radius0+=particle;radius1+=particle;

                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth >= 0f)
                    {
                        var raw = resolved - tip;
                        if (raw.sqrMagnitude > 0.0000000001f && raw.magnitude >= modelHeight * 0.0003f)
                        {
                            tip += raw;
                            moved = true;
                        }
                    }

                    if (TryFixedLengthCapsuleTipEject(basePosition, ref tip, boneLength, point0, point1, radius0, radius1))
                        moved = true;
                }
            }

            // Soft re-length after radial tip pushes. Allow tiny stretch so fixed
            // roots near hips can still clear residual tip clips.
            var fromBase = tip - basePosition;
            if (fromBase.sqrMagnitude > 0.00000001f)
            {
                var len = fromBase.magnitude;
                var maxLen = boneLength * 1.04f;
                if (len > maxLen)
                    tip = basePosition + fromBase / len * maxLen;
                else if (len < boneLength * 0.96f)
                    tip = basePosition + fromBase / len * boneLength;
            }

            candidate = tip;
            if (!moved)
                break;
        }

        // Final exact length projection for pose write stability.
        var finalFromBase = candidate - basePosition;
        if (finalFromBase.sqrMagnitude > 0.00000001f)
            candidate = basePosition + finalFromBase.normalized * boneLength;
    }

    void ResolveHairTipHardEject(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength)
    {
        // Hair and head-mounted accessories both need a hard free-tip clear
        // against body/head capsules. Soft multi-sample + partial blends left
        // residual probe depths of 5-8cm on front hair / ribbons.
        if (segment == null || (!segment.hair && !segment.accessory) || boneLength <= 0.00001f)
            return;

        var hair = segment.hair;
        for (var pass = 0; pass < 3; pass++)
        {
            var tip = candidate;
            var particle = GetDeepEjectParticleRadius(segment, 1f, hair);
            var moved = false;

            if (collisionProxies != null)
            {
                foreach (var proxy in collisionProxies)
                {
                    if (proxy?.marker == null || proxy.isPlane)
                        continue;
                    if (IsMagicaHairAreaShell(proxy))
                        continue; // shells stay soft; body/head only
                    if (!IsHeadAreaBodyProxy(proxy))
                        continue;
                    // Magica whitelist exclusive for soft path, but tip hard clear
                    // always accepts head-area body capsules so shell-only lists
                    // cannot leave free tips inside Head/Neck.
                    if (!ShouldProxyAffectSegment(proxy, segment, hair) &&
                        !ShouldHairTipUseHeadAreaProxy(segment, proxy))
                        continue;

                    GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                    var radius0 = GetCollisionRadius(proxy, true, hair, 0f) + particle;
                    var radius1 = GetCollisionRadius(proxy, false, hair, 0f) + particle;

                    // Pure radial tip push first so fixed-length sphere search
                    // starts from a less-penetrated seed.
                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth >= 0f)
                    {
                        var raw = resolved - tip;
                        if (raw.sqrMagnitude > 0.0000000001f && raw.magnitude >= modelHeight * 0.00025f)
                        {
                            tip += raw;
                            moved = true;
                        }
                    }

                    if (TryFixedLengthCapsuleTipEject(basePosition, ref tip, boneLength, point0, point1, radius0, radius1))
                        moved = true;
                }
            }

            // Owner Sway calcedParam often carries the authored Head/Neck capsules
            // even when Magica whitelist shells differ. Use them as a tip fill-in.
            var owner = segment.swayOwner;
            var parameters = owner != null && owner.calcedParam != null && owner.calcedParam.Length > 0
                ? owner.calcedParam
                : (owner != null ? owner.colliderParam : null);
            if (parameters != null)
            {
                var first = GetRestoredColliderStart(segment, owner, parameters.Length);
                for (var i = first; i < parameters.Length; i++)
                {
                    var param = parameters[i];
                    if (param == null || !param.on)
                        continue;
                    if (!IsHeadAreaColliderKey(param.runtimeKey, param.runtimeMarker != null ? param.runtimeMarker.name : null))
                        continue;

                    var markerTransform = param.runtimeMarker;
                    GetSwayCapsuleGeometry(param,out var point0,out var point1,out var radius0,out var radius1);
                    radius0+=particle;radius1+=particle;

                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth >= 0f)
                    {
                        var raw = resolved - tip;
                        if (raw.sqrMagnitude > 0.0000000001f && raw.magnitude >= modelHeight * 0.00025f)
                        {
                            tip += raw;
                            moved = true;
                        }
                    }

                    if (TryFixedLengthCapsuleTipEject(basePosition, ref tip, boneLength, point0, point1, radius0, radius1))
                        moved = true;
                }
            }

            // Soft re-length after radial head-area pushes for short/mid roots.
            var chain = Mathf.Clamp01(segment.gameChainRate);
            if (moved && (segment.accessory || chain <= 0.60f))
            {
                var fromBase = tip - basePosition;
                if (fromBase.sqrMagnitude > 0.00000001f)
                {
                    var len = fromBase.magnitude;
                    var maxRatio = segment.accessory ? 1.85f : Mathf.Lerp(1.55f, 1.18f, chain);
                    var maxLen = boneLength * maxRatio;
                    if (len > maxLen)
                        tip = basePosition + fromBase / len * maxLen;
                }
            }

            candidate = tip;
            if (!moved)
                break;
        }
    }

    static bool ShouldHairTipUseHeadAreaProxy(Segment segment, CollisionProxy proxy)
    {
        if (segment == null || proxy == null || (!segment.hair && !segment.accessory))
            return false;
        if (!IsHeadAreaBodyProxy(proxy))
            return false;

        // Only fill when Magica whitelist exists but is mostly hair-area shells
        // (or omits Head). This recovers head body contact without reopening
        // full-body early bounce on long hair.
        if (segment.gameAllowedColliderMarkers == null || segment.gameAllowedColliderMarkers.Count == 0)
            return true;

        if (WhitelistContainsProxyMarker(segment, proxy))
            return true;

        var hasHeadBody = false;
        var hasShellOnly = false;
        foreach (var marker in segment.gameAllowedColliderMarkers)
        {
            if (marker == null)
                continue;
            var name = marker.name ?? string.Empty;
            var lower = name.ToLowerInvariant();
            if (lower.Contains("hairback") || lower.Contains("hairfront"))
                hasShellOnly = true;
            if (lower.Contains("head") || lower.Contains("neck"))
                hasHeadBody = true;
        }

        return !hasHeadBody || hasShellOnly;
    }

    bool TryFixedLengthCapsuleTipEject(
        Vector3 basePosition,
        ref Vector3 tip,
        float boneLength,
        Vector3 capsulePoint0,
        Vector3 capsulePoint1,
        float radius0,
        float radius1)
    {
        if (boneLength <= 0.00001f)
            return false;

        // Keep tip on the sphere of radius boneLength around the fixed base.
        // Plain radial push then re-length often leaves short head bones inside
        // large head capsules because the base itself sits inside the volume.
        var depth = ExactCapsuleCollide(tip, out var resolved, capsulePoint0, capsulePoint1, radius0, radius1);
        if (depth < 0f)
            return false;

        var push = resolved - tip;
        if (push.sqrMagnitude <= 0.0000000001f || push.magnitude < modelHeight * 0.0006f)
            return false;

        // Candidate 1: push then re-length (works when base is outside).
        var candidateA = tip + push;
        var fromBaseA = candidateA - basePosition;
        if (fromBaseA.sqrMagnitude > 0.00000001f)
            candidateA = basePosition + fromBaseA.normalized * boneLength;

        // Candidate 2: slide on the fixed-length sphere away from capsule axis.
        // Use the radial from capsule closest point through base plane.
        ClosestSegmentParameters(basePosition, tip, capsulePoint0, capsulePoint1, out _, out var capsuleRate);
        var capsulePoint = Vector3.LerpUnclamped(capsulePoint0, capsulePoint1, capsuleRate);
        var radius = Mathf.Lerp(radius0, radius1, Mathf.Clamp01(capsuleRate));
        var radial = tip - capsulePoint;
        if (radial.sqrMagnitude <= 0.0000000001f)
            radial = tip - basePosition;
        if (radial.sqrMagnitude <= 0.0000000001f)
            radial = Vector3.up;
        radial.Normalize();

        // Place tip on sphere around base, biased outward from capsule.
        var outward = radial;
        var baseToTip = tip - basePosition;
        if (baseToTip.sqrMagnitude > 0.00000001f)
        {
            var dir = baseToTip.normalized;
            // Rotate direction slightly toward outward radial (keeps length exact).
            var blended = (dir + outward * 0.85f).normalized;
            if (blended.sqrMagnitude > 0.00000001f)
                dir = blended;
            var candidateB = basePosition + dir * boneLength;
            // Pick the candidate with less residual penetration.
            var depthA = ExactCapsuleCollide(candidateA, out _, capsulePoint0, capsulePoint1, radius0, radius1);
            var depthB = ExactCapsuleCollide(candidateB, out _, capsulePoint0, capsulePoint1, radius0, radius1);
            if (depthB < depthA)
                candidateA = candidateB;
        }

        // Candidate 3+: multi-direction search on the fixed-length sphere.
        // Short front-hair roots need more than one escape pole to leave head
        // capsules while preserving some original heading.
        var originalDir = tip - basePosition;
        if (originalDir.sqrMagnitude <= 0.00000001f)
            originalDir = Vector3.up * boneLength;
        originalDir.Normalize();

        var baseToCapsule = basePosition - capsulePoint;
        var radialOut = baseToCapsule.sqrMagnitude > 0.00000001f
            ? -baseToCapsule.normalized
            : radial;
        // Dense fixed-length sphere samples. Short head-root bones need more
        // angular coverage than a handful of hand-tuned directions.
        var best = candidateA;
        var bestDepth = ExactCapsuleCollide(best, out _, capsulePoint0, capsulePoint1, radius0, radius1);
        if (bestDepth < 0f)
            bestDepth = -1f;

        void Consider(Vector3 sample)
        {
            var sampleDepth = ExactCapsuleCollide(sample, out _, capsulePoint0, capsulePoint1, radius0, radius1);
            if (sampleDepth < 0f)
            {
                best = sample;
                bestDepth = -1f;
                return;
            }
            if (bestDepth < 0f)
                return;
            if (sampleDepth < bestDepth)
            {
                best = sample;
                bestDepth = sampleDepth;
            }
        }

        Consider(basePosition + originalDir * boneLength);
        Consider(basePosition + radialOut * boneLength);
        Consider(basePosition + (originalDir + radialOut).normalized * boneLength);
        Consider(basePosition + (originalDir * 0.35f + radialOut * 0.65f).normalized * boneLength);
        var horizontal = Vector3.ProjectOnPlane(radialOut, Vector3.up);
        if (horizontal.sqrMagnitude > 0.00000001f)
            Consider(basePosition + horizontal.normalized * boneLength);
        Consider(basePosition + (originalDir + Vector3.down * 0.35f).normalized * boneLength);
        Consider(basePosition + (originalDir + Vector3.forward * 0.35f).normalized * boneLength);
        Consider(basePosition + (originalDir - Vector3.forward * 0.35f).normalized * boneLength);
        Consider(basePosition + (originalDir + Vector3.right * 0.35f).normalized * boneLength);
        Consider(basePosition + (originalDir - Vector3.right * 0.35f).normalized * boneLength);

        // Fibonacci-ish sphere ring for residual short-root cases.
        const int ringSamples = 16;
        for (var i = 0; i < ringSamples && bestDepth >= 0f; i++)
        {
            var angle = (i / (float)ringSamples) * Mathf.PI * 2f;
            var ring = (radialOut * 0.55f +
                        Vector3.Cross(radialOut, Vector3.up).normalized * Mathf.Sin(angle) * 0.70f +
                        Vector3.Cross(radialOut, Vector3.right).normalized * Mathf.Cos(angle) * 0.70f).normalized;
            if (ring.sqrMagnitude <= 0.00000001f)
                continue;
            // Keep a fraction of original heading so strands do not all collapse.
            var dir = (ring * 0.75f + originalDir * 0.25f).normalized;
            Consider(basePosition + dir * boneLength);
        }

        // Soft stretch escape: Magica particle cloth can leave the exact bone
        // length slightly. Allow up to 10% stretch only when fixed-length sphere
        // is still inside the head capsule. Keeps long hair lengths intact when
        // a free fixed-length sample already exists.
        if (bestDepth >= 0f)
        {
            // Grow length until clear or +30%. Magica particles are not locked to
            // exact bone length; short head roots need this to leave Head_Collider.
            var escapeDir = (best - basePosition);
            if (escapeDir.sqrMagnitude <= 0.00000001f)
                escapeDir = radialOut.sqrMagnitude > 0.00000001f ? radialOut : originalDir;
            if (escapeDir.sqrMagnitude > 0.00000001f)
            {
                escapeDir.Normalize();
                for (var s = 0; s < 6 && bestDepth >= 0f; s++)
                {
                    var stretch = boneLength * (1.05f + s * 0.05f);
                    var stretched = basePosition + escapeDir * stretch;
                    var stretchDepth = ExactCapsuleCollide(stretched, out _, capsulePoint0, capsulePoint1, radius0, radius1);
                    if (stretchDepth < bestDepth)
                    {
                        best = stretched;
                        bestDepth = stretchDepth < 0f ? -1f : stretchDepth;
                    }
                    if (stretchDepth < 0f)
                        break;
                }
            }
        }

        candidateA = best;
        if ((candidateA - tip).sqrMagnitude <= 0.0000000001f)
            return false;

        tip = candidateA;
        return true;
    }

    void SoftClampHairTipLength(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 tip,
        float boneLength)
    {
        if (segment == null || boneLength <= 0.00001f)
            return;
        if (!segment.hair && !segment.accessory)
            return;

        // Magica particle cloth is not an exact bone-length chain. Short front
        // hair / head accessories need a soft length window so fixed-length
        // re-projection cannot pull a cleared tip back into Head_Collider.
        var chain = Mathf.Clamp01(segment.gameChainRate);
        if (chain > 0.55f && !segment.accessory)
            return;

        var fromBase = tip - basePosition;
        if (fromBase.sqrMagnitude <= 0.00000001f)
            return;

        var len = fromBase.magnitude;
        var minRatio = segment.accessory ? 0.60f : Mathf.Lerp(0.70f, 0.88f, chain);
        var maxRatio = segment.accessory ? 1.85f : Mathf.Lerp(1.55f, 1.15f, chain);
        var minLen = boneLength * minRatio;
        var maxLen = boneLength * maxRatio;
        var before = tip;
        if (len < minLen)
            tip = basePosition + fromBase / len * minLen;
        else if (len > maxLen)
            tip = basePosition + fromBase / len * maxLen;

        // Never re-introduce head penetration when clamping length down.
        if ((tip - before).sqrMagnitude > 0.0000000001f &&
            MeasureHeadAreaTipPenetration(segment, tip) >
            MeasureHeadAreaTipPenetration(segment, before) + modelHeight * 0.0002f)
        {
            tip = before;
        }
    }

    float MeasureHeadAreaTipPenetration(Segment segment, Vector3 tip)
    {
        if (segment == null || collisionProxies == null)
            return 0f;

        var maxDepth = 0f;
        var particle = modelHeight * 0.0005f;
        var hairLike = segment.hair || segment.accessory;
        foreach (var proxy in collisionProxies)
        {
            if (proxy?.marker == null || proxy.isPlane || IsMagicaHairAreaShell(proxy))
                continue;
            if (!IsHeadAreaBodyProxy(proxy))
                continue;

            GetCapsuleWorldPoints(proxy,out var point0,out var point1);
            var radius0 = GetCollisionRadius(proxy, true, hairLike, 0f) + particle;
            var radius1 = GetCollisionRadius(proxy, false, hairLike, 0f) + particle;
            var depth = ExactCapsuleCollide(tip, out _, point0, point1, radius0, radius1);
            if (depth > maxDepth)
                maxDepth = depth;
        }

        return maxDepth;
    }

    void FinishHairTipEscape(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 tip,
        float boneLength)
    {
        if (segment == null || (!segment.hair && !segment.accessory) || boneLength <= 0.00001f)
            return;

        // Final free-tip escape for short head-root strands / accessories.
        // 1) full radial capsule eject (ignore exact bone length first)
        // 2) re-apply soft length window
        // This matches Magica particle freedom better than pure fixed-length.
        var particle = modelHeight * 0.0004f;
        // Apply to all hair/acce free tips. SoftClamp still protects long chains
        // from extreme stretch, but residual head clips need this pass.

        for (var pass = 0; pass < 4; pass++)
        {
            var push = Vector3.zero;
            var hits = 0;
            if (collisionProxies != null)
            {
                foreach (var proxy in collisionProxies)
                {
                    if (proxy?.marker == null || proxy.isPlane || IsMagicaHairAreaShell(proxy))
                        continue;
                    if (!IsHeadAreaBodyProxy(proxy))
                        continue;
                    // Always accept head-area body for this final escape.
                    GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                    var radius0 = GetCollisionRadius(proxy, true, segment.hair || segment.accessory, 0f) + particle;
                    var radius1 = GetCollisionRadius(proxy, false, segment.hair || segment.accessory, 0f) + particle;
                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth <= 0f)
                        continue;
                    push += resolved - tip;
                    hits++;
                }
            }

            // Also owner Sway head capsules.
            var owner = segment.swayOwner;
            var parameters = owner != null && owner.calcedParam != null && owner.calcedParam.Length > 0
                ? owner.calcedParam
                : (owner != null ? owner.colliderParam : null);
            if (parameters != null)
            {
                var first = GetRestoredColliderStart(segment, owner, parameters.Length);
                for (var i = first; i < parameters.Length; i++)
                {
                    var param = parameters[i];
                    if (param == null || !param.on)
                        continue;
                    if (!IsHeadAreaColliderKey(param.runtimeKey, param.runtimeMarker != null ? param.runtimeMarker.name : null))
                        continue;
                    var markerTransform = param.runtimeMarker;
                    GetSwayCapsuleGeometry(param,out var point0,out var point1,out var radius0,out var radius1);
                    radius0+=particle;radius1+=particle;
                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth <= 0f)
                        continue;
                    push += resolved - tip;
                    hits++;
                }
            }

            if (hits == 0 || push.sqrMagnitude <= 0.0000000001f)
                break;

            // Full radial eject first (game tip contact is not length-locked).
            tip += push;

            // Short/mid head roots: allow progressive stretch toward escape when
            // still inside head capsules after radial push. Long chains keep soft
            // length only (SoftClamp) so they do not over-elongate.
            var chain = Mathf.Clamp01(segment.gameChainRate);
            if (segment.accessory || chain <= 0.55f)
            {
                var fromBase = tip - basePosition;
                if (fromBase.sqrMagnitude > 0.00000001f)
                {
                    var dir = fromBase.normalized;
                    var maxRatio = segment.accessory ? 1.90f : Mathf.Lerp(1.70f, 1.22f, chain);
                    var targetLen = Mathf.Min(fromBase.magnitude * 1.08f, boneLength * maxRatio);
                    var stretched = basePosition + dir * targetLen;
                    if (MeasureHeadAreaTipPenetration(segment, stretched) <=
                        MeasureHeadAreaTipPenetration(segment, tip) + modelHeight * 0.0001f)
                    {
                        tip = stretched;
                    }
                }
            }

            // SoftClamp only after clear-ish state; MeasureHeadArea inside SoftClamp
            // prevents re-opening penetration when shrinking length.
            SoftClampHairTipLength(segment, basePosition, ref tip, boneLength);
        }

        // Final residual: if still slightly inside head and this is a short root,
        // push once more along outward radial without reopening long-chain stretch.
        if ((segment.accessory || Mathf.Clamp01(segment.gameChainRate) <= 0.40f) &&
            MeasureHeadAreaTipPenetration(segment, tip) > modelHeight * 0.0008f)
        {
            var residualParticle = modelHeight * 0.0008f;
            var residualPush = Vector3.zero;
            var residualHits = 0;
            if (collisionProxies != null)
            {
                foreach (var proxy in collisionProxies)
                {
                    if (proxy?.marker == null || proxy.isPlane || IsMagicaHairAreaShell(proxy))
                        continue;
                    if (!IsHeadAreaBodyProxy(proxy))
                        continue;
                    GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                    var radius0 = GetCollisionRadius(proxy, true, true, 0f) + residualParticle;
                    var radius1 = GetCollisionRadius(proxy, false, true, 0f) + residualParticle;
                    var depth = ExactCapsuleCollide(tip, out var resolved, point0, point1, radius0, radius1);
                    if (depth <= 0f)
                        continue;
                    residualPush += resolved - tip;
                    residualHits++;
                }
            }
            if (residualHits > 0 && residualPush.sqrMagnitude > 0.0000000001f)
            {
                tip += residualPush;
                SoftClampHairTipLength(segment, basePosition, ref tip, boneLength);
            }
        }
    }

    Vector3 ProjectHairSafeRestTip(
        Segment segment,
        Vector3 basePosition,
        Vector3 restTip,
        float boneLength)
    {
        if (segment == null || boneLength <= 0.00001f)
            return restTip;

        var tip = restTip;
        // One-pass hard clear of authored rest against head-area capsules so
        // stiffness targets never sit inside Head/Neck.
        if (useHardHairTipEject)
            ResolveHairTipHardEject(segment, basePosition, ref tip, boneLength);
        SoftClampHairTipLength(segment, basePosition, ref tip, boneLength);
        FinishHairTipEscape(segment, basePosition, ref tip, boneLength);
        return tip;
    }

    static bool IsHeadAreaBodyProxy(CollisionProxy proxy)
    {
        if(proxy!=null&&proxy.stepCacheValid)return proxy.stepHeadArea;
        if (proxy == null)
            return false;
        return IsHeadAreaColliderKey(proxy.key, proxy.marker != null ? proxy.marker.name : null);
    }

    static bool IsHeadAreaColliderKey(string key, string markerName)
    {
        var text = ((key ?? string.Empty) + " " + (markerName ?? string.Empty)).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text))
            return false;
        // Explicit body/head shells used by hair collision. Skip hips/legs.
        if (text.Contains("hip") || text.Contains("leg") || text.Contains("thigh") || text.Contains("skirt"))
            return false;
        return text.Contains("head") ||
               text.Contains("neck") ||
               text.Contains("spine") ||
               text.Contains("shoulder") ||
               text.Contains("chest") ||
               text.Contains("bust") ||
               text.Contains("atama") ||
               text.Contains("kata");
    }

    void ResolveDeepSwayStringPenetration(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength)
    {
        var owner = segment != null ? segment.swayOwner : null;
        var parameters = owner != null && owner.calcedParam != null && owner.calcedParam.Length > 0
            ? owner.calcedParam
            : (owner != null ? owner.colliderParam : null);
        if (parameters == null || parameters.Length == 0 || boneLength <= 0.00001f)
            return;

        // Sample the free half of the chain. Soft multi-sample can leave a
        // mid-thigh bone inside a leg capsule while the free tip looks clear;
        // hard tip-only eject then cannot recover the middle of the edge.
        // Skip near-root rates: the fixed base often lives inside hip capsules.
        var sampleRates = DeepClothCollisionSamples;
        var tip = candidate;
        var firstColliderIndex = GetRestoredColliderStart(segment, owner, parameters.Length);
        for (var pass = 0; pass < 2; pass++)
        {
            var moved = false;
            for (var parameterIndex = firstColliderIndex; parameterIndex < parameters.Length; parameterIndex++)
            {
                var param = parameters[parameterIndex];
                if (param == null || !param.on)
                    continue;

                var marker = param.runtimeMarker;
                GetSwayCapsuleGeometry(param,out var point0,out var point1,out var radius0,out var radius1);
                if (radius0 <= 0f && radius1 <= 0f)
                    continue;

                // Hard edge resolve (segment vs capsule) without soft response /
                // allowance damping used by the preview soft path.
                if (TryHardEdgeCapsuleEject(basePosition, ref tip, boneLength, point0, point1, radius0, radius1))
                    moved = true;

                foreach (var rate in sampleRates)
                {
                    if (SkipPinnedClothEdgeSample(segment, basePosition, point0, point1, radius0, radius1, rate)) continue;
                    var sample = Vector3.LerpUnclamped(basePosition, tip, rate);
                    var particleRadius = GetDeepEjectParticleRadius(segment, rate, false);
                    if (ExactCapsuleCollide(sample, out var resolved, point0, point1, radius0 + particleRadius, radius1 + particleRadius) < 0f)
                        continue;

                    var raw = resolved - sample;
                    if (raw.sqrMagnitude <= 0.0000000001f)
                        continue;
                    var minDepth = modelHeight * 0.0010f;
                    if (raw.magnitude < minDepth)
                        continue;

                    // Full sample->tip conversion for deep eject (not soft-chain
                    // partial solve). rate is the sample position along the bone.
                    var endpoint = raw / Mathf.Max(0.28f, rate);
                    if (endpoint.sqrMagnitude > boneLength * boneLength)
                        endpoint = endpoint.normalized * boneLength;
                    tip += endpoint;
                    var fromBase = tip - basePosition;
                    if (fromBase.sqrMagnitude > 0.00000001f)
                        tip = basePosition + fromBase.normalized * boneLength;
                    moved = true;
                }
            }

            if (!moved)
                break;
        }

        if ((tip - candidate).sqrMagnitude <= 0.0000000001f)
            return;

        // Full eject for cloth. Feedback no longer gets a free path back inside
        // because the primary path re-ejects after feedback smoothing.
        candidate = tip;
        var finalFromBase = candidate - basePosition;
        if (finalFromBase.sqrMagnitude > 0.00000001f)
            candidate = basePosition + finalFromBase.normalized * boneLength;
    }

    void ResolveDeepCapsulePenetration(
        Segment segment,
        Vector3 basePosition,
        ref Vector3 candidate,
        float boneLength,
        bool hair)
    {
        if (segment == null || collisionProxies == null || collisionProxies.Count == 0)
            return;

        // Cloth deep-ejects mid-chain samples as well as the tip so long edges
        // cannot rest half-inside a thigh capsule. Hair stays tip-focused to
        // avoid early head bounce from multi-sample over-eject.
        var tip = candidate;
        var particleRadius = GetDeepEjectParticleRadius(segment, 1f, hair);
        var sampleRates = hair || segment.accessory
            ? TipOnlyCollisionSamples
            : DeepClothCollisionSamples;
        for (var pass = 0; pass < 2; pass++)
        {
            var moved = false;
            foreach (var proxy in GetAffectingCollisionProxies(segment,hair))
            {
                if (proxy?.marker == null || proxy.isPlane || !ShouldProxyAffectSegment(proxy, segment, hair))
                    continue;
                if (IsMagicaHairAreaShell(proxy))
                    continue; // shells stay soft; deep resolve is for body capsules

                GetCapsuleWorldPoints(proxy,out var point0,out var point1);
                // Deep body eject uses authored capsule radii only (no Magica
                // particle skin, no hair-shell scale). Soft path already applied
                // those layers with allowance/response damping.
                var radius0 = GetCollisionRadius(proxy, true, hair, 0f);
                var radius1 = GetCollisionRadius(proxy, false, hair, 0f);

                if (!hair && !segment.accessory &&
                    TryHardEdgeCapsuleEject(basePosition, ref tip, boneLength, point0, point1, radius0 + particleRadius, radius1 + particleRadius))
                {
                    moved = true;
                }

                foreach (var rate in sampleRates)
                {
                    if (SkipPinnedClothEdgeSample(segment, basePosition, point0, point1, radius0, radius1, rate)) continue;
                    var sample = Vector3.LerpUnclamped(basePosition, tip, rate);
                    var rateRadius = GetDeepEjectParticleRadius(segment, rate, hair);
                    var r0 = radius0 + rateRadius;
                    var r1 = radius1 + rateRadius;
                    if (ExactCapsuleCollide(sample, out var resolved, point0, point1, r0, r1) < 0f)
                        continue;

                    var raw = resolved - sample;
                    if (raw.sqrMagnitude <= 0.0000000001f)
                        continue;
                    // Ignore micro contacts (jitter); only eject real overlaps.
                    var minDepth = modelHeight * (hair ? 0.0010f : 0.0012f);
                    if (raw.magnitude < minDepth)
                        continue;

                    if (rate >= 0.99f || hair || segment.accessory)
                    {
                        tip = tip + raw;
                    }
                    else
                    {
                        var endpoint = raw / Mathf.Max(0.28f, rate);
                        if (endpoint.sqrMagnitude > boneLength * boneLength)
                            endpoint = endpoint.normalized * boneLength;
                        tip += endpoint;
                    }

                    var fromBasePass = tip - basePosition;
                    if (fromBasePass.sqrMagnitude > 0.00000001f)
                        tip = basePosition + fromBasePass.normalized * boneLength;
                    moved = true;
                }
            }

            if (!moved)
                break;
        }

        if ((tip - candidate).sqrMagnitude <= 0.0000000001f)
            return;

        // Full eject for skirts. Near-full for hair/acce tips so probe residual
        // does not remain after soft multi-sample damping. Soft path + feedback
        // still provide the game contact feel; this only closes leftover clips.
        if (hair || segment.accessory)
        {
            var blend = hair ? 0.96f : 0.92f;
            candidate = Vector3.Lerp(candidate, tip, blend);
        }
        else
        {
            candidate = tip;
        }
        var fromBase = candidate - basePosition;
        if (fromBase.sqrMagnitude > 0.00000001f)
            candidate = basePosition + fromBase.normalized * boneLength;
    }

    static float GetMagicaHairShellParticleScale(CollisionProxy proxy)
    {
        // Magica HairFront/HairBack capsules are large volumetric shells authored
        // for particle mesh cloth. Bone-chain previews that also add full particle
        // radius over-inflate contact and bounce before visual mesh reaches the head.
        if (!IsMagicaHairAreaShell(proxy))
            return 1f;
        return 0.18f;
    }

    static float GetMagicaHairShellResponseScale(CollisionProxy proxy)
    {
        if (!IsMagicaHairAreaShell(proxy))
            return 1f;
        return 0.40f;
    }

    static bool AffectsHair(string key)
    {
        if (key.Contains("skirt") || key.Contains("accessory") || key.Contains("acce"))
            return false;

        // Live MagicaCloth sets include HairBack_Collider*/HairFront_Collider as
        // authored head-area shells for hair.  Do not drop them just because the
        // transform name contains "hair".
        if (key.Contains("hairback") || key.Contains("hairfront") || key.Contains("hair_"))
            return true;

        return key.Contains("head") || key.Contains("neck") ||
               key.Contains("chest") || key.Contains("spine") || key.Contains("shoulder") ||
               key.Contains("arm") || key.Contains("hand");
    }

    static string GetColliderClassificationKey(Transform marker)
    {
        if (marker == null) return string.Empty;

        foreach (var component in marker.GetComponents<Component>())
        {
            if (component == null) continue;
            var type = component.GetType();
            if (type.FullName == null ||
                !type.FullName.StartsWith("PRISM.Module.CustomMagicaCloth.", System.StringComparison.Ordinal))
                continue;

            var category = ReadStringPropertyOrField(component, "Category", "category");
            if (!string.IsNullOrEmpty(category))
                return category + " " + marker.name;
        }

        return marker.name + " " + GetParentNameKey(marker);
    }

    static bool IsMagicaColliderComponent(System.Type type)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.FullName == "MagicaCloth2.ColliderComponent")
                return true;
        return false;
    }

    static Vector3 ReadMagicaSize(Component component)
    {
        var field = FindField(component.GetType(), "size");
        return field != null && field.GetValue(component) is Vector3 value ? value : Vector3.zero;
    }

    static Vector3 ReadVector3Field(Component component, string name)
    {
        var field = FindField(component.GetType(), name);
        return field != null && field.GetValue(component) is Vector3 value ? value : Vector3.zero;
    }

    static bool ReadBoolField(Component component, string name)
    {
        var field = FindField(component.GetType(), name);
        return field != null && field.GetValue(component) is bool value && value;
    }

    static Vector3 ReadMagicaCapsuleDirection(Component component)
    {
        var field = FindField(component.GetType(), "direction");
        var direction = field?.GetValue(component)?.ToString();
        var dir = direction switch
        {
            "X" => Vector3.right,
            "Y" => Vector3.up,
            "Z" => Vector3.forward,
            _ => Vector3.up,
        };
        return ReadBoolField(component, "reverseDirection") ? -dir : dir;
    }

    static string ReadStringPropertyOrField(Component component, string propertyName, string fieldName)
    {
        var type = component.GetType();
        var property = type.GetProperty(propertyName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property != null && property.GetValue(component) is string propertyValue)
            return propertyValue;

        var field = FindField(type, fieldName);
        return field != null && field.GetValue(component) is string fieldValue ? fieldValue : null;
    }

    static System.Reflection.FieldInfo FindField(System.Type type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var field = current.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (field != null) return field;
        }
        return null;
    }

    static string GetParentNameKey(Transform marker)
    {
        // A leg's ancestors include Hips; an arm's include Spine. Those are
        // ownership paths, not additional collision categories.
        if (marker != null && !string.IsNullOrEmpty(GetBroadColliderPart(marker.name.ToLowerInvariant())))
            return string.Empty;
        for (var current = marker != null ? marker.parent : null; current != null; current = current.parent)
        {
            if (!string.IsNullOrEmpty(GetBroadColliderPart(current.name.ToLowerInvariant())))
                return current.name;
        }
        return string.Empty;
    }

    static bool AffectsSkirt(string key)
    {
        return key.Contains("skirt") || key.Contains("hips") || key.Contains("upleg") ||
               key.Contains("leg") || key.Contains("hand") || key.Contains("forearm");
    }

    void OnDrawGizmosSelected()
    {
        if (!drawCollisionGizmos || collisionProxies == null) return;
        Gizmos.color = new Color(1f, 0.45f, 0.1f, 0.4f);
        foreach (var proxy in collisionProxies)
            if (proxy?.marker != null)
            {
                if (proxy.isPlane)
                {
                    var center = proxy.marker.TransformPoint(proxy.localPlaneCenter);
                    var normal = proxy.marker.TransformDirection(proxy.localPlaneNormal).normalized;
                    Gizmos.DrawRay(center, normal * Mathf.Max(0.05f, modelHeight * 0.08f));
                    Gizmos.DrawWireCube(center, Vector3.one * Mathf.Max(0.05f, modelHeight * 0.04f));
                }
                else if (proxy.hasOriginalCapsule)
                {
                    Gizmos.DrawWireSphere(proxy.marker.TransformPoint(proxy.localPoint0), GetCollisionRadius(proxy, true, proxy.affectsHair, 0f));
                    Gizmos.DrawWireSphere(proxy.marker.TransformPoint(proxy.localPoint1), GetCollisionRadius(proxy, false, proxy.affectsHair, 0f));
                }
                else Gizmos.DrawWireSphere(proxy.marker.position, GetCollisionRadius(proxy, true, proxy.affectsHair, 0f));
            }
    }

    static bool IsHairBone(string name)
    {
        return !string.IsNullOrEmpty(name) && name.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase);
    }

    static bool IsSkirtBone(string name)
    {
        return !string.IsNullOrEmpty(name) && name.StartsWith("Skirt_", System.StringComparison.OrdinalIgnoreCase);
    }

    static bool IsAccessoryBone(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        if (name.Equals("acce", System.StringComparison.OrdinalIgnoreCase) ||
            name.Equals("acce_geoGp", System.StringComparison.OrdinalIgnoreCase) ||
            name.Equals("acce_boneGp", System.StringComparison.OrdinalIgnoreCase))
            return false;

        return name.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Ribbon_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("ribbon_", System.StringComparison.OrdinalIgnoreCase);
    }

    static bool IsDynamicBone(string name)
    {
        return IsHairBone(name) || IsSkirtBone(name) || IsAccessoryBone(name);
    }

    static int CountDynamicChildren(Transform bone, bool hair, bool skirt, bool accessory)
    {
        if (bone == null)
            return 0;

        var count = 0;
        foreach (Transform candidate in bone)
        {
            if (candidate == null)
                continue;
            if ((hair && IsHairBone(candidate.name)) ||
                (skirt && IsSkirtBone(candidate.name)) ||
                (accessory && IsAccessoryBone(candidate.name)) ||
                candidate.name.EndsWith("end", System.StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }
        return count;
    }

    static int GetDepth(Transform transform)
    {
        var depth = 0;
        for (var current = transform; current != null; current = current.parent) depth++;
        return depth;
    }
}
