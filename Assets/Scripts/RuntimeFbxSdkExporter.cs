#if UNITY_EDITOR || FBXSDK_RUNTIME
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Player-safe FBX writer built on the low-level Autodesk SDK bindings.
/// It keeps meshes, skin weights and the complete transform hierarchy, then
/// samples the active preview clip after the game's Magica cloth loop (with
/// SimpleSpringBonePhysics only for chains that Magica could not claim).
/// </summary>
public static class RuntimeFbxSdkExporter
{
    const float UnitScale = 100f; // Unity metres -> FBX centimetres
    const float PositionEpsilon = 0.00001f;  // ~10 micrometres; filters float noise
    const float RotationEpsilon = 0.00001f; // ~0.0006 degrees
    const float ScaleEpsilon = 0.00001f;

    // Full Live clips (2+ min) are baked via a yielding coroutine so the UI
    // stays responsive. Caps only apply when FbxExporter.BakeFullAnimation=false.
    const float LongClipSeconds = 20f;
    const float ShortClipFps = 60f;
    const int PreviewSimulationRate = 60;
    const int YieldEveryFrames = 1;
    const int ProgressLogEveryFrames = 60;
    const int WriteAnimTracksPerYield = 4;

    sealed class TransformSamples
    {
        public Transform transform;
        public Vector3 restPosition;
        public Quaternion restRotation;
        public Vector3 restScale;
        public Vector3[] positions;
        public Quaternion[] rotations;
        public Vector3[] scales;
        public bool positionChanged;
        public bool rotationChanged;
        public bool scaleChanged;
    }

    sealed class BindPoseSource
    {
        public Matrix4x4 worldBind;
        public int depth;
    }

    // Facial detail meshes are authored in a separate, rolled face coordinate
    // frame.  Their Unity skin weights are valid in the viewer, but exporting
    // the raw bind vertices and asking Blender to reconstruct that second
    // frame makes lashes/tongue/glasses drift or flip.  Keep the evaluated
    // frame-0 geometry in world space, then convert it into the final FBX mesh
    // node space after the body bind pose has been authored.
    sealed class FaceGeometrySnapshot
    {
        public Vector3[] worldVertices;
        public Vector3[] worldNormals;
        public Matrix4x4 meshToWorld;
        public (Vector3[] vertices, Vector3[] normals)[] shapeTargets;
    }

    sealed class AnimationBake
    {
        public string name;
        public float fps;
        public float length;
        public float[] times;
        public readonly Dictionary<Transform, TransformSamples> tracks =
            new Dictionary<Transform, TransformSamples>();
        // FaceAnimation/LipSync changes these weights at runtime. Keep the
        // evaluated values by frame so Blender receives the same expression
        // timeline instead of only the frame-0 facial geometry.
        public readonly Dictionary<SkinnedMeshRenderer, float[][]> blendShapeTracks =
            new Dictionary<SkinnedMeshRenderer, float[][]>();
        public int animatedTransformCount;
        public int physicsSegmentCount;
        public int magicaClothCount;
        public int magicaManagedBoneCount;
        public int magicaManualStepCount;
        public int fallbackPhysicsSegmentCount;
        public int dynamicRotationClampCount;
        public int dynamicPositionClampCount;
        public float maxSecondaryRotationStep;
        public float maxSecondaryPositionStep;
        public string maxSecondaryRotationBone;
        public string maxSecondaryPositionBone;
        public int maxSecondaryRotationFrame;
        public int maxSecondaryPositionFrame;
    }

    /// <summary>
    /// Bakes the game's preview foot behavior onto the export clone.  In live
    /// capture the source already contains AnimationPlayer's mild root
    /// stabilizer; the optional exact mode then removes the remaining support
    /// foot error from the FBX root so a planted foot stays at one anchor.
    /// </summary>
    sealed class BakeMotionStabilizer
    {
        const float ContactHeight = 0.095f;
        // The normal mode mirrors AnimationPlayer's small weighted correction.
        // The exact mode is used after live capture to bake the residual foot
        // error into the exported root.  It does not alter the source model.
        const float NormalContactMaxHorizontalSpeed = 2.75f;
        const float NormalReleaseHeight = 0.16f;
        const float NormalReleaseDistance = 0.42f;
        const float NormalMaxCorrectionStep = 0.035f;
        const float NormalCorrectionWeight = 0.55f;
        const float StrongContactMaxHorizontalSpeed = 1.25f;
        const float StrongReleaseHeight = 0.18f;
        const float StrongReleaseDistance = 0.46f;
        const float StrongMaxCorrectionStep = 0.16f;
        const float StrongCorrectionWeight = 1.0f;
        const float ExactReleaseHeight = 0.18f;
        const float ExactReleaseDistance = 0.60f;

        readonly Transform model;
        readonly Transform leftFoot;
        readonly Transform rightFoot;
        readonly bool active;
        readonly bool strong;
        readonly bool exact;
        Vector3 leftPrevious;
        Vector3 rightPrevious;
        Vector3 leftPreviousLocal;
        Vector3 rightPreviousLocal;
        Vector3 supportAnchor;
        Vector3 rootOffset;
        float groundY;
        int supportFoot; // 0 = none, 1 = left, 2 = right
        bool initialized;

        public bool Active => active;
        public Vector3 RootOffset => rootOffset;
        public float MaxSupportDrift { get; private set; }
        public int LockedFrameCount { get; private set; }
        public int SupportSwitchCount { get; private set; }
        public string Mode => exact ? "exact" : (strong ? "strong" : "normal");

        public BakeMotionStabilizer(
            Transform model,
            Transform leftFoot,
            Transform rightFoot,
            bool active,
            bool strong = false,
            bool exact = false)
        {
            this.model = model;
            this.leftFoot = leftFoot;
            this.rightFoot = rightFoot;
            this.strong = strong;
            this.exact = exact;
            this.active = active && model != null && leftFoot != null && rightFoot != null;
        }

        public void ApplyRootOffset()
        {
            if (!active || model == null || rootOffset.sqrMagnitude <= 0.0000000001f)
                return;
            model.position += rootOffset;
        }

        public void Step(float deltaTime)
        {
            if (!active || model == null || leftFoot == null || rightFoot == null)
                return;

            var left = leftFoot.position;
            var right = rightFoot.position;
            var leftLocal = model.InverseTransformPoint(left);
            var rightLocal = model.InverseTransformPoint(right);
            if (!initialized)
            {
                leftPrevious = left;
                rightPrevious = right;
                leftPreviousLocal = leftLocal;
                rightPreviousLocal = rightLocal;
                groundY = Mathf.Min(left.y, right.y);
                supportFoot = 0;
                initialized = true;
                return;
            }

            var dt = Mathf.Clamp(deltaTime, 1f / 240f, 1f / 15f);
            var leftContact = IsFootContact(left, leftPrevious, leftLocal, leftPreviousLocal, dt);
            var rightContact = IsFootContact(right, rightPrevious, rightLocal, rightPreviousLocal, dt);
            if (supportFoot == 0 || !IsCurrentSupportStillUsable(left, right))
            {
                var previousSupport = supportFoot;
                if (leftContact && (!rightContact || left.y <= right.y + 0.015f))
                {
                    supportFoot = 1;
                    supportAnchor = left;
                }
                else if (rightContact)
                {
                    supportFoot = 2;
                    supportAnchor = right;
                }
                else
                {
                    supportFoot = 0;
                }
                supportAnchor.y = groundY;
                if (supportFoot != previousSupport && supportFoot != 0)
                    SupportSwitchCount++;
            }

            if (supportFoot != 0)
            {
                var supportPosition = supportFoot == 1 ? left : right;
                var correction = supportAnchor - supportPosition;
                correction.y = 0f;

                var drift = correction.magnitude;
                MaxSupportDrift = Mathf.Max(MaxSupportDrift, drift);
                // Match the game: cap the correction per frame and apply only
                // 55%. The game repeats this in LateUpdate, which keeps the
                // planted foot stable without cancelling choreography or root
                // motion at a foot switch.
                var releaseDistance = exact
                    ? ExactReleaseDistance
                    : (strong ? StrongReleaseDistance : NormalReleaseDistance);
                var maxCorrectionStep = exact
                    ? float.MaxValue
                    : (strong ? StrongMaxCorrectionStep : NormalMaxCorrectionStep);
                var correctionWeight = exact
                    ? 1.0f
                    : (strong ? StrongCorrectionWeight : NormalCorrectionWeight);
                if (drift <= releaseDistance * 2.0f)
                {
                    if (drift > maxCorrectionStep)
                        correction = correction.normalized * maxCorrectionStep;
                    correction *= correctionWeight;
                    model.position += correction;
                    if (exact)
                        rootOffset = correction;
                    else
                        rootOffset += correction;
                    if (correction.sqrMagnitude > 0.0000001f)
                        LockedFrameCount++;
                }
                else
                {
                    supportFoot = 0;
                }
            }

            leftPrevious = leftFoot.position;
            rightPrevious = rightFoot.position;
            leftPreviousLocal = model.InverseTransformPoint(leftPrevious);
            rightPreviousLocal = model.InverseTransformPoint(rightPrevious);
        }

        bool IsFootContact(
            Vector3 position,
            Vector3 previousPosition,
            Vector3 localPosition,
            Vector3 previousLocalPosition,
            float dt)
        {
            var height = position.y - groundY;
            // Once the export root trajectory is restored, world velocity also
            // contains intentional actor travel. Strong locking must judge
            // whether the foot is moving relative to that actor instead.
            var delta = strong && !exact
                ? localPosition - previousLocalPosition
                : position - previousPosition;
            delta.y = 0f;
            var horizontalSpeed = delta.magnitude / Mathf.Max(dt, 0.0001f);
            var maxSpeed = strong && !exact
                ? StrongContactMaxHorizontalSpeed
                : NormalContactMaxHorizontalSpeed;
            return height <= ContactHeight && horizontalSpeed <= maxSpeed;
        }

        bool IsCurrentSupportStillUsable(Vector3 left, Vector3 right)
        {
            if (supportFoot == 1)
                return IsSupportFootStillUsable(left, right);
            if (supportFoot == 2)
                return IsSupportFootStillUsable(right, left);
            return false;
        }

        bool IsSupportFootStillUsable(Vector3 support, Vector3 opposite)
        {
            var releaseHeight = exact
                ? ExactReleaseHeight
                : (strong ? StrongReleaseHeight : NormalReleaseHeight);
            var releaseDistance = exact
                ? ExactReleaseDistance
                : (strong ? StrongReleaseDistance : NormalReleaseDistance);
            if (support.y - groundY > releaseHeight)
                return false;
            if (support.y > opposite.y + 0.12f)
                return false;
            var supportFlat = new Vector3(support.x, 0f, support.z);
            var anchorFlat = new Vector3(supportAnchor.x, 0f, supportAnchor.z);
            return Vector3.Distance(supportFlat, anchorFlat) <= releaseDistance;
        }
    }

    /// <summary>
    /// Export-only two-bone foot lock.  PRISM's 019 clip has no usable
    /// HumanoidIKTarget component, so the live preview can only provide a
    /// mild root stabilizer.  Solve the leg on the export clone after copying
    /// the finished live pose, keeping the source model and its game pose
    /// untouched.
    /// </summary>
    sealed class BakeFootLockIk
    {
        const float ContactHeight = 0.095f;
        const float ContactMaxHorizontalSpeed = 2.75f;
        const float ReleaseHeight = 0.18f;
        const float ReleaseDistance = 0.60f;
        const float MinReach = 0.0005f;

        readonly Transform model;
        readonly Transform leftUpperLeg;
        readonly Transform leftLowerLeg;
        readonly Transform leftFoot;
        readonly Transform leftToe;
        readonly Transform rightUpperLeg;
        readonly Transform rightLowerLeg;
        readonly Transform rightFoot;
        readonly Transform rightToe;
        readonly bool active;

        Vector3 leftPrevious;
        Vector3 rightPrevious;
        Vector3 leftAnchor;
        Vector3 rightAnchor;
        Vector3 leftToeAnchor;
        Vector3 rightToeAnchor;
        Quaternion leftToeAnchorRotation;
        Quaternion rightToeAnchorRotation;
        Quaternion leftAnchorRotation;
        Quaternion rightAnchorRotation;
        float groundY;
        bool leftLocked;
        bool rightLocked;
        bool initialized;

        public bool Active => active;
        public int LockedFrameCount { get; private set; }
        public int SupportSwitchCount { get; private set; }
        public float MaxSupportDrift { get; private set; }
        public float MaxResidualDrift { get; private set; }

        public BakeFootLockIk(Animator animator, bool requested)
        {
            model = animator != null ? animator.transform : null;
            if (!requested || animator == null || animator.avatar == null ||
                !animator.avatar.isHuman)
            {
                active = false;
                return;
            }

            leftUpperLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            leftLowerLeg = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            leftToe = animator.GetBoneTransform(HumanBodyBones.LeftToes);
            rightUpperLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            rightLowerLeg = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            rightToe = animator.GetBoneTransform(HumanBodyBones.RightToes);
            active = model != null &&
                     leftUpperLeg != null && leftLowerLeg != null && leftFoot != null &&
                     rightUpperLeg != null && rightLowerLeg != null && rightFoot != null;
        }

        public void Step(float deltaTime)
        {
            if (!active)
                return;

            var left = leftFoot.position;
            var right = rightFoot.position;
            if (!initialized)
            {
                leftPrevious = left;
                rightPrevious = right;
                groundY = Mathf.Min(left.y, right.y);
                leftLocked = false;
                rightLocked = false;
                initialized = true;
                return;
            }

            var dt = Mathf.Clamp(deltaTime, 1f / 240f, 1f / 15f);
            StepFoot(
                leftUpperLeg,
                leftLowerLeg,
                leftFoot,
                left,
                leftPrevious,
                dt,
                ref leftLocked,
                ref leftAnchor,
                ref leftAnchorRotation,
                leftToe,
                ref leftToeAnchor,
                ref leftToeAnchorRotation);
            StepFoot(
                rightUpperLeg,
                rightLowerLeg,
                rightFoot,
                right,
                rightPrevious,
                dt,
                ref rightLocked,
                ref rightAnchor,
                ref rightAnchorRotation,
                rightToe,
                ref rightToeAnchor,
                ref rightToeAnchorRotation);

            leftPrevious = leftFoot.position;
            rightPrevious = rightFoot.position;
        }

        void StepFoot(
            Transform upperLeg,
            Transform lowerLeg,
            Transform foot,
            Vector3 position,
            Vector3 previous,
            float dt,
            ref bool locked,
            ref Vector3 anchor,
            ref Quaternion anchorRotation,
            Transform toe,
            ref Vector3 toeAnchor,
            ref Quaternion toeAnchorRotation)
        {
            var height = position.y - groundY;
            var delta = position - previous;
            delta.y = 0f;
            var horizontalSpeed = delta.magnitude / Mathf.Max(dt, 0.0001f);
            var contact = height <= ContactHeight &&
                          horizontalSpeed <= ContactMaxHorizontalSpeed;

            if (!locked)
            {
                if (!contact)
                    return;
                anchor = position;
                anchor.y = groundY;
                anchorRotation = foot.rotation;
                if (toe != null)
                {
                    toeAnchor = toe.position;
                    toeAnchorRotation = toe.rotation;
                }
                locked = true;
                SupportSwitchCount++;
            }
            else
            {
                var anchorFlat = new Vector3(anchor.x, 0f, anchor.z);
                var positionFlat = new Vector3(position.x, 0f, position.z);
                if (height > ReleaseHeight ||
                    Vector3.Distance(positionFlat, anchorFlat) > ReleaseDistance)
                {
                    locked = false;
                    if (!contact)
                        return;
                    anchor = position;
                    anchor.y = groundY;
                    anchorRotation = foot.rotation;
                    if (toe != null)
                    {
                        toeAnchor = toe.position;
                        toeAnchorRotation = toe.rotation;
                    }
                    locked = true;
                    SupportSwitchCount++;
                }
            }

            var drift = anchor - position;
            var horizontalDrift = new Vector3(drift.x, 0f, drift.z).magnitude;
            MaxSupportDrift = Mathf.Max(MaxSupportDrift, horizontalDrift);
            if (horizontalDrift > ReleaseDistance * 2f)
            {
                locked = false;
                return;
            }

            SolveLeg(upperLeg, lowerLeg, foot, anchor);
            // Keep the planted sole orientation as well as its ankle
            // position. Without this, a rotating foot bone can still roll the
            // toe across the floor while the ankle remains locked.
            foot.rotation = anchorRotation;
            if (toe != null)
            {
                toe.position = toeAnchor;
                toe.rotation = toeAnchorRotation;
            }
            var residual = foot.position - anchor;
            MaxResidualDrift = Mathf.Max(
                MaxResidualDrift,
                new Vector3(residual.x, 0f, residual.z).magnitude);
            LockedFrameCount++;
        }

        static void SolveLeg(
            Transform upperLeg,
            Transform lowerLeg,
            Transform foot,
            Vector3 target)
        {
            if (upperLeg == null || lowerLeg == null || foot == null)
                return;

            var root = upperLeg.position;
            var knee = lowerLeg.position;
            var ankle = foot.position;
            var upperLength = Vector3.Distance(root, knee);
            var lowerLength = Vector3.Distance(knee, ankle);
            if (upperLength <= MinReach || lowerLength <= MinReach)
                return;

            var toTarget = target - root;
            var distance = toTarget.magnitude;
            if (distance <= MinReach)
                return;

            var axis = toTarget / distance;
            var maxDistance = Mathf.Max(MinReach, upperLength + lowerLength - MinReach);
            var minDistance = Mathf.Max(MinReach, Mathf.Abs(upperLength - lowerLength) + MinReach);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);

            var bend = Vector3.ProjectOnPlane(knee - root, axis);
            if (bend.sqrMagnitude <= MinReach * MinReach)
            {
                bend = Vector3.Cross(axis, Vector3.up);
                if (bend.sqrMagnitude <= MinReach * MinReach)
                    bend = Vector3.Cross(axis, Vector3.right);
            }
            bend.Normalize();

            var along = (upperLength * upperLength + distance * distance -
                         lowerLength * lowerLength) / (2f * distance);
            var height = Mathf.Sqrt(Mathf.Max(0f, upperLength * upperLength - along * along));
            var desiredKnee = root + axis * along + bend * height;

            var upperDelta = Quaternion.FromToRotation(knee - root, desiredKnee - root);
            upperLeg.rotation = upperDelta * upperLeg.rotation;

            var lowerToAnkle = foot.position - lowerLeg.position;
            var lowerToTarget = target - lowerLeg.position;
            if (lowerToAnkle.sqrMagnitude > MinReach * MinReach &&
                lowerToTarget.sqrMagnitude > MinReach * MinReach)
            {
                var lowerDelta = Quaternion.FromToRotation(lowerToAnkle, lowerToTarget);
                lowerLeg.rotation = lowerDelta * lowerLeg.rotation;
            }
        }
    }

    public static bool Export(
        GameObject source,
        string outputPath,
        string textureFolder,
        out string summary)
    {
        // Sync path still used by editor tooling; same caps as the coroutine path.
        string result = "FBX export failed";
        var ok = false;
        var e = ExportRoutine(source, outputPath, textureFolder, (success, s) =>
        {
            ok = success;
            result = s;
        });
        while (e.MoveNext()) { }
        summary = result;
        return ok;
    }

    /// <summary>
    /// Frame-sliced export so the UI can stay responsive during long Live bakes.
    /// </summary>
    public static IEnumerator ExportRoutine(
        GameObject source,
        string outputPath,
        string textureFolder,
        Action<bool, string> done,
        bool singleSkeleton = false)
        => ExportRoutine(source, outputPath, textureFolder, done, singleSkeleton, null);

    internal static IEnumerator ExportRoutine(
        GameObject source,
        string outputPath,
        string textureFolder,
        Action<bool, string> done,
        bool singleSkeleton,
        BlenderMaterialExport blenderMaterials,
        bool exportNeutralPose = false,
        PrismMvExport mv = null,
        Action<GameObject> prepareScene = null,
        AnimationClip sdMotion = null)
    {
        return RunRoutineSafely(
            ExportRoutineCore(source, outputPath, textureFolder, done, singleSkeleton, blenderMaterials,
                exportNeutralPose, mv, prepareScene, sdMotion),
            ex =>
            {
                Debug.LogException(ex);
                done?.Invoke(false, "FBX failed: " + ex.Message);
            });
    }

    static IEnumerator ExportRoutineCore(
        GameObject source,
        string outputPath,
        string textureFolder,
        Action<bool, string> done,
        bool singleSkeleton,
        BlenderMaterialExport blenderMaterials,
        bool exportNeutralPose,
        PrismMvExport mv,
        Action<GameObject> prepareScene,
        AnimationClip sdMotion)
    {
        var summary = "FBX export failed";
        if (source == null || string.IsNullOrEmpty(outputPath))
        {
            done?.Invoke(false, summary);
            yield break;
        }

        GameObject clone = null;
        string pendingSdFile = null;
        var neutralEyeMaterials = new List<Material>();
        SimpleSpringBonePhysics liveSpring = null;
        var liveSpringWasEnabled = false;
        var livePlayer = AnimationPlayer.Instance;
        var sdAnimation = sdMotion != null;
        var useLivePoseCapture = !sdAnimation && prepareScene == null && !exportNeutralPose && livePlayer != null &&
                                  livePlayer.CurrentClip != null &&
                                  CharacterLoader.Instance != null &&
                                  CharacterLoader.Instance.CurrentModel == source &&
                                  livePlayer.IsPreviewActive;
        try
        {
            SetExportStatus("克隆模型...", 0.09f);
            Debug.Log("[RuntimeFBX] Creating lightweight export clone (strip Magica/Spring before activate)");
            yield return null;

            // Keep the live preview's Magica teams running when possible. The
            // export path will capture those actual post-physics transforms;
            // only the clone is stripped so it cannot register a second set of
            // teams with the global Magica manager.
            if (!exportNeutralPose && !sdAnimation)
            {
                liveSpring = source.GetComponent<SimpleSpringBonePhysics>();
                liveSpringWasEnabled = liveSpring != null && liveSpring.enabled;
            }
            yield return null;

            // Stage the copy inactive so its physics components cannot activate
            // before the exporter has prepared them.
            clone = CreateLightweightExportClone(source, !useLivePoseCapture, exportNeutralPose || prepareScene != null || sdAnimation);
            if (clone == null)
            {
                done?.Invoke(false, "FBX clone failed");
                yield break;
            }
            prepareScene?.Invoke(clone);
            // The live source may already be displaced by RootAnimation when
            // Export is pressed. A clone made in that state is fine for pose
            // sampling but not as the FBX bind scene: Unity mesh bindposes were
            // authored at RootAnimation.Setup's local transform. Normalize the
            // clone before capturing its rest pose and keep that transform for
            // the later bind-authoring pass. Per-frame baked root keys are not
            // changed by this normalization.
            var bindRootLocalPosition = clone.transform.localPosition;
            var bindRootLocalRotation = clone.transform.localRotation;
            var normalizedGameRootBind = useLivePoseCapture && livePlayer != null &&
                livePlayer.TryGetGameRootAnimationStartLocalTransform(
                    source, out bindRootLocalPosition, out bindRootLocalRotation);
            if (normalizedGameRootBind)
            {
                clone.transform.localPosition = bindRootLocalPosition;
                clone.transform.localRotation = bindRootLocalRotation;
                Debug.Log($"[RuntimeFBX] Normalized FBX bind root to RootAnimation.Setup: " +
                          $"localPosition={bindRootLocalPosition}, localRotation={bindRootLocalRotation.eulerAngles}");
            }
            yield return null;
            Debug.Log($"[RuntimeFBX] Export clone ready: transforms={clone.GetComponentsInChildren<Transform>(true).Length}, " +
                      $"SMR={clone.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length}");

            AnimationBake bake = null;
            if (exportNeutralPose)
            {
                clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                ApplyMeshBindPoses(clone, true);
                RestoreNeutralHeadParts(source, clone, neutralEyeMaterials);
            }
            else if (sdAnimation)
            {
                var bakeRoutine = BakeSdMotionRoutine(clone, sdMotion, result => bake = result);
                using var sampling = bakeRoutine as IDisposable;
                while (bakeRoutine.MoveNext())
                    yield return bakeRoutine.Current;
            }
            else if (prepareScene == null)
            {
                var restPose = CapturePose(clone.GetComponentsInChildren<Transform>(true));
                var bakeDone = false;
                var bakeRoutine = BakeActiveAnimationRoutine(clone, restPose, useLivePoseCapture ? source : null, b =>
                {
                    bake = b;
                    bakeDone = true;
                }, mv);
                while (bakeRoutine.MoveNext())
                    yield return bakeRoutine.Current;
                if (!bakeDone)
                {
                    done?.Invoke(false, "FBX bake aborted");
                    yield break;
                }
                if (mv != null && bake == null)
                    throw new InvalidOperationException("MV 角色动作未完成烘焙");
            }

            // Capture the face details after the baked frame-0 pose and the
            // face-root follower have both been applied.  These are the
            // positions Unity actually displays; exporting their raw second
            // rig bind vertices is what made lashes/tongue/glasses detach in
            // Blender.  The snapshot is converted back to each final mesh
            // node's local space after the body bind pose is authored.
            if (bake != null && !sdAnimation)
                ApplyBakedFramePose(bake, 0);
            if (bake != null && Environment.GetCommandLineArgs().Contains("-prismBindAudit"))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                PrismCostumeEyeProbe.WriteMeshReference(clone, Path.Combine(Path.GetDirectoryName(outputPath), "PreviewVertices.bin"));
            }
            // Keep frame-zero child/bone pose for face snapshots and rest
            // authoring, but remove the animated root offset from the bind
            // scene. The root offset remains present in bake.tracks and is
            // written back as animation keys by WriteFbxRoutine.
            if (normalizedGameRootBind)
            {
                clone.transform.localPosition = bindRootLocalPosition;
                clone.transform.localRotation = bindRootLocalRotation;
            }
            if (prepareScene == null && !exportNeutralPose && !sdAnimation)
                ApplyExportFaceRigFollowers(clone);
            // SD already has one aligned hierarchy. The ordinary-character
            // dual-rig conversion intentionally strips facial skin clusters;
            // it must not run on the original SD rig.
            var faceGeometry = singleSkeleton ? null : CaptureFaceGeometrySnapshots(clone);

            // FBX importers expect source vertices in the mesh's bind space.
            // Keep the sampled animation data, but author nodes and clusters
            // from one consistent bind pose.
            if (prepareScene == null && !exportNeutralPose)
                ApplyMeshBindPoses(clone, true);
            if (prepareScene == null && !exportNeutralPose && bake == null)
            {
                // There is no animation bake to re-apply the dual-Head face
                // glue. ApplyMeshBindPoses can move the body Head and the
                // local facial bones independently, so the static export must
                // explicitly restore the authored face-rig-to-body-Head
                // offset before the FBX nodes and mesh control points are
                // written. Animated exports already capture this in every
                // sampled frame and must not be re-glued here.
                var staticFaceFollowers = ApplyExportFaceRigFollowers(clone);
                Debug.Log($"[RuntimeFBX] Static bind pose face glue applied: followers={staticFaceFollowers}");
            }
            // The live viewer world-glues the face rig to body Head each frame,
            // and the per-frame bake already captured that glued pose as the
            // rig-root's local animation track. Do NOT re-run the follower here
            // to author the FBX rest: a static rest glue makes the bone bind
            // written to clusters disagree with the authored bind-space vertices,
            // and Blender's skin math double-transforms the face off the head.
            SetExportStatus("对齐 bind pose...", 0.90f);
            yield return null;
            Debug.Log("[RuntimeFBX] Applied authored mesh bind pose as FBX rest; " +
                      "face glue honored only by the per-frame baked rig-root track");
            SetExportStatus("写入 FBX...", 0.92f);
            yield return null;

            var outputDirectory = Path.GetDirectoryName(outputPath) ?? ".";
            Directory.CreateDirectory(outputDirectory);
            if (sdAnimation)
                pendingSdFile = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.fbx");
            var writePath = pendingSdFile ?? outputPath;
            if (File.Exists(writePath))
                File.Delete(writePath);

            var writeOk = false;
            var write = WriteFbxRoutine(clone, writePath, textureFolder, bake,
                faceGeometry,
                ok => writeOk = ok, blenderMaterials, preserveFaceSkin: exportNeutralPose || sdAnimation,
                requireStageMeshes: prepareScene != null);
            while (write.MoveNext())
                yield return write.Current;

            if (!writeOk)
            {
                done?.Invoke(false, "FBX write failed");
                yield break;
            }

            var info = new FileInfo(writePath);
            if (!info.Exists || info.Length < 1024)
            {
                Debug.LogWarning("[RuntimeFBX] SDK reported success but output is missing/empty");
                done?.Invoke(false, "FBX output missing/empty");
                yield break;
            }

            var bytes = info.Length;
            if (pendingSdFile != null)
            {
                if (File.Exists(outputPath)) File.Replace(pendingSdFile, outputPath, null);
                else File.Move(pendingSdFile, outputPath);
                pendingSdFile = null;
            }
            var meshCount = clone.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Count(IsExportable);
            if (bake != null)
            {
                summary = $"FBX OK | {bake.name} {bake.fps:0}fps {bake.length:0.#}s | " +
                          $"Magica {bake.magicaClothCount} / fallback physics {bake.fallbackPhysicsSegmentCount} | " +
                          $"animated bones {bake.animatedTransformCount}";
            }
            else
            {
                summary = $"FBX OK | skeleton + {meshCount} skinned meshes | " +
                          (exportNeutralPose ? "static T-Pose at origin" : "no active animation");
            }
            Debug.Log($"[RuntimeFBX] {summary}; bytes={bytes}");
            done?.Invoke(true, summary);
        }
        finally
        {
            if (liveSpring != null)
                liveSpring.enabled = liveSpringWasEnabled;
            if (clone != null)
                Object.Destroy(clone);
            foreach (var material in neutralEyeMaterials)
                Object.Destroy(material);
            if (pendingSdFile != null && File.Exists(pendingSdFile))
                File.Delete(pendingSdFile);
        }
    }

    /// <summary>
    /// Drives a yielding routine while keeping exception handling outside the
    /// iterator's yield blocks (C# forbids yield inside try/catch).
    /// </summary>
    static IEnumerator RunRoutineSafely(IEnumerator routine, Action<Exception> failed)
    {
        using var lifetime = routine as IDisposable;
        while (true)
        {
            bool moved;
            object current = null;
            try
            {
                moved = routine != null && routine.MoveNext();
                if (moved)
                    current = routine.Current;
            }
            catch (Exception ex)
            {
                failed?.Invoke(ex);
                yield break;
            }

            if (!moved)
                yield break;

            yield return current;
        }
    }

    static void SetExportStatus(string status, float overall01 = -1f)
    {
        if (overall01 >= 0f)
            FbxExporter.ReportProgress(status, overall01);
        else
            FbxExporter.SetStatus(status);
    }

    /// <summary>
    /// Clone without waking MagicaCloth jobs. Instantiating an active
    /// character clone re-runs Magica build and SpringPhysics.Rebuild on the main
    /// thread and freezes the Player before any bake progress appears.
    /// </summary>
    static GameObject CreateLightweightExportClone(GameObject source, bool keepRuntimePhysics, bool exportNeutralPose)
    {
        if (source == null)
            return null;

        // Toggling the live object reinitializes FaceAnimation at its current
        // blend-shape weights. A closed eyelid then becomes the new baseline.
        var staging = new GameObject("FBX export staging");
        staging.hideFlags = HideFlags.HideAndDontSave;
        staging.SetActive(false);
        GameObject clone = null;
        try
        {
            clone = Object.Instantiate(source, staging.transform, true);
            clone.SetActive(false);
            clone.name = source.name;
            clone.transform.SetParent(null, true);
            clone.hideFlags = HideFlags.DontSave;
            // The preview controller binds through CharacterLoader and must
            // only run on the live model whose facial weights we sample.
            foreach (var facial in clone.GetComponentsInChildren<PrismFacialController>(true))
                facial.enabled = false;
            var spring = clone.GetComponent<SimpleSpringBonePhysics>();
            if (spring != null)
                spring.enabled = false;

            if (exportNeutralPose)
            {
                foreach (var animator in clone.GetComponentsInChildren<Animator>(true))
                    animator.enabled = false;
                foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
                    renderer.forceRenderingOff = true;
                StripHeavyExportComponents(clone);
                clone.SetActive(true);
                return clone;
            }

            // Build the spring segment table while the clone is still inactive.
            // This is a pure data pass — no Magica jobs, no collider rebuild, no
            // physics simulation — and it gives us the bone/child pairs needed
            // for the per-frame SimulateStep pass during bake. Skipping this
            // would leave head/skirt/accessory bones frozen at rest, which
            // looks like "穿模" when read back from the exported FBX.
            var exportPhysicsSegments = spring != null
                ? spring.RebuildForAnimationBake()
                : 0;

            // Keep the authored Magica cloth graph when physics baking is
            // enabled. Unity preview uses those prebuilt teams for hair/skirt;
            // stripping them here makes the export fundamentally different and
            // forces every segment through the approximate spring solver.
            // Non-physics exports still take the old lightweight path.
            var keepMagica = keepRuntimePhysics && FbxExporter.BakePhysics &&
                             MagicaClothRuntimeActivator.EnableGameActivation;
            var stripped = 0;
            var neutralized = 0;
            if (keepMagica)
            {
                neutralized = MagicaClothRuntimeActivator.NeutralizeAutoBuild(clone);
                stripped = StripMagicaActivationHelpers(clone);
            }
            else
            {
                stripped = StripHeavyExportComponents(clone);
            }
            clone.SetActive(true);

            // Refresh bind pose AFTER activation: cloned bones may still hold
            // the live character's last physics pose. RefreshAnimationBakeBindPose
            // is a cheap per-segment local-rotation/position assignment — no
            // simulation pass, no freeze.
            var refreshedPhysicsSegments = spring != null
                ? spring.RefreshAnimationBakeBindPose()
                : 0;
            var magicaResult = new MagicaClothRuntimeActivator.Result();
            if (keepMagica)
            {
                var cloths = clone.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true);
                try
                {
                    magicaResult = MagicaClothRuntimeActivator.ActivateImmediate(clone, cloths, false);
                }
                catch (Exception ex)
                {
                    // A malformed/non-prebuilt cloth must not abort the whole
                    // FBX export. Bake those chains through the same fallback
                    // path used by the viewer when Magica rejects a team.
                    Debug.LogWarning("[RuntimeFBX] Magica clone activation failed; using fallback for rejected teams: " + ex.Message);
                    foreach (var cloth in cloths)
                        if (cloth != null)
                            try { cloth.enabled = false; } catch { /* ignore */ }
                }

            }
            Debug.Log($"[RuntimeFBX] Export clone physics setup: keepMagica={keepMagica}, " +
                      $"neutralized={neutralized}, strippedHelpers={stripped}, " +
                      $"exportPhysicsSegments={exportPhysicsSegments}, " +
                      $"refreshedPhysicsSegments={refreshedPhysicsSegments}, " +
                      $"magica={magicaResult}");

            Debug.Log("[RuntimeFBX] Preserving activated runtime skeleton; frame-0 pose will be authored after bake");
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
            if (clone != null)
                Object.Destroy(clone);
            clone = null;
        }
        finally
        {
            Object.Destroy(staging);
        }

        return clone;
    }

    static void RestoreNeutralHeadParts(GameObject source, GameObject clone, List<Material> materialsToRelease)
    {
        var faceFollowers = source.GetComponentsInChildren<PrismFaceRigFollower>(true);
        var hairFollowers = source.GetComponentsInChildren<PrismHairRigFollower>(true);
        if (faceFollowers.Length != 0 || hairFollowers.Length != 0)
        {
            // Unity clones the hierarchy in sibling order. Match by identity
            // within each parent because the rig has two bones named Head.
            var cloneTransforms = new Dictionary<Transform, Transform>();
            var pending = new Stack<(Transform original, Transform copy)>();
            pending.Push((source.transform, clone.transform));
            while (pending.Count != 0)
            {
                var (original, copy) = pending.Pop();
                cloneTransforms.Add(original, copy);
                for (var i = 0; i < original.childCount; i++)
                    pending.Push((original.GetChild(i), copy.GetChild(i)));
            }
            foreach (var follower in faceFollowers)
                follower.ApplyRestToExport(cloneTransforms);
            foreach (var follower in hairFollowers)
                follower.AttachExportAnchors(cloneTransforms);
        }

        var facial = source.GetComponent<PrismFacialController>();
        if (facial != null)
            facial.CopyRestEyeMaterialsTo(clone, materialsToRelease);
    }

    static int StripHeavyExportComponents(GameObject clone)
    {
        if (clone == null)
            return 0;

        var removed = 0;

        void Kill(Object component)
        {
            if (component == null) return;
            try
            {
                Object.DestroyImmediate(component);
                removed++;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuntimeFBX] Failed to strip {component.GetType().Name}: {ex.Message}");
                if (component is Behaviour behaviour)
                    behaviour.enabled = false;
            }
        }

        // Remove dependants before their required Magica components. Reversing
        // this order leaves colliders/controllers alive and can wake jobs when
        // the export clone is activated.
        foreach (var c in clone.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraintRuntime>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.SkirtConstraint.SkirtConstraint>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.AMagicaBodyParamColliderController>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.MagicaClothController>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<PRISM.Module.CustomMagicaCloth.MagicaClothGroup>(true))
            Kill(c);

        // MagicaCloth2 runtime systems
        foreach (var c in clone.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<MagicaCloth2.MagicaSphereCollider>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<MagicaCloth2.MagicaCapsuleCollider>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<MagicaCloth2.MagicaPlaneCollider>(true))
            Kill(c);

        // Activation/cache components can restart Magica after the clone is enabled.
        foreach (var c in clone.GetComponentsInChildren<MagicaActivationRunner>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<MagicaManagedBoneCache>(true))
            Kill(c);

        return removed;
    }

    // Remove only viewer-side activation/cache helpers. The Magica cloth,
    // collider and controller components themselves must remain on a physics
    // export clone so ActivateImmediate can reuse the game's prebuilt teams.
    static int StripMagicaActivationHelpers(GameObject clone)
    {
        if (clone == null)
            return 0;

        var removed = 0;
        void Kill(Object component)
        {
            if (component == null) return;
            try
            {
                Object.DestroyImmediate(component);
                removed++;
            }
            catch
            {
                if (component is Behaviour behaviour)
                    behaviour.enabled = false;
            }
        }

        foreach (var c in clone.GetComponentsInChildren<MagicaActivationRunner>(true))
            Kill(c);
        foreach (var c in clone.GetComponentsInChildren<MagicaManagedBoneCache>(true))
            Kill(c);
        return removed;
    }

    static void ReportBakeProgress(int frame, int frameCount, float time, float bakeLength, float eta)
    {
        // Bake owns ~10%..90% of the overall bar.
        var t = frameCount > 0 ? (float)frame / frameCount : 1f;
        var overall = 0.10f + 0.80f * Mathf.Clamp01(t);
        FbxExporter.ReportProgress(
            $"烘焙 {time:0.0}/{bakeLength:0.0}s",
            overall,
            frame,
            frameCount,
            eta);
    }

    static Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>> CapturePose(
        IEnumerable<Transform> transforms)
    {
        var result = new Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>>();
        foreach (var t in transforms)
        {
            if (t == null) continue;
            result[t] = Tuple.Create(t.localPosition, t.localRotation, t.localScale);
        }
        return result;
    }

    static string RelativeTransformPath(Transform root, Transform target)
    {
        if (root == null || target == null)
            return string.Empty;
        var names = new List<string>();
        var reachedRoot = target == root;
        for (var t = target; t != null && t != root; t = t.parent)
        {
            names.Add(t.name);
            if (t.parent == root)
                reachedRoot = true;
        }
        if (!reachedRoot)
            return string.Empty;
        names.Reverse();
        return string.Join("/", names);
    }

    static Dictionary<Transform, Transform> BuildLiveTrackMap(
        GameObject clone,
        GameObject liveSource,
        IEnumerable<Transform> cloneTransforms)
    {
        var result = new Dictionary<Transform, Transform>();
        if (clone == null || liveSource == null || cloneTransforms == null)
            return result;

        foreach (var cloneTransform in cloneTransforms)
        {
            if (cloneTransform == null) continue;
            var path = RelativeTransformPath(clone.transform, cloneTransform);
            Transform liveTransform = string.IsNullOrEmpty(path)
                ? liveSource.transform
                : liveSource.transform.Find(path);
            if (liveTransform != null)
                result[cloneTransform] = liveTransform;
        }
        return result;
    }

    static Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer> BuildLiveBlendShapeMap(
        GameObject clone,
        GameObject liveSource,
        IEnumerable<SkinnedMeshRenderer> cloneRenderers,
        bool faceOnly = true)
    {
        var result = new Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer>();
        if (clone == null || cloneRenderers == null)
            return result;

        foreach (var cloneRenderer in cloneRenderers)
        {
            if (cloneRenderer == null || cloneRenderer.sharedMesh == null ||
                cloneRenderer.sharedMesh.blendShapeCount <= 0 ||
                (faceOnly && !IsFaceCloseRenderer(cloneRenderer) &&
                 !IsFaceDetailRenderer(cloneRenderer)))
                continue;

            var sourceRenderer = cloneRenderer;
            if (liveSource != null)
            {
                var path = RelativeTransformPath(clone.transform, cloneRenderer.transform);
                var sourceTransform = string.IsNullOrEmpty(path)
                    ? liveSource.transform
                    : liveSource.transform.Find(path);
                sourceRenderer = sourceTransform != null
                    ? sourceTransform.GetComponent<SkinnedMeshRenderer>()
                    : null;
            }
            if (sourceRenderer != null && sourceRenderer.sharedMesh != null &&
                sourceRenderer.sharedMesh.blendShapeCount == cloneRenderer.sharedMesh.blendShapeCount)
                result[cloneRenderer] = sourceRenderer;
        }
        return result;
    }

    static void InitializeBlendShapeTracks(
        AnimationBake bake,
        Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer> sources,
        int frameCount)
    {
        if (bake == null || sources == null)
            return;
        foreach (var pair in sources)
        {
            var renderer = pair.Key;
            if (renderer == null || renderer.sharedMesh == null ||
                renderer.sharedMesh.blendShapeCount <= 0)
                continue;
            var shapes = new float[renderer.sharedMesh.blendShapeCount][];
            for (var shape = 0; shape < shapes.Length; shape++)
                shapes[shape] = new float[frameCount + 1];
            bake.blendShapeTracks[renderer] = shapes;
        }
    }

    static int CopyLiveTrackPose(
        Dictionary<Transform, Transform> liveTrackMap,
        Dictionary<Transform, TransformSamples> tracks)
    {
        if (liveTrackMap == null || tracks == null)
            return 0;
        var copied = 0;
        foreach (var pair in liveTrackMap)
        {
            var cloneTransform = pair.Key;
            var liveTransform = pair.Value;
            if (cloneTransform == null || liveTransform == null ||
                !tracks.ContainsKey(cloneTransform))
                continue;
            cloneTransform.localPosition = liveTransform.localPosition;
            cloneTransform.localRotation = liveTransform.localRotation;
            cloneTransform.localScale = liveTransform.localScale;
            copied++;
        }
        return copied;
    }

    static void RestorePose(Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>> pose)
    {
        if (pose == null) return;
        foreach (var pair in pose)
        {
            if (pair.Key == null) continue;
            pair.Key.localPosition = pair.Value.Item1;
            pair.Key.localRotation = pair.Value.Item2;
            pair.Key.localScale = pair.Value.Item3;
        }
    }

    static void ApplyBakedFramePose(AnimationBake bake, int frame)
    {
        if (bake == null || bake.tracks == null)
            return;
        foreach (var track in bake.tracks.Values)
        {
            var t = track != null ? track.transform : null;
            if (t == null || track.positions == null || track.positions.Length == 0)
                continue;
            var i = Mathf.Clamp(frame, 0, track.positions.Length - 1);
            t.localPosition = track.positions[i];
            t.localRotation = track.rotations[i];
            t.localScale = track.scales[i];
        }
    }

    /// <summary>
    /// Force skinned bones to the mesh bind pose before authoring FBX nodes/skin.
    /// Unity bindposes[i] = bone.worldToLocal * mesh.localToWorld at bind time.
    /// Local TRS of a bone = parentBind * inv(bindPose) (same as official FBX exporter).
    /// </summary>
    static void ApplyMeshBindPoses(GameObject root, bool includeInactive = false)
    {
        if (root == null) return;
        var applied = 0;
        var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(smr =>
                smr != null &&
                smr.sharedMesh != null &&
                smr.sharedMesh.vertexCount > 0 &&
                smr.enabled &&
                (includeInactive || smr.gameObject.activeInHierarchy))
            // Prefer the largest authored skinned mesh as the canonical bind
            // source. Small accessory/head renderers can carry local bind
            // offsets that are valid for that mesh but not for the shared
            // character skeleton.
            .OrderByDescending(s => s.sharedMesh != null ? s.sharedMesh.vertexCount : 0)
            .ThenByDescending(s => s.bones != null ? s.bones.Length : 0)
            .ToList();

        // A character has many renderers, but all of them share one skeleton.
        // Applying each renderer's bind poses in sequence overwrites the same
        // bones repeatedly (hair/head meshes often carry a different mesh
        // transform), leaving the final FBX with a mismatched rest skeleton.
        // Capture one authored world-bind matrix per bone before changing any
        // transforms, then solve every local matrix exactly once.
        var sources = new Dictionary<Transform, BindPoseSource>();
        var originalWorld = new Dictionary<Transform, Matrix4x4>();
        foreach (var smr in renderers)
        {
            var mesh = smr.sharedMesh;
            var bones = smr.bones;
            var bindPoses = mesh != null ? mesh.bindposes : null;
            if (bones == null || bindPoses == null || bindPoses.Length != bones.Length)
                continue;
            var meshWorld = smr.transform.localToWorldMatrix;
            for (var i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                if (bone == null) continue;
                if (!sources.ContainsKey(bone))
                {
                    sources.Add(bone, new BindPoseSource
                    {
                        worldBind = meshWorld * bindPoses[i].inverse,
                        depth = GetTransformDepth(bone)
                    });
                }
                for (var p = bone; p != null && !originalWorld.ContainsKey(p); p = p.parent)
                    originalWorld[p] = p.localToWorldMatrix;
            }
        }

        foreach (var bone in sources.Keys.OrderBy(t => sources[t].depth).ToList())
        {
            if (bone == null) continue;
            // Facial bones use the head prefab's own rolled coordinate frame.
            // Re-solving them from the body mesh bind poses collapses EYE_L /
            // EYE_R and can make the static face look like a sideways mask.
            // The face rig follower already keeps this local hierarchy glued
            // to the body Head, so preserve its authored rest transforms.
            if (IsUnderFaceRig(bone))
                continue;
            var parentWorld = Matrix4x4.identity;
            if (bone.parent != null)
            {
                if (sources.TryGetValue(bone.parent, out var parentSource))
                    parentWorld = parentSource.worldBind;
                else if (!originalWorld.TryGetValue(bone.parent, out parentWorld))
                    parentWorld = bone.parent.localToWorldMatrix;
            }

            var local = parentWorld.inverse * sources[bone].worldBind;
            if (TryDecomposeLocalMatrix(local, out var pos, out var rot, out var scale))
            {
                bone.localPosition = pos;
                bone.localRotation = rot;
                bone.localScale = scale;
                applied++;
            }
        }

        Debug.Log($"[RuntimeFBX] Applied one consistent mesh bind pose to {applied} bone transforms");
        return;

        /*
         * The old per-renderer implementation is intentionally kept out of
         * the execution path. It applied a different mesh's bind matrix to
         * the same Transform repeatedly and is what caused static-frame skin
         * explosions in Blender.
         */
        /*
        foreach (var smr in renderers)
        {
            var mesh = smr.sharedMesh;
            var bones = smr.bones;
            var bindPoses = mesh != null ? mesh.bindposes : null;
            if (bones == null || bindPoses == null || bindPoses.Length != bones.Length)
            {
                Debug.LogWarning(
                    $"[RuntimeFBX] No usable bindposes on {smr.name}/{mesh?.name}; " +
                    "skin may explode in Blender if pose != bind.");
                continue;
            }

            var boneIndex = new Dictionary<Transform, int>();
            for (var i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null)
                    boneIndex[bones[i]] = i;
            }

            // Parent-first so local matrices compose correctly.
            var ordered = boneIndex.Keys
                .OrderBy(t =>
                {
                    var depth = 0;
                    for (var p = t; p != null; p = p.parent) depth++;
                    return depth;
                })
                .ToList();

            var bindCache = new Dictionary<Transform, Matrix4x4>();
            foreach (var bone in ordered)
            {
                if (!boneIndex.TryGetValue(bone, out var index)) continue;
                var bindPose = bindPoses[index];
                bindCache[bone] = bindPose;

                Matrix4x4 parentBind;
                if (bone.parent != null && bindCache.TryGetValue(bone.parent, out parentBind))
                {
                    // Already have parent bone bind.
                }
                else if (bone.parent != null)
                {
                    // Parent is not a skinned bone: treat current parent as bind frame
                    // (same fallback as Unity ModelExporter.GetBindPose).
                    parentBind = bone.parent.worldToLocalMatrix * smr.transform.localToWorldMatrix;
                }
                else
                {
                    parentBind = Matrix4x4.identity;
                }

                var local = parentBind * bindPose.inverse;
                if (TryDecomposeLocalMatrix(local, out var pos, out var rot, out var scale))
                {
                    bone.localPosition = pos;
                    bone.localRotation = rot;
                    bone.localScale = scale;
                    applied++;
                }
            }
        }

        Debug.Log($"[RuntimeFBX] Applied mesh bind pose to {applied} bone transforms before FBX write");
        */
    }

    static int GetTransformDepth(Transform transform)
    {
        var depth = 0;
        for (var t = transform; t != null; t = t.parent)
            depth++;
        return depth;
    }

    static bool TryDecomposeLocalMatrix(
        Matrix4x4 local,
        out Vector3 position,
        out Quaternion rotation,
        out Vector3 scale)
    {
        position = new Vector3(local.m03, local.m13, local.m23);
        var col0 = new Vector3(local.m00, local.m10, local.m20);
        var col1 = new Vector3(local.m01, local.m11, local.m21);
        var col2 = new Vector3(local.m02, local.m12, local.m22);
        scale = new Vector3(col0.magnitude, col1.magnitude, col2.magnitude);

        // Mirror / zero scale guard (matches FBX exporter 1e-12 convention).
        if (scale.x < 1e-12f) scale.x = 1e-12f;
        if (scale.y < 1e-12f) scale.y = 1e-12f;
        if (scale.z < 1e-12f) scale.z = 1e-12f;

        col0 /= scale.x;
        col1 /= scale.y;
        col2 /= scale.z;

        // Detect reflection.
        if (Vector3.Dot(Vector3.Cross(col0, col1), col2) < 0f)
        {
            scale.x = -scale.x;
            col0 = -col0;
        }

        var rotMatrix = Matrix4x4.identity;
        rotMatrix.SetColumn(0, new Vector4(col0.x, col0.y, col0.z, 0f));
        rotMatrix.SetColumn(1, new Vector4(col1.x, col1.y, col1.z, 0f));
        rotMatrix.SetColumn(2, new Vector4(col2.x, col2.y, col2.z, 0f));
        rotation = rotMatrix.rotation;
        return !(float.IsNaN(position.x) || float.IsNaN(rotation.x) || float.IsNaN(scale.x));
    }

    static (bool full, float length, float fps) GetBakeTiming(AnimationClip clip, PrismMvExport mv)
    {
        // Full clip by default; quick mode only when user opts out in Settings.
        var full = mv != null || FbxExporter.BakeFullAnimation;
        var bakeLength = mv != null ? (float)mv.Duration : full
            ? clip.length
            : Mathf.Min(clip.length, FbxExporter.QuickBakeSeconds);
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("-prismBindAudit"))
            bakeLength = Mathf.Min(bakeLength, args.Contains("-prismBrowProbe") ? 9f : .5f);

        // Prefer user BakeFps for long / full exports; short clips can use clip rate.
        var userFps = FbxExporter.BakeFps;
        float fps;
        if (full || bakeLength > LongClipSeconds)
            fps = Mathf.Clamp(userFps, 10f, 60f);
        else
            fps = Mathf.Clamp(clip.frameRate > 0f ? clip.frameRate : ShortClipFps, 1f, ShortClipFps);

        return (full, bakeLength, fps);
    }

    static AnimationBake CreateAnimationBake(string clipName, float length, float fps, int frameCount,
        IEnumerable<Transform> trackTransforms, Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>> originalPose)
    {
        var bake = new AnimationBake
        {
            name = SafeName(clipName),
            fps = fps,
            length = length,
            times = new float[frameCount + 1]
        };

        // Only sample skinned bones (+ ancestors). Capturing every Transform
        // multiplies work by empty helpers/decor and balloons memory.
        foreach (var t in trackTransforms)
        {
            if (t == null || !originalPose.TryGetValue(t, out var rest)) continue;
            bake.tracks[t] = new TransformSamples
            {
                transform = t,
                restPosition = rest.Item1,
                restRotation = rest.Item2,
                restScale = rest.Item3,
                positions = new Vector3[frameCount + 1],
                rotations = new Quaternion[frameCount + 1],
                scales = new Vector3[frameCount + 1]
            };
        }
        return bake;
    }

    static IEnumerator BakeSdMotionRoutine(GameObject clone, AnimationClip clip, Action<AnimationBake> done)
    {
        var animator = clone.GetComponentsInChildren<Animator>(true).SingleOrDefault(PrismSdPreview.UsesSdAvatar);
        if (animator == null || !clip.humanMotion || clip.length <= 0f)
            throw new InvalidOperationException("SD 动作烘焙需要有效的 SD Avatar 和动作片段。");

        animator.enabled = true;
        animator.runtimeAnimatorController = null;
        animator.fireEvents = false;
        animator.Rebind();
        animator.Update(0f);
        var rest = CapturePose(clone.GetComponentsInChildren<Transform>(true));
        var (_, length, fps) = GetBakeTiming(clip, null);
        var frameCount = Mathf.Max(1, Mathf.CeilToInt(length * fps));
        var bake = CreateAnimationBake(clip.name, length, fps, frameCount, CollectBakeTransforms(clone, animator), rest);
        if (bake.tracks.Count == 0)
            throw new InvalidOperationException("SD 模型没有可烘焙的骨骼。");

        var shapes = BuildLiveBlendShapeMap(clone, null, clone.GetComponentsInChildren<SkinnedMeshRenderer>(true), faceOnly: false);
        InitializeBlendShapeTracks(bake, shapes, frameCount);
        var graph = PrismSdPreview.CreateMotionGraph(animator, clip, out var playable);
        try
        {
            var started = Time.realtimeSinceStartup;
            for (var frame = 0; frame <= frameCount; frame++)
            {
                var time = Mathf.Min(frame / fps, length);
                bake.times[frame] = time;
                playable.SetTime(time);
                graph.Evaluate(0f);
                CaptureFrame(bake, frame, shapes);
                var eta = frame > 0 ? (Time.realtimeSinceStartup - started) / frame * (frameCount - frame) : 0f;
                ReportBakeProgress(frame, frameCount, time, length, eta);
                yield return null;
            }
            CountAnimatedTransforms(bake);
            Debug.Log($"[RuntimeFBX] SD baked {clip.name}: {frameCount + 1} samples, {fps:0.##} fps, " +
                      $"{length:0.###}s, {bake.animatedTransformCount} animated transforms");
            done(bake);
        }
        finally
        {
            graph.Destroy();
            animator.Rebind();
            animator.Update(0f);
            animator.enabled = false;
            RestorePose(rest);
        }
    }

    static IEnumerator BakeActiveAnimationRoutine(
        GameObject clone,
        Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>> originalPose,
        GameObject liveSource,
        Action<AnimationBake> done,
        PrismMvExport mv)
    {
        var clip = AnimationPlayer.Instance != null ? AnimationPlayer.Instance.CurrentClip : null;
        if (clip == null || clip.length <= 0f)
        {
            Debug.Log("[RuntimeFBX] No active animation; exporting skeleton without animation curves");
            done?.Invoke(null);
            yield break;
        }

        var animator = clone.GetComponent<Animator>();
        if (animator == null || animator.avatar == null || !animator.avatar.isValid)
        {
            Debug.LogWarning($"[RuntimeFBX] Cannot bake '{clip.name}': no valid Animator Avatar");
            done?.Invoke(null);
            yield break;
        }

        var (full, bakeLength, fps) = GetBakeTiming(clip, mv);
        var frameCount = Mathf.Max(1, Mathf.CeilToInt(bakeLength * fps + 0.0001f));
        var bake = CreateAnimationBake(clip.name, bakeLength, fps, frameCount, CollectBakeTransforms(clone), originalPose);

        if (bake.tracks.Count == 0)
        {
            Debug.LogWarning("[RuntimeFBX] No bone tracks to bake");
            done?.Invoke(null);
            yield break;
        }

        var livePlayer = AnimationPlayer.Instance;
        var liveCapture = liveSource != null &&
                          livePlayer != null &&
                          livePlayer.CurrentClip == clip &&
                          CharacterLoader.Instance != null &&
                          CharacterLoader.Instance.CurrentModel == liveSource;
        var liveTrackMap = liveCapture
            ? BuildLiveTrackMap(clone, liveSource, bake.tracks.Keys)
            : new Dictionary<Transform, Transform>();
        var blendShapeSources = BuildLiveBlendShapeMap(
            clone,
            liveCapture ? liveSource : null,
            clone.GetComponentsInChildren<SkinnedMeshRenderer>(true));
        InitializeBlendShapeTracks(bake, blendShapeSources, frameCount);
        var liveManagedBones = liveCapture
            ? MagicaClothRuntimeActivator.CollectManagedBones(liveSource)
            : new HashSet<Transform>();
        var externalCaptureStarted = false;
        var liveRealtimeCapture = false;
        var liveSimulationStepsPerOutput = 1;
        Debug.Log($"[RuntimeFBX] Pose source={(liveCapture ? "LIVE post-LateUpdate" : "clone evaluator")}, " +
                  $"mappedLiveTracks={liveTrackMap.Count}/{bake.tracks.Count}");

        var spring = clone.GetComponent<SimpleSpringBonePhysics>();
        // PRISM.RootAnimation stores and writes the character root in local
        // space, so detached export clones must be sampled in the same space.
        var rootStartPosition = clone.transform.localPosition;
        var rootStartRotation = clone.transform.localRotation;
        var hips = animator.avatar.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        var leftFoot = animator.avatar.isHuman ? animator.GetBoneTransform(HumanBodyBones.LeftFoot) : null;
        var rightFoot = animator.avatar.isHuman ? animator.GetBoneTransform(HumanBodyBones.RightFoot) : null;
        var magicaAutoUpdate = false;
        var previousCaptureFramerate = Time.captureFramerate;
        var previousFixedDeltaTime = Time.fixedDeltaTime;
        var previousTargetFrameRate = Application.targetFrameRate;
        var previousRunInBackground = Application.runInBackground;
        var originalRuntimeController = animator.runtimeAnimatorController;
        Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>> lockedRoot = null;
        var graph = default(PlayableGraph);
        var playable = default(AnimationClipPlayable);
        var directSampleFallback = false;
        // Magica normally advances from Unity's PlayerLoop.  A bake coroutine
        // that yields once per sample can otherwise race that loop: the clone
        // may be stepped before its new animation pose is applied, or the
        // same cloth may be stepped twice.  Save the delegates and drive the
        // exact same callbacks once per sampled frame while the bake owns the
        // clone.  They are restored in finally, including on exceptions.
        var manualMagicaLoop = false;
        MagicaCloth2.MagicaManager.UpdateMethod savedAfterEarlyUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedAfterFixedUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedFirstPreUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedAfterUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedDefaultUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedBeforeLateUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedAfterLateUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedLastAfterLateUpdate = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedAfterDelayed = null;
        MagicaCloth2.MagicaManager.UpdateMethod savedAfterRendering = null;

        try
        {
            animator.enabled = true;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
            // The clone's Magica teams were activated before entering the bake.
            // Rebind() here resets the Animator's bone handles while the cloth
            // solver still owns its prebuilt particles, leaving skirt chains at
            // an almost rigid 2-3 degree offset.  Keep the activated skeleton
            // state and let the playable overwrite the body pose below.
            var preserveActivatedPhysicsState = FbxExporter.BakePhysics &&
                MagicaClothRuntimeActivator.EnableGameActivation;
            if (!preserveActivatedPhysicsState)
                animator.Rebind();
            animator.Update(0f);
            // The cloned prefab may carry a default AnimatorController. Its
            // normal Update runs between our yielded bake frames and resets
            // the manually evaluated playable back to the controller's T-pose.
            // Preview uses the playable as the sole pose authority, so mirror
            // that here and restore the reference during cleanup.
            animator.runtimeAnimatorController = null;

            lockedRoot = new Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>>();
            if (hips != null)
            {
                for (var t = hips.parent; t != null; t = t.parent)
                {
                    lockedRoot[t] = Tuple.Create(t.localPosition, t.localRotation, t.localScale);
                    if (t == clone.transform) break;
                }
            }

            // Keep valid prebuilt Magica teams alive on the export clone. The
            // game preview advances these teams from MagicaManager's player
            // loop; disabling them here was the reason hair/skirt fell back to
            // a visibly different spring approximation.
            var magicaCloths = clone.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true);
            var magicaValidCount = 0;
            foreach (var cloth in magicaCloths)
            {
                if (cloth == null) continue;
                // The export clone is not rendered by the viewer camera.  The
                // authored AnimatorLinkage/Distance culling would therefore
                // mark its teams invisible and leave hair/skirt bones at rest
                // even though IsValid() succeeds.  Preview drives these teams
                // while the character is visible, so force the same solver to
                // run for every sampled export frame.
                try
                {
                    var culling = cloth.SerializeData?.cullingSettings;
                    if (culling != null)
                    {
                        culling.cameraCullingMode = MagicaCloth2.CullingSettings.CameraCullingMode.Off;
                        culling.distanceCullingLength.use = false;
                        cloth.SetParameterChange();
                    }
                }
                catch { /* keep cloth validation resilient */ }
                var valid = false;
                try { valid = cloth.enabled && cloth.IsValid(); }
                catch { valid = false; }
                if (valid)
                    magicaValidCount++;
                else if (FbxExporter.BakePhysics)
                {
                    // Failed/non-PreBuild teams are explicitly handed to the
                    // fallback solver; do not let a late AutoBuild wake them.
                    try { cloth.enabled = false; } catch { /* ignore */ }
                }
            }

            var magicaManagedBones = magicaValidCount > 0
                ? MagicaClothRuntimeActivator.CollectManagedBones(clone)
                : new HashSet<Transform>();
            magicaAutoUpdate = FbxExporter.BakePhysics &&
                               magicaValidCount > 0 &&
                               MagicaCloth2.MagicaManager.IsPlaying();

            if (magicaAutoUpdate)
            {
                // Start every export from the cloth component's authored
                // initial state.  The clone is instantiated from the live
                // character, so its dynamic transforms may otherwise contain
                // the last preview frame while the Magica particles still
                // believe they are at bind pose.
                foreach (var cloth in magicaCloths)
                {
                    if (cloth == null || !cloth.enabled) continue;
                    try { cloth.ResetCloth(false); }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[RuntimeFBX] Magica reset failed: " + ex.Message);
                    }
                }
                savedAfterEarlyUpdate = MagicaCloth2.MagicaManager.afterEarlyUpdateDelegate;
                savedAfterFixedUpdate = MagicaCloth2.MagicaManager.afterFixedUpdateDelegate;
                savedFirstPreUpdate = MagicaCloth2.MagicaManager.firstPreUpdateDelegate;
                savedBeforeLateUpdate = MagicaCloth2.MagicaManager.beforeLateUpdateDelegate;
                savedAfterLateUpdate = MagicaCloth2.MagicaManager.afterLateUpdateDelegate;
                savedLastAfterLateUpdate = MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate;
                savedAfterDelayed = MagicaCloth2.MagicaManager.afterDelayedDelegate;
                savedAfterRendering = MagicaCloth2.MagicaManager.afterRenderingDelegate;
                savedAfterUpdate = MagicaCloth2.MagicaManager.afterUpdateDelegate;
                savedDefaultUpdate = MagicaCloth2.MagicaManager.defaultUpdateDelegate;
                MagicaCloth2.MagicaManager.afterEarlyUpdateDelegate = null;
                MagicaCloth2.MagicaManager.afterFixedUpdateDelegate = null;
                MagicaCloth2.MagicaManager.firstPreUpdateDelegate = null;
                MagicaCloth2.MagicaManager.afterUpdateDelegate = null;
                MagicaCloth2.MagicaManager.defaultUpdateDelegate = null;
                MagicaCloth2.MagicaManager.beforeLateUpdateDelegate = null;
                MagicaCloth2.MagicaManager.afterLateUpdateDelegate = null;
                MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate = null;
                MagicaCloth2.MagicaManager.afterDelayedDelegate = null;
                MagicaCloth2.MagicaManager.afterRenderingDelegate = null;
                manualMagicaLoop = true;
            }

            // Re-enable spring simulation only for segments not owned by a
            // valid Magica team. RebuildForAnimationBake populated all chains
            // while inactive; SetMagicaManagedBones prunes the overlapping
            // hair/skirt bones so the two solvers cannot fight each other.
            var bakePhysics = !liveCapture && FbxExporter.BakePhysics &&
                              ((spring != null && spring.SegmentCount > 0) || magicaAutoUpdate);
            if (bakePhysics)
            {
                spring?.SetMagicaManagedBones(magicaManagedBones);
                if (spring != null)
                    spring.enabled = spring.SegmentCount > 0;
                if (magicaAutoUpdate)
                {
                    // TeamManager reads Time.deltaTime while constructing its
                    // post-update job. CaptureFramerate makes that delta
                    // coroutine yields to keep the window responsive.
                    var physicsRate = Mathf.Clamp(Mathf.RoundToInt(fps * 2f), 1, 120);
                    Time.captureFramerate = physicsRate;
                    Time.fixedDeltaTime = 1f / physicsRate;
                }
            }
            else if (spring != null)
            {
                spring.enabled = false;
            }
            // Track both real Magica ownership and the remaining fallback
            // segments; the latter is the legacy count retained in summaries.
            bake.magicaClothCount = magicaValidCount;
            bake.magicaManagedBoneCount = magicaManagedBones.Count;
            bake.fallbackPhysicsSegmentCount = bakePhysics && spring != null ? spring.SegmentCount : 0;
            bake.physicsSegmentCount = bake.fallbackPhysicsSegmentCount;
            SetExportStatus(
                bakePhysics
                    ? $"准备物理烘焙 ({bake.physicsSegmentCount} 段)"
                    : "跳过物理(无可用动态骨骼)",
                0.10f);
            yield return null;
            Debug.Log($"[RuntimeFBX] Physics bake={(bakePhysics ? "ON" : "OFF")} " +
                      $"magicaCloths={bake.magicaClothCount}, " +
                      $"magicaManagedBones={bake.magicaManagedBoneCount}, " +
                      $"fallbackSegments={bake.fallbackPhysicsSegmentCount}, " +
                      $"autoUpdate={magicaAutoUpdate}, manualMagicaSteps={bake.magicaManualStepCount}, " +
                      $"activeTeams={(MagicaCloth2.MagicaManager.Team != null ? MagicaCloth2.MagicaManager.Team.ActiveTeamCount : -1)}, " +
                      $"tracks={bake.tracks.Count}");

            // The live Unity preview drives human clips through an
            // AnimationClipPlayable.  Use that same retarget path for the FBX
            // bake; direct clip.SampleAnimation skips the Avatar retarget pass
            // and produces different legs/arms even when no IK is active.
            // Unity's guessed FootIK stays disabled.  PRISM IK is enabled only
            // when a real HumanoidIKTarget is present on the clone.
            var useHumanoidPlayable = clip.humanMotion && animator.avatar.isHuman;
            var useGameIk = false;
            var canTryGameIk = useHumanoidPlayable;
            if (canTryGameIk)
            {
                var characterIndex = 0;
                if (CharacterLoader.Instance != null)
                    int.TryParse(CharacterLoader.Instance.CurrentCharacterId, out characterIndex);

                var ikEvent = clone.GetComponent<PRISM.HumanoidIKEvent>();
                if (ikEvent == null)
                    ikEvent = clone.AddComponent<PRISM.HumanoidIKEvent>();
                useGameIk = ikEvent.ConfigureForBake(clone, characterIndex);
                if (useHumanoidPlayable)
                {
                    graph = PlayableGraph.Create("PrismRuntimeFbxBake");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    playable = AnimationClipPlayable.Create(graph, clip);
                    // Match AnimationPlayer preview: no Unity guessed FootIK;
                    // only the original game IK callback may run.
                    playable.SetApplyFootIK(false);
                    playable.SetApplyPlayableIK(useGameIk);
                    var output = AnimationPlayableOutput.Create(graph, "PrismRuntimeFbxPose", animator);
                    output.SetSourcePlayable(playable);
                    output.SetWeight(1f);
                    playable.SetSpeed(1d);
                    graph.Play();

                    // The clone can contain a controller/output state that
                    // silently wins over a newly-created playable. Probe the
                    // retargeted pose before starting the expensive bake. If
                    // it does not move at all, use direct clip sampling rather
                    // than exporting thousands of identical T-pose frames.
                    playable.SetTime(0d);
                    graph.Evaluate(0f);
                    var probeBone = hips != null
                        ? hips
                        : animator.GetBoneTransform(HumanBodyBones.Spine);
                    var probeRotation = probeBone != null ? probeBone.localRotation : Quaternion.identity;
                    var probeTime = Math.Min(Math.Max(0.5d, clip.length * 0.5d), clip.length);
                    playable.SetTime(probeTime);
                    graph.Evaluate(0f);
                    var probeDelta = probeBone != null
                        ? Quaternion.Angle(probeRotation, probeBone.localRotation)
                        : 0f;
                    playable.SetTime(0d);
                    graph.Evaluate(0f);
                    if (clip.humanMotion && probeDelta <= 0.0001f)
                    {
                        directSampleFallback = true;
                        Debug.LogWarning(
                            $"[RuntimeFBX] Playable pose probe was static (delta={probeDelta:0.####} deg); " +
                            "falling back to direct AnimationClip sampling to avoid a T-pose FBX");
                        graph.Destroy();
                        playable = default(AnimationClipPlayable);
                    }
                }
            }

            if (directSampleFallback)
                animator.enabled = false;

            // The original player applies RootAnimation before presenting the
            // character.  The live 019 runtime has a real RootAnimation with
            // timeline-time evaluation; export that trajectory too.  A custom
            // foot-lock solver is only valid when the original scene actually
            // supplied HumanoidIKTarget data.
            var usePreviewStabilizer =
                animator.avatar != null &&
                animator.avatar.isHuman &&
                (AnimationPlayer.Instance == null ||
                 AnimationPlayer.Instance.PreviewFootStabilizer) &&
                // Live capture already copies the final pose after the game's
                // preview stabilizer. Applying another root correction here
                // double-counts it and creates artificial actor travel.
                !liveCapture;
            var bakeGameRootTrajectory = liveCapture && clip.humanMotion;
            // Only bake serialized/game IK data. Do not infer foot targets for
            // live clips: a guessed two-bone solve changes the original game
            // choreography and makes the exported motion look unlike the game.
            var bakeLiveFootIk = liveCapture && clip.humanMotion && useGameIk;
            BakeMotionStabilizer bakeStabilizer = new BakeMotionStabilizer(
                clone.transform,
                leftFoot,
                rightFoot,
                usePreviewStabilizer,
                strong: false,
                // The live capture path already contains the game's actual
                // preview stabilizer. Do not add a second inferred foot/root
                // solver on top of it; 019 has no serialized IK target.
                exact: false);
            BakeFootLockIk bakedFootIk = new BakeFootLockIk(animator, bakeLiveFootIk);

            Debug.Log(
                $"[RuntimeFBX] Physics bake={(bakePhysics ? "ON" : "OFF")} " +
                $"segments={bake.physicsSegmentCount}, " +
                $"tracks={bake.tracks.Count}, evaluator={(useHumanoidPlayable && !directSampleFallback ? (useGameIk ? "Playable+GameIK" : "PlayableRawLegs") : "SampleAnimation")}, " +
                $"gameIK={useGameIk}, rootTrajectory={bakeGameRootTrajectory}, " +
                $"footLock={bakeStabilizer.Active}:{bakeStabilizer.Mode}, " +
                $"footIK={(bakedFootIk.Active ? "ON" : "OFF")}, " +
                $"livePreviewFootLock={(liveCapture ? "captured+gameIK" : "bake")}");

            if (!full && clip.length > bakeLength + 0.05f)
            {
                Debug.LogWarning(
                    $"[RuntimeFBX] Quick bake: clip '{clip.name}' is {clip.length:0.##}s; " +
                    $"exporting first {bakeLength:0.##}s @ {fps:0.##}fps " +
                    $"({frameCount + 1} frames, tracks={bake.tracks.Count}, physics={bake.physicsSegmentCount}). " +
                    "Enable Settings → 完整动画 for the whole clip.");
            }
            else
            {
                var estMinutes = (frameCount + 1) * 0.015f / 60f; // rough wall-clock guess
                Debug.Log(
                    $"[RuntimeFBX] Full bake '{clip.name}' length={bakeLength:0.##}s fps={fps:0.##} " +
                    $"frames={frameCount + 1} tracks={bake.tracks.Count} physics={bake.physicsSegmentCount} " +
                    $"(expect roughly {estMinutes:0.0}–{estMinutes * 3f:0.0} min depending on CPU)");
            }

            ReportBakeProgress(0, frameCount, 0f, bakeLength, 0f);
            yield return null;

            if (liveCapture)
            {
                // Advance the actual preview from its ordinary LateUpdate
                // location, then read transforms after Magica finishes the
                // same frame. No manual physics callbacks are involved.
                externalCaptureStarted = livePlayer.BeginLiveFrameBakeCapture(
                    liveSource, 1f / Mathf.Max(1f, fps));
                if (!externalCaptureStarted)
                {
                    if (mv != null)
                        throw new InvalidOperationException("无法取得 MV 角色的动作采样时钟");
                    Debug.LogWarning("[RuntimeFBX] Live pose capture could not take ownership of AnimationPlayer; " +
                                     "falling back to clone evaluator");
                    liveCapture = false;
                    liveTrackMap.Clear();
                    bakeGameRootTrajectory = liveCapture && clip.humanMotion;
                    bakedFootIk = new BakeFootLockIk(animator, false);
                    usePreviewStabilizer = animator.avatar != null &&
                                           animator.avatar.isHuman &&
                                           (AnimationPlayer.Instance == null ||
                                            AnimationPlayer.Instance.PreviewFootStabilizer);
                    bakeStabilizer = new BakeMotionStabilizer(
                        clone.transform,
                        leftFoot,
                        rightFoot,
                        usePreviewStabilizer,
                        strong: false,
                        exact: false);
                }
                else
                {
                    liveRealtimeCapture = true;

                    // Start the same secondary-bone state that the viewer has
                    // at the beginning of a clip.  The live Magica teams remain
                    // registered; only their actual post-physics transforms are
                    // sampled below.
                    foreach (var cloth in liveSource.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
                    {
                        if (cloth == null || !cloth.enabled) continue;
                        try { cloth.ResetCloth(false); }
                        catch (Exception ex)
                        {
                            Debug.LogWarning("[RuntimeFBX] Live Magica reset failed: " + ex.Message);
                        }
                    }
                    try { liveSource.GetComponent<SimpleSpringBonePhysics>()?.ResetSimulation(true); }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[RuntimeFBX] Live spring reset failed: " + ex.Message);
                    }
                    liveSimulationStepsPerOutput = Mathf.Max(
                        1, Mathf.RoundToInt(PreviewSimulationRate / Mathf.Max(1f, fps)));
                    if (mv != null) liveSimulationStepsPerOutput = 1;
                    // Do not use captureFramerate here. It runs the PlayerLoop
                    // as fast as the CPU allows and the live Magica teams can
                    // diverge from what the user sees during realtime preview.
                    // Instead, advance the same LateUpdate path at the exact
                    // FBX sample step. This keeps the clip timeline at 60 fps
                    // even when the desktop is running at 90/120/144 Hz.
                    Time.captureFramerate = 0;
                    Application.runInBackground = true;
                    Application.targetFrameRate = PreviewSimulationRate;
                    Debug.Log($"[RuntimeFBX] Recording final live bone TRS at {fps:0.##}fps from " +
                              $"deterministic ordinary LateUpdate path at {PreviewSimulationRate}Hz " +
                              $"({liveSimulationStepsPerOutput} simulation frames/output frame); " +
                              $"managedBones={liveManagedBones.Count}, " +
                              $"magicaPlaying={MagicaCloth2.MagicaManager.IsPlaying()}");
                }
            }

            // Generic AssetBundle clips still use direct curve sampling below;
            // humanoid clips use the playable so FootIK/OnAnimatorIK are baked.
            var bakeStart = Time.realtimeSinceStartup;
            var poseBeforePhysics = new Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>>(bake.tracks.Count);
            var liveBodyPose = new Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>>(bake.tracks.Count);
            Transform magicaProbeBone = null;
            foreach (var managedBone in magicaManagedBones)
            {
                if (managedBone != null && IsSecondaryExportBone(managedBone.name))
                {
                    magicaProbeBone = managedBone;
                    break;
                }
            }
            void ApplySamplePose(float sampleTime)
            {
                LockRoot(lockedRoot);
                AnimationPlayer.Instance?.TryApplyGameRootAnimationTo(
                    clip, clone.transform, sampleTime, rootStartPosition, rootStartRotation,
                    forceTranslation: bakeGameRootTrajectory,
                    forceRotation: false);

                if (useHumanoidPlayable && !directSampleFallback)
                {
                    playable.SetTime(sampleTime);
                    graph.Evaluate(0f);
                }
                else
                {
                    clip.SampleAnimation(clone, sampleTime);
                    if (!directSampleFallback)
                        animator.Update(0f);
                }

                LockRoot(lockedRoot);
                AnimationPlayer.Instance?.TryApplyGameRootAnimationTo(
                    clip, clone.transform, sampleTime, rootStartPosition, rootStartRotation,
                    forceTranslation: bakeGameRootTrajectory,
                    forceRotation: false);
                bakeStabilizer.ApplyRootOffset();
            }

            void SnapshotBodyPose()
            {
                poseBeforePhysics.Clear();
                foreach (var track in bake.tracks.Values)
                {
                    var t = track.transform;
                    if (t == null || magicaManagedBones.Contains(t) || IsSecondaryExportBone(t.name))
                        continue;
                    poseBeforePhysics[t] = Tuple.Create(t.localPosition, t.localRotation, t.localScale);
                }
            }

            void RestoreBodyPose(float sampleTime)
            {
                LockRoot(lockedRoot);
                AnimationPlayer.Instance?.TryApplyGameRootAnimationTo(
                    clip, clone.transform, sampleTime, rootStartPosition, rootStartRotation,
                    forceTranslation: bakeGameRootTrajectory,
                    forceRotation: false);
                bakeStabilizer.ApplyRootOffset();
                foreach (var pair in poseBeforePhysics)
                {
                    if (pair.Key == null) continue;
                    pair.Key.localPosition = pair.Value.Item1;
                    pair.Key.localRotation = pair.Value.Item2;
                    pair.Key.localScale = pair.Value.Item3;
                }
            }

            void SnapshotLiveBodyPose()
            {
                liveBodyPose.Clear();
                foreach (var pair in liveTrackMap)
                {
                    var cloneTransform = pair.Key;
                    var liveTransform = pair.Value;
                    if (cloneTransform == null || liveTransform == null ||
                        liveManagedBones.Contains(liveTransform) ||
                        IsSecondaryExportBone(liveTransform.name))
                        continue;
                    liveBodyPose[cloneTransform] = Tuple.Create(
                        liveTransform.localPosition,
                        liveTransform.localRotation,
                        liveTransform.localScale);
                }
            }

            void RestoreLiveBodyPose()
            {
                foreach (var pair in liveBodyPose)
                {
                    if (pair.Key == null) continue;
                    pair.Key.localPosition = pair.Value.Item1;
                    pair.Key.localRotation = pair.Value.Item2;
                    pair.Key.localScale = pair.Value.Item3;
                }
            }

            void RunMagicaStep()
            {
                try
                {
                    savedAfterUpdate?.Invoke();
                    savedDefaultUpdate?.Invoke();
                    switch (MagicaCloth2.MagicaManager.GetUpdateLocation())
                    {
                        case MagicaCloth2.TimeManager.UpdateLocation.BeforeLateUpdate:
                            savedBeforeLateUpdate?.Invoke(); break;
                        case MagicaCloth2.TimeManager.UpdateLocation.LastAfterLateUpdate:
                            savedLastAfterLateUpdate?.Invoke(); break;
                        default: savedAfterLateUpdate?.Invoke(); break;
                    }
                    savedAfterDelayed?.Invoke();
                    bake.magicaManualStepCount++;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[RuntimeFBX] Manual Magica step failed: " + ex.Message);
                }
            }

            for (var frame = 0; frame <= frameCount; frame++)
            {
                var time = Mathf.Min(frame / fps, bakeLength);
                bake.times[frame] = time;

                if (liveCapture && externalCaptureStarted)
                {
                    if (liveRealtimeCapture)
                    {
                        // Frame zero is the reset pose evaluated by
                        // BeginExternalRealtimeBakeCapture. Subsequent frames
                        // wait for the real end-of-frame after AnimationPlayer
                        // Update and Magica's normal callbacks have completed.
                        if (frame > 0)
                        {
                            for (var simulationFrame = 0;
                                 simulationFrame < liveSimulationStepsPerOutput;
                                 simulationFrame++)
                                yield return new WaitForEndOfFrame();
                        }

                        // Read the complete finished local TRS exactly as it
                        // exists after LateUpdate, IK and Magica physics, then
                        // solve the support leg on the export clone for the FBX.
                        CopyLiveTrackPose(liveTrackMap, bake.tracks);
                        if (bakedFootIk.Active)
                            bakedFootIk.Step(1f / Mathf.Max(1f, fps));
                        else
                        {
                            bakeStabilizer.ApplyRootOffset();
                            bakeStabilizer.Step(1f / Mathf.Max(1f, fps));
                        }
                        CaptureFrame(bake, frame, blendShapeSources);
                        mv?.CaptureFrame(Math.Min(frame / (double)fps, mv.Duration));
                        var realtimeElapsed = Mathf.Max(0.001f, Time.realtimeSinceStartup - bakeStart);
                        var realtimeEta = frame > 0
                            ? (realtimeElapsed / frame) * (frameCount - frame)
                            : 0f;
                        ReportBakeProgress(frame, frameCount, time, bakeLength, realtimeEta);
                        if (frame > 0 && frame % ProgressLogEveryFrames == 0)
                            Debug.Log($"[RuntimeFBX] live realtime bake progress {frame}/{frameCount} time={time:0.0}s");
                        yield return null;
                        continue;
                    }

                    // Magica's authored simulation frequency is normally
                    // higher than the 30fps FBX output. Advance two physical
                    // substeps per output frame and capture only the endpoint.
                    var liveSubsteps = frame == 0 ? 1 : 2;
                    for (var sub = 0; sub < liveSubsteps; sub++)
                    {
                        if (manualMagicaLoop)
                        {
                            try
                            {
                                savedAfterEarlyUpdate?.Invoke();
                                savedFirstPreUpdate?.Invoke();
                            }
                            catch (Exception ex)
                            {
                                Debug.LogWarning("[RuntimeFBX] Live Magica early step failed: " + ex.Message);
                            }
                        }
                        var subTime = frame == 0
                            ? 0f
                            : Mathf.Min(((frame - 1) + (sub + 1) / (float)liveSubsteps) / fps, bakeLength);
                        livePlayer.EvaluateExternalBakeSample(subTime);
                        SnapshotLiveBodyPose();
                        if (manualMagicaLoop)
                            RunMagicaStep();
                        if (sub + 1 < liveSubsteps)
                            yield return null;
                    }
                    yield return new WaitForEndOfFrame();

                    // Rendering is the final PlayerLoop phase. Let all
                    // simulation jobs complete at end-of-frame before the
                    // TimeManager clears its FixedUpdate counter.
                    if (manualMagicaLoop)
                        savedAfterRendering?.Invoke();

                    CopyLiveTrackPose(liveTrackMap, bake.tracks);
                    RestoreLiveBodyPose();
                    // Match viewer playback: apply the verified RootAnimation
                    // trajectory, then run only the real game IK path when a
                    // target exists.  For 019 this intentionally leaves the
                    // heuristic foot lock disabled.
                    AnimationPlayer.Instance?.TryApplyGameRootAnimationTo(
                        clip,
                        clone.transform,
                        time,
                        rootStartPosition,
                        rootStartRotation,
                        forceTranslation: bakeGameRootTrajectory,
                        forceRotation: bakeGameRootTrajectory);
                    if (bakedFootIk.Active)
                        bakedFootIk.Step(1f / Mathf.Max(1f, fps));
                    else
                    {
                        bakeStabilizer.ApplyRootOffset();
                        bakeStabilizer.Step(1f / Mathf.Max(1f, fps));
                    }
                    CaptureFrame(bake, frame, blendShapeSources);
                    var elapsed = Mathf.Max(0.001f, Time.realtimeSinceStartup - bakeStart);
                    var eta = frame > 0
                        ? (elapsed / frame) * (frameCount - frame)
                        : 0f;
                    ReportBakeProgress(frame, frameCount, time, bakeLength, eta);
                    if (frame > 0 && frame % ProgressLogEveryFrames == 0)
                        Debug.Log($"[RuntimeFBX] live bake progress {frame}/{frameCount} time={time:0.0}s");
                    // Keep one normal frame between captures so the window
                    // remains responsive; Magica callbacks are detached, so
                    // this yield cannot double-step the live teams.
                    yield return null;
                    continue;
                }

                // Unity preview advances at its display/physics rate. When the
                // FBX is sampled at 30 Hz, evaluate the clip at the midpoint
                // and endpoint of each output interval, run one real Magica
                // step at each time, and capture only the endpoint transforms.
                // The captured values remain untouched.
                var stepCount = 1;
                var stepDelta = frame > 0 ? 1f / (fps * stepCount) : 0f;
                for (var sub = 0; sub < stepCount; sub++)
                {
                    var sampleTime = frame == 0
                        ? 0f
                        : Mathf.Min(((frame - 1) + (sub + 1) / (float)stepCount) / fps, bakeLength);

                    if (manualMagicaLoop)
                    {
                        try
                        {
                            savedAfterEarlyUpdate?.Invoke();
                            savedFirstPreUpdate?.Invoke();
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning("[RuntimeFBX] Manual Magica pre-step failed: " + ex.Message);
                        }
                    }

                    ApplySamplePose(sampleTime);
                    // Game order: body pose first, then glue face rig to body Head.
                    ApplyExportFaceRigFollowers(clone);
                    SnapshotBodyPose();
                    if (manualMagicaLoop)
                        RunMagicaStep();

                    if (magicaAutoUpdate)
                        RestoreBodyPose(sampleTime);

                    if (frame > 0 && bakePhysics)
                        spring?.SimulateStep(stepDelta);
                    bakeStabilizer.Step(stepDelta);

                    if (manualMagicaLoop)
                        savedAfterRendering?.Invoke();

                    // Let Unity advance its clock between physical substeps;
                    // Magica delegates are detached, so no hidden extra solver
                    // call can race this explicit step.
                    if (sub + 1 < stepCount)
                        yield return null;
                }

                if (frame == 0 || frame == 1 || frame == 30)
                {
                    var probeHips = hips != null ? hips.localRotation : Quaternion.identity;
                    var probeArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                    var probeArmRotation = probeArm != null ? probeArm.localRotation : Quaternion.identity;
                    Debug.Log(
                        $"[RuntimeFBX][PoseProbe] frame={frame}, time={time:0.###}, " +
                        $"hips={probeHips.eulerAngles}, armL={probeArmRotation.eulerAngles}, " +
                        $"magicaProbe={(magicaProbeBone != null ? magicaProbeBone.name + "/" + magicaProbeBone.localRotation.eulerAngles : "none")}, " +
                        $"animator={animator.enabled}, controller={(animator.runtimeAnimatorController != null)}, " +
                        $"graph={(graph.IsValid() && graph.IsPlaying())}, magica={magicaAutoUpdate}");
                }

                CaptureFrame(bake, frame, blendShapeSources);
                // Always yield every frame so Windows never marks us Not Responding.
                {
                    var elapsed = Mathf.Max(0.001f, Time.realtimeSinceStartup - bakeStart);
                    var eta = frame > 0
                        ? (elapsed / frame) * (frameCount - frame)
                        : 0f;
                    ReportBakeProgress(frame, frameCount, time, bakeLength, eta);
                    // Delegates are detached while manualMagicaLoop is active,
                    // so yielding here keeps the window responsive without a
                    // second hidden cloth step on the same sample.
                    yield return null;
                }

                if (frame > 0 && frame % ProgressLogEveryFrames == 0)
                {
                    Debug.Log(
                        $"[RuntimeFBX] bake progress {frame}/{frameCount} time={time:0.0}s " +
                        $"elapsed={Time.realtimeSinceStartup - bakeStart:0.0}s");
                }
            }

            CountAnimatedTransforms(bake);

            Debug.Log($"[RuntimeFBX] Baked '{clip.name}': frames={frameCount + 1}, " +
                      $"fps={fps:0.##}, length={bakeLength:0.##}s, " +
                      $"animatedTransforms={bake.animatedTransformCount}, " +
                      $"magicaCloths={bake.magicaClothCount}, " +
                      $"magicaManagedBones={bake.magicaManagedBoneCount}, " +
                      $"fallbackPhysicsSegments={bake.fallbackPhysicsSegmentCount}, " +
                      $"manualMagicaSteps={bake.magicaManualStepCount}, " +
                      $"rootTrajectory={(bakeGameRootTrajectory ? "ON" : "OFF")}, " +
                      $"footLock={(bakeStabilizer.Active ? "ON" : "OFF")}/{bakeStabilizer.Mode}, " +
                      $"footIK={(bakedFootIk.Active ? "ON" : "OFF")}, " +
                      $"footIKFrames={bakedFootIk.LockedFrameCount}, " +
                      $"footIKSupportSwitches={bakedFootIk.SupportSwitchCount}, " +
                      $"footIKMaxDrift={bakedFootIk.MaxSupportDrift:0.######}m, " +
                      $"footIKMaxResidual={bakedFootIk.MaxResidualDrift:0.######}m, " +
                      $"livePreviewFootLock={(liveCapture ? "captured+gameIK" : "bake")}, " +
                      $"footLockFrames={bakeStabilizer.LockedFrameCount}, " +
                      $"footSupportSwitches={bakeStabilizer.SupportSwitchCount}, " +
                      $"maxFootDrift={bakeStabilizer.MaxSupportDrift:0.######}m, " +
                      $"rootCorrection={bakeStabilizer.RootOffset}, " +
                      $"dynamicRotationClamps={bake.dynamicRotationClampCount}, " +
                      $"dynamicPositionClamps={bake.dynamicPositionClampCount}, " +
                      $"maxSecondaryRotationStep={bake.maxSecondaryRotationStep:0.###}deg/" +
                      $"{bake.maxSecondaryRotationBone}@{bake.maxSecondaryRotationFrame}, " +
                      $"maxSecondaryPositionStep={bake.maxSecondaryPositionStep:0.######}m/" +
                      $"{bake.maxSecondaryPositionBone}@{bake.maxSecondaryPositionFrame}");
            if (bake.dynamicRotationClampCount > 0 || bake.dynamicPositionClampCount > 0)
                Debug.LogWarning(
                    $"[RuntimeFBX] Limited {bake.dynamicRotationClampCount} rotation and " +
                    $"{bake.dynamicPositionClampCount} position secondary-bone spikes while writing the bake");
            done?.Invoke(bake);
        }
        finally
        {
            if (externalCaptureStarted)
                livePlayer?.EndExternalBakeCapture();
            if (manualMagicaLoop)
            {
                MagicaCloth2.MagicaManager.afterEarlyUpdateDelegate = savedAfterEarlyUpdate;
                MagicaCloth2.MagicaManager.afterFixedUpdateDelegate = savedAfterFixedUpdate;
                MagicaCloth2.MagicaManager.firstPreUpdateDelegate = savedFirstPreUpdate;
                MagicaCloth2.MagicaManager.afterUpdateDelegate = savedAfterUpdate;
                MagicaCloth2.MagicaManager.defaultUpdateDelegate = savedDefaultUpdate;
                MagicaCloth2.MagicaManager.beforeLateUpdateDelegate = savedBeforeLateUpdate;
                MagicaCloth2.MagicaManager.afterLateUpdateDelegate = savedAfterLateUpdate;
                MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate = savedLastAfterLateUpdate;
                MagicaCloth2.MagicaManager.afterDelayedDelegate = savedAfterDelayed;
                MagicaCloth2.MagicaManager.afterRenderingDelegate = savedAfterRendering;
            }
            Time.captureFramerate = previousCaptureFramerate;
            Time.fixedDeltaTime = previousFixedDeltaTime;
            Application.targetFrameRate = previousTargetFrameRate;
            Application.runInBackground = previousRunInBackground;
            if (animator != null)
                animator.runtimeAnimatorController = originalRuntimeController;
            if (graph.IsValid())
                graph.Destroy();
            RestorePose(originalPose);
            LockRoot(lockedRoot);
        }
    }

    /// <summary>
    /// Skin bones + spring dynamic bones + ancestors (needed for local TRS keys).
    /// Skips pure helper clutter. Without spring bones, hair/skirt/accessory
    /// motion is missing from the exported FBX even though SimulateStep runs.
    /// </summary>
    static List<Transform> CollectBakeTransforms(GameObject root, Animator animator = null)
    {
        var bones = CollectBones(root);
        var set = new HashSet<Transform>(bones);
        foreach (var bone in bones)
        {
            for (var t = bone; t != null; t = t.parent)
            {
                set.Add(t);
                if (t == root.transform)
                    break;
            }
        }

        // Spring solver bones must be tracked so SimulateStep's localRotation
        // changes actually land in the exported FBX.
        var spring = root.GetComponent<SimpleSpringBonePhysics>();
        if (spring != null)
        {
            foreach (var bone in spring.EnumerateBakeBones())
            {
                if (bone == null) continue;
                set.Add(bone);
                for (var t = bone.parent; t != null; t = t.parent)
                {
                    set.Add(t);
                    if (t == root.transform) break;
                }
            }
        }

        animator ??= root.GetComponent<Animator>();
        if (animator != null && animator.isHuman)
        {
            for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var t = animator.GetBoneTransform((HumanBodyBones)i);
                if (t == null) continue;
                set.Add(t);
                for (var p = t.parent; p != null; p = p.parent)
                {
                    set.Add(p);
                    if (p == root.transform) break;
                }
            }
        }

        return set.Where(t => t != null).ToList();
    }

    static void LockRoot(Dictionary<Transform, Tuple<Vector3, Quaternion, Vector3>> pose)
    {
        if (pose == null) return;
        foreach (var pair in pose)
        {
            if (pair.Key == null) continue;
            pair.Key.localPosition = pair.Value.Item1;
            pair.Key.localRotation = pair.Value.Item2;
            pair.Key.localScale = pair.Value.Item3;
        }
    }

    static void CaptureFrame(
        AnimationBake bake,
        int frame,
        Dictionary<SkinnedMeshRenderer, SkinnedMeshRenderer> blendShapeSources = null)
    {
        foreach (var track in bake.tracks.Values)
        {
            var t = track.transform;
            if (t == null) continue;
            // Record the finished per-frame transform exactly as Unity left
            // it after animation, IK and secondary-bone physics.
            var position = t.localPosition;
            if (IsSecondaryExportBone(t.name) &&
                (float.IsNaN(position.x) || float.IsInfinity(position.x) ||
                 float.IsNaN(position.y) || float.IsInfinity(position.y) ||
                 float.IsNaN(position.z) || float.IsInfinity(position.z)))
            {
                // Non-finite values cannot be represented in FBX.  This is the
                // only fallback kept in the capture path; finite physics
                // output is written verbatim, including large but intentional
                // per-frame motion.
                position = frame > 0 ? track.positions[frame - 1] : Vector3.zero;
                bake.dynamicPositionClampCount++;
            }
            if (frame > 0 && IsSecondaryExportBone(t.name))
            {
                var positionStep = Vector3.Distance(track.positions[frame - 1], position);
                if (positionStep > bake.maxSecondaryPositionStep)
                {
                    bake.maxSecondaryPositionStep = positionStep;
                    bake.maxSecondaryPositionBone = t.name;
                    bake.maxSecondaryPositionFrame = frame;
                }
            }
            track.positions[frame] = position;
            var rotation = t.localRotation;
            if (IsSecondaryExportBone(t.name) &&
                (float.IsNaN(rotation.x) || float.IsInfinity(rotation.x) ||
                 float.IsNaN(rotation.y) || float.IsInfinity(rotation.y) ||
                 float.IsNaN(rotation.z) || float.IsInfinity(rotation.z) ||
                 float.IsNaN(rotation.w) || float.IsInfinity(rotation.w)))
            {
                rotation = frame > 0 ? track.rotations[frame - 1] : track.restRotation;
                bake.dynamicRotationClampCount++;
            }
            if (frame > 0 && IsSecondaryExportBone(t.name))
            {
                var rotationStep = Quaternion.Angle(track.rotations[frame - 1], rotation);
                if (rotationStep > bake.maxSecondaryRotationStep)
                {
                    bake.maxSecondaryRotationStep = rotationStep;
                    bake.maxSecondaryRotationBone = t.name;
                    bake.maxSecondaryRotationFrame = frame;
                }
            }
            track.rotations[frame] = rotation;
            track.scales[frame] = t.localScale;
        }

        if (blendShapeSources == null || bake.blendShapeTracks.Count == 0)
            return;
        foreach (var pair in blendShapeSources)
        {
            var cloneRenderer = pair.Key;
            var sourceRenderer = pair.Value;
            if (cloneRenderer == null || sourceRenderer == null ||
                !bake.blendShapeTracks.TryGetValue(cloneRenderer, out var shapes) ||
                sourceRenderer.sharedMesh == null)
                continue;
            var shapeCount = Mathf.Min(shapes.Length, sourceRenderer.sharedMesh.blendShapeCount);
            for (var shape = 0; shape < shapeCount; shape++)
                shapes[shape][frame] = sourceRenderer.GetBlendShapeWeight(shape);
        }
    }

    static bool IsSecondaryExportBone(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        return name.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Skirt_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("acce_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Ribbon_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Streamer_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("SStreamer_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Lace_", StringComparison.OrdinalIgnoreCase);
    }

    static void DetectChangedChannels(TransformSamples track)
    {
        for (var i = 0; i < track.positions.Length; i++)
        {
            track.positionChanged |=
                (track.positions[i] - track.restPosition).sqrMagnitude > PositionEpsilon;
            track.rotationChanged |=
                1f - Mathf.Abs(Quaternion.Dot(track.rotations[i], track.restRotation)) > RotationEpsilon;
            track.scaleChanged |=
                (track.scales[i] - track.restScale).sqrMagnitude > ScaleEpsilon;
            if (track.positionChanged && track.rotationChanged && track.scaleChanged)
                break;
        }
    }

    static void CountAnimatedTransforms(AnimationBake bake)
    {
        foreach (var track in bake.tracks.Values)
        {
            DetectChangedChannels(track);
            if (track.positionChanged || track.rotationChanged || track.scaleChanged)
                bake.animatedTransformCount++;
        }
    }

    static bool WriteFbx(
        GameObject root,
        string outputPath,
        string textureFolder,
        AnimationBake bake)
    {
        var ok = false;
        var e = WriteFbxRoutine(
            root,
            outputPath,
            textureFolder,
            bake,
            new Dictionary<SkinnedMeshRenderer, FaceGeometrySnapshot>(),
            success => ok = success);
        while (e.MoveNext()) { }
        return ok;
    }

    static IEnumerator WriteFbxRoutine(
        GameObject root,
        string outputPath,
        string textureFolder,
        AnimationBake bake,
        Dictionary<SkinnedMeshRenderer, FaceGeometrySnapshot> faceGeometry,
        Action<bool> done,
        BlenderMaterialExport blenderMaterials = null,
        bool preserveFaceSkin = false,
        bool requireStageMeshes = false)
    {
        var success = false;
        FbxManager manager = null;
        try
        {
            manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            io.SetBoolProp(Globals.EXP_FBX_MATERIAL, true);
            io.SetBoolProp(Globals.EXP_FBX_TEXTURE, true);
            io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, true);

            var scene = FbxScene.Create(manager, "PrismViewer");
            var info = FbxDocumentInfo.Create(manager, "PrismViewer SceneInfo");
            info.mTitle = root.name;
            info.mSubject = "Skinned character with baked secondary-bone physics";
            info.mAuthor = "PrismViewer";
            info.mComment = "Animation sampled after SimpleSpringBonePhysics";
            scene.SetSceneInfo(info);

            var settings = scene.GetGlobalSettings();
            settings.SetSystemUnit(FbxSystemUnit.cm);
            settings.SetAxisSystem(FbxAxisSystem.DirectX);
            var timeMode = FbxTime.ConvertFrameRateToTimeMode(
                bake != null ? bake.fps : 30f, 0.001);
            if (timeMode == FbxTime.EMode.eCustom)
                timeMode = FbxTime.EMode.eFrames30;
            settings.SetTimeMode(timeMode);

            SetExportStatus("写骨架/网格...", 0.92f);
            yield return null;
            Debug.Log("[RuntimeFBX] Building FBX nodes for bones+meshes only (not full hierarchy clutter)");

            // Only export bones, mesh hosts, and their ancestors. Exporting every
            // Magica helper / empty node balloons DeepConvertScene and freezes.
            var bones = CollectBones(root);
            var meshTransforms = CollectMeshTransforms(root);
            // Headwear can have both body and hair weights. Keeping their
            // wrapper transforms in the skeleton lets Blender evaluate the
            // weights together in one armature modifier.
            foreach (var bone in bones.ToArray())
                for (var parent = bone.parent; parent != null && parent != root.transform; parent = parent.parent)
                {
                    if (!meshTransforms.Contains(parent)) bones.Add(parent);
                }
            var transforms = CollectExportHierarchy(root.transform, bones, meshTransforms);
            Debug.Log($"[RuntimeFBX] Export hierarchy: nodes={transforms.Count}, bones={bones.Count}, meshes={meshTransforms.Count}");
            var nodes = CreateNodes(scene, root.transform, transforms, bones, meshTransforms, out var armatureNode);
            yield return null;

            var blendShapeChannels =
                new Dictionary<SkinnedMeshRenderer, Dictionary<int, FbxBlendShapeChannel>>();
            var materials = new Dictionary<Material, FbxSurfaceMaterial>();
            var meshRoutine = ExportMeshesRoutine(
                scene, root, nodes, armatureNode, textureFolder, faceGeometry, blendShapeChannels, materials,
                preserveFaceSkin, requireStageMeshes);
            while (meshRoutine.MoveNext())
                yield return meshRoutine.Current;

            if (blenderMaterials != null)
            {
                foreach (var pair in materials)
                {
                    var slot = FbxProperty.Create(pair.Value, Globals.FbxStringDT, BlenderMaterialExport.SlotPropertyName);
                    slot.ModifyFlag(FbxPropertyFlags.EFlags.eUserDefined, true);
                    if (!slot.Set(blenderMaterials.Add(pair.Key)))
                        throw new InvalidOperationException("Could not write Blender material slot for " + pair.Key.name);
                }
                var writeMaterials = blenderMaterials.Write();
                while (writeMaterials.MoveNext())
                    yield return writeMaterials.Current;
            }

            ExportBindPose(scene, root, nodes, armatureNode);
            yield return null;

            if (bake != null)
            {
                var rigidFaceMeshes = faceGeometry?.Keys.Select(renderer => renderer.transform).ToHashSet();
                var anim = ExportAnimationRoutine(scene, nodes, bake, root.transform, armatureNode,
                    blendShapeChannels, rigidFaceMeshes);
                while (anim.MoveNext())
                    yield return anim.Current;
            }

            SetExportStatus("坐标系转换/落盘...", 0.97f);
            yield return null;
            Debug.Log("[RuntimeFBX] DeepConvertScene → MayaYUp...");

            // FBX SDK cannot convert handedness through ConvertScene. As with
            // Unity's official exporter, author in DirectX coordinates first
            // and deep-convert to Maya Y-up as the final scene operation.
            FbxAxisSystem.MayaYUp.DeepConvertScene(scene);
            Debug.Log("[RuntimeFBX] DeepConvertScene done, writing binary FBX...");
            yield return null;

            var sdkExporter = Autodesk.Fbx.FbxExporter.Create(manager, "PrismRuntimeExporter");
            var writer = manager.GetIOPluginRegistry()
                .FindWriterIDByDescription("FBX binary (*.fbx)");
            if (!sdkExporter.Initialize(outputPath, writer, io))
            {
                Debug.LogWarning("[RuntimeFBX] Initialize failed: " +
                                 sdkExporter.GetStatus().GetErrorString());
                sdkExporter.Destroy();
                scene.Destroy();
                done?.Invoke(false);
                yield break;
            }

            success = sdkExporter.Export(scene);
            Debug.Log($"[RuntimeFBX] sdkExporter.Export => {success}");
            if (!success)
                Debug.LogWarning("[RuntimeFBX] Export failed: " +
                                 sdkExporter.GetStatus().GetErrorString());
            sdkExporter.Destroy();
            scene.Destroy();
            done?.Invoke(success);
        }
        finally
        {
            if (manager != null)
                manager.Destroy();
        }
    }

    static HashSet<Transform> CollectBones(GameObject root)
    {
        var result = new HashSet<Transform>();
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!IsExportable(smr)) continue;
            if (smr.rootBone != null) result.Add(smr.rootBone);
            foreach (var bone in smr.bones)
                if (bone != null) result.Add(bone);
        }

        // A Magica BoneCloth can drive terminal/helper transforms that are not
        // directly weighted by the renderer (the visible mesh may be weighted
        // to a parent while the solver propagates motion through the tail).
        // Keep every solver-owned transform in the FBX node/skeleton set so
        // downstream Generic/Blender playback cannot collapse the chain to a
        // rigid parent.  The same applies to the fallback spring table.
        foreach (var bone in MagicaClothRuntimeActivator.CollectManagedBones(root))
            if (bone != null)
                result.Add(bone);
        var spring = root.GetComponent<SimpleSpringBonePhysics>();
        if (spring != null)
        {
            foreach (var bone in spring.EnumerateBakeBones())
                if (bone != null)
                    result.Add(bone);
        }
        return result;
    }

    static HashSet<Transform> CollectMeshTransforms(GameObject root)
    {
        var result = new HashSet<Transform>();
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (IsExportable(smr)) result.Add(smr.transform);
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var renderer = mf.GetComponent<MeshRenderer>();
            if (mf.sharedMesh != null && renderer != null && renderer.enabled &&
                renderer.gameObject.activeInHierarchy)
                result.Add(mf.transform);
        }
        return result;
    }

    /// <summary>
    /// Root + bones + mesh hosts + every ancestor needed for local TRS.
    /// Skips Magica helper clutter that used to explode node count.
    /// </summary>
    static List<Transform> CollectExportHierarchy(
        Transform exportRoot,
        HashSet<Transform> bones,
        HashSet<Transform> meshTransforms)
    {
        var set = new HashSet<Transform>();
        if (exportRoot != null)
            set.Add(exportRoot);

        void AddWithAncestors(Transform t)
        {
            for (var cur = t; cur != null; cur = cur.parent)
            {
                set.Add(cur);
                if (cur == exportRoot)
                    break;
            }
        }

        if (bones != null)
            foreach (var bone in bones)
                if (bone != null)
                    AddWithAncestors(bone);

        if (meshTransforms != null)
            foreach (var meshT in meshTransforms)
                if (meshT != null)
                    AddWithAncestors(meshT);

        // Parent-first order so CreateNodes can parent reliably when iterating.
        return set
            .Where(t => t != null)
            .OrderBy(t =>
            {
                var depth = 0;
                for (var p = t; p != null; p = p.parent) depth++;
                return depth;
            })
            .ToList();
    }

    static Dictionary<Transform, FbxNode> CreateNodes(
        FbxScene scene,
        Transform exportRoot,
        IEnumerable<Transform> transforms,
        HashSet<Transform> bones,
        HashSet<Transform> meshTransforms,
        out FbxNode armatureNode)
    {
        var result = new Dictionary<Transform, FbxNode>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Pre-reserve humanoid Head so face_boneGp/Head cannot steal the name
        // and push the body head to Head_1 (Blender then parents face under Neck,
        // and snap-to-Neck drops the face onto the upper back).
        usedNames.Add("Head");
        usedNames.Add("Armature");

        foreach (var t in transforms)
        {
            if (t == null) continue;
            // Body Head and face_boneGp/Head both author as "Head". FBX/Blender
            // then collapse the facial rig onto a second armature whose bones
            // lose their parent chain (EYE_*/NOSE parent=None) and the face
            // mesh ends ~1.3m away from the body. Keep a stable unique name.
            var nodeName = GetUniqueExportNodeName(t, usedNames);
            var node = FbxNode.Create(scene, nodeName);
            node.SetTransformationInheritType(FbxTransform.EInheritType.eInheritRSrs);
            node.SetRotationOrder(FbxNode.EPivotSet.eSourcePivot, FbxEuler.EOrder.eOrderZXY);
            node.SetRotationActive(true);
            // Use quaternion->euler so rest matches animation curve conversion.
            SetNodeTransform(node, t.localPosition, t.localRotation.eulerAngles,
                t == exportRoot ? Vector3.one : t.localScale);
            result[t] = node;
        }

        // Blender uses the skeleton root's local bind transform to place skin
        // meshes. Put the model's height scale on that root so the importer
        // sees it in both the armature and mesh bind spaces exactly once.
        armatureNode = FbxNode.Create(scene, "Armature");
        SetNodeTransform(armatureNode, Vector3.zero, Vector3.zero, exportRoot.localScale);
        var armatureRoot = FbxSkeleton.Create(scene, "Armature_Skeleton");
        armatureRoot.SetSkeletonType(FbxSkeleton.EType.eRoot);
        armatureNode.SetNodeAttribute(armatureRoot);
        result[exportRoot].AddChild(armatureNode);

        foreach (var t in transforms)
        {
            if (t == null || !result.TryGetValue(t, out var node)) continue;
            if (t == exportRoot || t.parent == null || !result.TryGetValue(t.parent, out var parent))
                scene.GetRootNode().AddChild(node);
            else if (t.parent == exportRoot)
                armatureNode.AddChild(node);
            else
                parent.AddChild(node);
        }

        // Keep a real skeleton root above Unity's first deform bone. In this
        // character the chain is CharacterModel/Body/MODEL_00/root -> Hips;
        // marking only CharacterModel is insufficient because Blender sees it
        // as a scene empty and promotes Hips to the Armature object. That maps
        // Hips animation onto the Armature object's rotation/location, making
        // the static pose move and corrupting the rest-pose arm axis.
        var skeletonRoots = new HashSet<Transform>();
        foreach (var bone in bones)
        {
            if (bone == null || bone.parent == null || bone.parent == exportRoot || bones.Contains(bone.parent))
                continue;
            if (skeletonRoots.Contains(bone.parent))
                continue;
            if (result.TryGetValue(bone.parent, out var skeletonRootNode))
            {
                var rootSkeleton = FbxSkeleton.Create(scene, bone.parent.name + "_Skeleton");
                rootSkeleton.SetSkeletonType(FbxSkeleton.EType.eRoot);
                rootSkeleton.Size.Set(1.0);
                skeletonRootNode.SetNodeAttribute(rootSkeleton);
                skeletonRoots.Add(bone.parent);
            }
        }

        foreach (var bone in bones)
        {
            if (bone == null || meshTransforms.Contains(bone) || !result.TryGetValue(bone, out var node))
                continue;
            var skeleton = FbxSkeleton.Create(scene, bone.name + "_Skeleton");
            skeleton.SetSkeletonType(
                bone.parent == null || (bone.parent != exportRoot &&
                !skeletonRoots.Contains(bone.parent) && !bones.Contains(bone.parent))
                    ? FbxSkeleton.EType.eRoot
                    : FbxSkeleton.EType.eLimbNode);
            // Size is only the FBX/Blender display size for the skeleton
            // attribute; it is not a skinning scale.  Using a fixed 100 cm
            // made leaf hair/skirt bones render as giant spikes in Blender.
            skeleton.Size.Set(GetSkeletonDisplaySize(bone, bones));
            node.SetNodeAttribute(skeleton);
        }
        return result;
    }

    static double GetSkeletonDisplaySize(Transform bone, HashSet<Transform> bones)
    {
        if (bone == null)
            return 1.0;

        var length = 0f;
        foreach (Transform child in bone)
        {
            if (child == null || (bones != null && !bones.Contains(child)))
                continue;
            length = Mathf.Max(length, child.localPosition.magnitude);
        }

        // Leaf bones have no child from which Blender can infer a length. Use
        // their authored offset from the parent, then a small sane fallback.
        if (length < 0.00001f && bone.parent != null &&
            (bones == null || bones.Contains(bone.parent)))
            length = bone.localPosition.magnitude;
        if (length < 0.00001f)
            length = 0.01f;

        // FBX scene units are centimetres. Keep leaf display bones readable
        // without allowing a bad authored offset to create another spike.
        return Mathf.Clamp(length * UnitScale, 0.5f, 20f);
    }

    static void SetNodeTransform(
        FbxNode node,
        Vector3 position,
        Vector3 euler,
        Vector3 scale)
    {
        node.LclTranslation.Set(new FbxDouble3(
            position.x * UnitScale, position.y * UnitScale, position.z * UnitScale));
        node.LclRotation.Set(new FbxDouble3(euler.x, euler.y, euler.z));
        node.LclScaling.Set(new FbxDouble3(
            SafeScale(scale.x), SafeScale(scale.y), SafeScale(scale.z)));
    }

    static string GetUniqueExportNodeName(Transform transform, HashSet<string> usedNames)
    {
        var baseName = transform != null ? transform.name : "Node";
        if (string.IsNullOrEmpty(baseName))
            baseName = "Node";

        if (baseName.Equals("Head", StringComparison.OrdinalIgnoreCase))
        {
            // Face rig Head must never keep the bare name "Head".
            if (IsUnderFaceRig(transform))
                baseName = "face_Head";
            else if (transform.parent != null &&
                transform.parent.name.Equals("Neck", StringComparison.OrdinalIgnoreCase))
            {
                return "Head";
            }
            else
                baseName = "HeadParts";
        }

        var candidate = baseName;
        var suffix = 1;
        while (!usedNames.Add(candidate))
        {
            candidate = baseName + "_" + suffix;
            suffix++;
        }
        return candidate;
    }

    static bool IsUnderFaceRig(Transform transform)
    {
        for (var t = transform; t != null; t = t.parent)
        {
            var name = t.name;
            if (string.IsNullOrEmpty(name))
                continue;
            if (name.IndexOf("face_bone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("face_rig", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("FaceAnimation", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    static double SafeScale(float value)
    {
        return Mathf.Abs(value) < 1e-12f ? 1e-12 : value;
    }

    static IEnumerator ExportMeshesRoutine(
        FbxScene scene,
        GameObject root,
        Dictionary<Transform, FbxNode> nodes,
        FbxNode armatureNode,
        string textureFolder,
        Dictionary<SkinnedMeshRenderer, FaceGeometrySnapshot> faceGeometry,
        Dictionary<SkinnedMeshRenderer, Dictionary<int, FbxBlendShapeChannel>> blendShapeChannels,
        Dictionary<Material, FbxSurfaceMaterial> materialCache,
        bool preserveFaceSkin,
        bool requireStageMeshes)
    {
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (var si = 0; si < smrs.Length; si++)
        {
            var smr = smrs[si];
            if (!IsExportable(smr) || !nodes.TryGetValue(smr.transform, out var hierarchyNode))
                continue;

            Mesh bakeReadback = null;
            try
            {
                FbxExporter.ReportProgress(
                    $"写网格 {si + 1}/{smrs.Length}",
                    0.92f + 0.02f * ((si + 1) / (float)Mathf.Max(1, smrs.Length)),
                    si + 1,
                    smrs.Length);

                if (!TryReadSkinnedGeometry(
                        smr,
                        out var geometryLabel,
                        out var vertices,
                        out var normals,
                        out var uvs,
                        out var subMeshIndices,
                        out var subMeshTopology,
                        out bakeReadback,
                        out var readPath))
                {
                    Debug.LogWarning(
                        $"[RuntimeFBX] Skipped SMR mesh '{smr.name}' " +
                        "(no readable vertex data in Player build).");
                    continue;
                }

                FaceGeometrySnapshot faceSnapshot = null;
                var hasFaceSnapshot = faceGeometry != null &&
                                      faceGeometry.TryGetValue(smr, out faceSnapshot) &&
                                      faceSnapshot != null &&
                                      faceSnapshot.worldVertices != null &&
                                      faceSnapshot.worldVertices.Length == vertices.Length;

                // Use the actual evaluated Unity frame-0 vertices for facial
                // details.  This avoids reconstructing the rolled face rig in
                // Blender, which is the source of the detached tongue/lashes
                // and the wrong glasses direction.  face_close keeps its
                // existing special bind bake below. In a neutral export the
                // snapshot and the bone bind matrices are from the same pose,
                // so the original skin weights can be authored on that rest.
                if (hasFaceSnapshot)
                {
                    var meshLocal = root.transform.worldToLocalMatrix * faceSnapshot.meshToWorld;
                    if (!TryDecomposeLocalMatrix(meshLocal, out var position, out var rotation, out var scale))
                        throw new InvalidOperationException("Invalid rigid face transform: " + smr.name);
                    // The Blender importer changes the local axes of children of
                    // deform bones. Write the evaluated surface under the model
                    // armature object and attach it to Head after import in world space.
                    hierarchyNode.GetParent()?.RemoveChild(hierarchyNode);
                    armatureNode.AddChild(hierarchyNode);
                    SetNodeTransform(hierarchyNode, position, rotation.eulerAngles, scale);
                    var worldToLocal = faceSnapshot.meshToWorld.inverse;
                    var correctedNormals = faceSnapshot.worldNormals != null &&
                                           faceSnapshot.worldNormals.Length == vertices.Length
                        ? new Vector3[vertices.Length]
                        : null;
                    for (var vertex = 0; vertex < vertices.Length; vertex++)
                    {
                        vertices[vertex] = worldToLocal.MultiplyPoint3x4(
                            faceSnapshot.worldVertices[vertex]);
                        if (correctedNormals != null)
                            correctedNormals[vertex] = worldToLocal.MultiplyVector(
                                faceSnapshot.worldNormals[vertex]).normalized;
                    }
                    if (correctedNormals != null)
                        normals = correctedNormals;
                    geometryLabel += "_UnityFaceFrame0";
                    readPath = "UnityFaceFrame0Bake@" + readPath;
                }

                var staticFaceSurface = hasFaceSnapshot && !preserveFaceSkin;
                var meshNode = hierarchyNode;
                Debug.Log(
                    $"[RuntimeFBX] Bind-space skinned geometry: {smr.name}/{geometryLabel}, " +
                    $"verts={vertices.Length}, read={readPath}");

                var fbxMesh = ExportMesh(
                    scene,
                    meshNode,
                    smr.sharedMesh,
                    vertices,
                    normals,
                    uvs,
                    subMeshIndices,
                    subMeshTopology,
                    smr.sharedMaterials,
                    textureFolder,
                    materialCache,
                    hasFaceSnapshot || IsFaceCloseRenderer(smr) ? smr : null,
                    blendShapeChannels,
                    faceSnapshot?.shapeTargets);

                if (fbxMesh != null && fbxMesh.GetControlPointsCount() > 0)
                {
                    // Facial control points were evaluated in Unity's correct
                    // face frame; writing the incompatible secondary-rig skin
                    // clusters would transform them a second time in Blender.
                    if (staticFaceSurface)
                    {
                        Debug.Log(
                            $"[RuntimeFBX] facial mesh emitted static (Unity frame-0 aligned), " +
                            $"no skin clusters: {smr.name}/{geometryLabel}");
                    }
                    else
                    {
                        try
                        {
                            ExportSkin(scene, smr, fbxMesh, meshNode, nodes);
                        }
                        catch (Exception ex)
                        {
                            // Keep the readable geometry in the FBX even if this
                            // Unity build exposes neither variable nor fixed skin
                            // weight streams. Missing skin is diagnosable; dropping
                            // the entire hair mesh is not an acceptable fallback.
                            Debug.LogWarning(
                                $"[RuntimeFBX] Geometry kept but skin omitted for " +
                                $"{smr.name}/{geometryLabel}: {ex.Message}");
                        }
                    }
                }
                else if (fbxMesh != null)
                {
                    Debug.LogWarning(
                        $"[RuntimeFBX] Empty control points for {smr.name}/{geometryLabel}; skin skipped.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuntimeFBX] Skinned mesh skipped: {smr.name}: {ex.Message}");
            }
            finally
            {
                if (bakeReadback != null)
                    Object.Destroy(bakeReadback);
            }
            yield return null;
        }

        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var renderer = mf.GetComponent<MeshRenderer>();
            if (mf.sharedMesh == null || renderer == null || !renderer.enabled ||
                !renderer.gameObject.activeInHierarchy ||
                !nodes.TryGetValue(mf.transform, out var node))
                continue;
            Mesh readableGeometry = null;
            try
            {
                var geometry = mf.sharedMesh;
                var sharedMaterials = renderer.sharedMaterials;
                if (!geometry.isReadable)
                {
                    readableGeometry = ReadStaticMeshBuffers(geometry);
                    geometry = readableGeometry;
                    Debug.Log($"[RuntimeFBX] Runtime-readable static geometry: " +
                              $"{mf.name}/{mf.sharedMesh.name}, verts={geometry.vertexCount}");
                }

                if (geometry.vertexCount > 0)
                {
                    if (!TryReadMeshArrays(
                            geometry,
                            out var vertices,
                            out var normals,
                            out var uvs,
                            out var subMeshIndices,
                            out var subMeshTopology))
                    {
                        if (requireStageMeshes) throw new InvalidOperationException("无法读取舞台网格：" + mf.name);
                        Debug.LogWarning($"[RuntimeFBX] Skipping unreadable static mesh: {mf.name}");
                    }
                    else
                    {
                        ExportMesh(
                            scene,
                            node,
                            geometry,
                            vertices,
                            normals,
                            uvs,
                            subMeshIndices,
                            subMeshTopology,
                            sharedMaterials,
                            textureFolder,
                            materialCache);
                    }
                }
                else
                {
                    if (requireStageMeshes) throw new InvalidOperationException("舞台网格为空：" + mf.name);
                    Debug.LogWarning($"[RuntimeFBX] Skipping empty static mesh after readback: {mf.name}");
                }
            }
            catch (Exception ex)
            {
                if (requireStageMeshes) throw new InvalidOperationException($"舞台网格 {mf.name} 导出失败", ex);
                // A decorative static helper must not invalidate the complete
                // skinned character export.
                Debug.LogWarning($"[RuntimeFBX] Static mesh skipped: {mf.name}: {ex.Message}");
            }
            finally
            {
                if (readableGeometry != null)
                    Object.Destroy(readableGeometry);
            }
            yield return null;
        }
    }

    static Mesh ReadStaticMeshBuffers(Mesh source)
    {
        // Scene bundles release their CPU data after graphics upload. Copy the
        // real vertex/index streams and let MeshData decode the vertex layout.
        var copy = new Mesh { name = source.name + "_RuntimeReadable" };
        const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
        try
        {
            copy.SetVertexBufferParams(source.vertexCount, source.GetVertexAttributes());
            for (var stream = 0; stream < source.vertexBufferCount; stream++)
            {
                using var vertices = source.GetVertexBuffer(stream);
                var read = AsyncGPUReadback.Request(vertices);
                read.WaitForCompletion();
                if (read.hasError) throw new InvalidOperationException("GPU 顶点缓冲读取失败：" + source.name);
                var data = read.GetData<byte>();
                var bytes = checked(source.vertexCount * source.GetVertexBufferStride(stream));
                if (source.GetVertexBufferStride(stream) != copy.GetVertexBufferStride(stream) || data.Length < bytes)
                    throw new InvalidOperationException("GPU 顶点布局与舞台网格不一致：" + source.name);
                copy.SetVertexBufferData(data, 0, 0, bytes, stream, flags);
            }
            using var indices = source.GetIndexBuffer();
            var indexRead = AsyncGPUReadback.Request(indices);
            indexRead.WaitForCompletion();
            if (indexRead.hasError) throw new InvalidOperationException("GPU 索引缓冲读取失败：" + source.name);
            var subMeshes = new SubMeshDescriptor[source.subMeshCount];
            var indexCount = 0;
            for (var i = 0; i < subMeshes.Length; i++)
            {
                subMeshes[i] = source.GetSubMesh(i);
                indexCount = Math.Max(indexCount, subMeshes[i].indexStart + subMeshes[i].indexCount);
            }
            copy.SetIndexBufferParams(indexCount, source.indexFormat);
            if (source.indexFormat == IndexFormat.UInt16)
                copy.SetIndexBufferData(indexRead.GetData<ushort>(), 0, 0, indexCount, flags);
            else
                copy.SetIndexBufferData(indexRead.GetData<uint>(), 0, 0, indexCount, flags);
            copy.SetSubMeshes(subMeshes, flags);
            copy.bounds = source.bounds;
            return copy;
        }
        catch
        {
            Object.Destroy(copy);
            throw;
        }
    }

    static int ApplyExportFaceRigFollowers(GameObject root)
    {
        if (root == null)
            return 0;
        var followers = root.GetComponentsInChildren<PrismFaceRigFollower>(true);
        var applied = 0;
        foreach (var follower in followers)
        {
            if (follower == null)
                continue;
            try
            {
                // Ensure the component is enabled: export clones may inherit a
                // disabled state from a prior restore path.
                follower.enabled = true;
                follower.ApplyNow();
                applied++;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuntimeFBX] Face rig follower failed on {follower.name}: {ex.Message}");
            }
        }

        // Also drive the older bone-group follower if present.
        var boneFollowers = root.GetComponentsInChildren<PrismFaceBoneFollower>(true);
        foreach (var follower in boneFollowers)
        {
            if (follower == null)
                continue;
            try
            {
                follower.enabled = true;
                follower.ApplyNow();
                applied++;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuntimeFBX] Face bone follower failed on {follower.name}: {ex.Message}");
            }
        }
        return applied;
    }

    /// <summary>
    /// After the face rig is world-glued to body Head, bake a rest-local under
    /// body Head and reparent face_boneGp there (world-stay). Used only when
    /// animation is not being written, or after curves are already absolute
    /// locals that will be rewritten — currently unused in the main path.
    /// </summary>
    static bool ReparentFaceRigUnderBodyHead(GameObject root)
    {
        if (root == null)
            return false;
        var bodyHead = FindBodyHeadBone(root);
        if (bodyHead == null)
            return false;

        Transform faceGroup = null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || string.IsNullOrEmpty(t.name))
                continue;
            if (t.name.IndexOf("face_bone", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (IsUnderFaceRig(t) || t == bodyHead)
            {
                faceGroup = t;
                // Prefer the highest face_bone* group under the face rig.
                break;
            }
        }

        // Prefer the outermost face_boneGp.
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || string.IsNullOrEmpty(t.name))
                continue;
            if (t.name.IndexOf("face_boneGp", StringComparison.OrdinalIgnoreCase) < 0 &&
                t.name.IndexOf("face_bonegp", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            faceGroup = t;
            break;
        }

        if (faceGroup == null || faceGroup == bodyHead)
            return false;
        if (faceGroup.IsChildOf(bodyHead) && faceGroup.parent == bodyHead)
            return false;

        faceGroup.SetParent(bodyHead, true);
        return true;
    }

    static Transform FindBodyHeadBone(GameObject root)
    {
        if (root == null)
            return null;
        Transform best = null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || !t.name.Equals("Head", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsUnderFaceRig(t))
                continue;
            best = t;
            if (t.parent != null &&
                t.parent.name.IndexOf("Neck", StringComparison.OrdinalIgnoreCase) >= 0)
                return t;
        }
        // Export name collision may have left the humanoid head as Head_1.
        if (best == null)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || IsUnderFaceRig(t))
                    continue;
                if (t.name.Equals("Head_1", StringComparison.OrdinalIgnoreCase) ||
                    t.name.Equals("Head_2", StringComparison.OrdinalIgnoreCase))
                {
                    best = t;
                    break;
                }
            }
        }
        return best;
    }

    static bool TryReadSkinnedGeometry(
        SkinnedMeshRenderer smr,
        out string geometryLabel,
        out Vector3[] vertices,
        out Vector3[] normals,
        out Vector2[] uvs,
        out int[][] subMeshIndices,
        out MeshTopology[] subMeshTopology,
        out Mesh bakeReadback,
        out string readPath)
    {
        geometryLabel = smr != null && smr.sharedMesh != null ? smr.sharedMesh.name : "?";
        vertices = null;
        normals = null;
        uvs = null;
        subMeshIndices = null;
        subMeshTopology = null;
        bakeReadback = null;
        readPath = null;

        var shared = smr.sharedMesh;
        if (shared == null || shared.vertexCount <= 0)
            return false;

        // Prefer authored bind-space buffers. Some hair AssetBundle meshes have
        // no CPU copy and throw on AcquireReadOnlyMeshData in Player.
        try
        {
            if (TryReadMeshArrays(shared, out vertices, out normals, out uvs, out subMeshIndices, out subMeshTopology))
            {
                readPath = shared.isReadable ? "sharedMesh" : "MeshData";
                return true;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning(
                $"[RuntimeFBX] MeshData read failed for {smr.name}/{shared.name}: {ex.Message}; " +
                "trying BakeMesh at current bind pose.");
        }

        // Bones are already at the authored bind pose before ExportMeshes runs.
        // BakeMesh at bind pose recovers the same bind-space positions Unity
        // would skin, as a readable temporary mesh.
        try
        {
            bakeReadback = new Mesh { name = shared.name + "_BindBake" };
            smr.BakeMesh(bakeReadback, true);
            if (!TryReadMeshArrays(
                    bakeReadback,
                    out vertices,
                    out normals,
                    out uvs,
                    out subMeshIndices,
                    out subMeshTopology))
                return false;

            // BakeMesh can drop submesh splits; fall back to a single tris list.
            if ((subMeshIndices == null || subMeshIndices.Length == 0) &&
                bakeReadback.triangles != null &&
                bakeReadback.triangles.Length >= 3)
            {
                subMeshIndices = new[] { bakeReadback.triangles };
                subMeshTopology = new[] { MeshTopology.Triangles };
            }

            readPath = "BakeMesh@bind";
            geometryLabel = bakeReadback.name;
            Debug.Log(
                $"[RuntimeFBX] Runtime-readable skinned geometry via BakeMesh: " +
                $"{smr.name}/{shared.name}, verts={vertices.Length}");
            return vertices != null && vertices.Length > 0;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[RuntimeFBX] BakeMesh readback failed for {smr.name}: {ex.Message}");
            if (bakeReadback != null)
            {
                Object.Destroy(bakeReadback);
                bakeReadback = null;
            }
            return false;
        }
    }

    static bool TryReadMeshArrays(
        Mesh mesh,
        out Vector3[] vertices,
        out Vector3[] normals,
        out Vector2[] uvs,
        out int[][] subMeshIndices,
        out MeshTopology[] subMeshTopology)
    {
        vertices = null;
        normals = null;
        uvs = null;
        subMeshIndices = null;
        subMeshTopology = null;
        if (mesh == null || mesh.vertexCount <= 0)
            return false;

        // AssetBundle meshes frequently have Read/Write disabled. The regular
        // mesh.vertices/uv/triangles properties then return no data in Player.
        // AcquireReadOnlyMeshData reads the imported CPU/GPU backing store
        // without changing the asset or requiring Read/Write to be enabled.
        using (var meshDataArray = Mesh.AcquireReadOnlyMeshData(mesh))
        {
            var meshData = meshDataArray[0];
            if (meshData.vertexCount == 0)
                return false;

            using (var nativeVertices = new NativeArray<Vector3>(
                       meshData.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                meshData.GetVertices(nativeVertices);
                vertices = nativeVertices.ToArray();
            }

            if (meshData.HasVertexAttribute(VertexAttribute.Normal))
            {
                using (var nativeNormals = new NativeArray<Vector3>(
                           meshData.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    meshData.GetNormals(nativeNormals);
                    normals = nativeNormals.ToArray();
                }
            }

            if (meshData.HasVertexAttribute(VertexAttribute.TexCoord0))
            {
                using (var nativeUvs = new NativeArray<Vector2>(
                           meshData.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    meshData.GetUVs(0, nativeUvs);
                    uvs = nativeUvs.ToArray();
                }
            }

            subMeshIndices = new int[meshData.subMeshCount][];
            subMeshTopology = new MeshTopology[meshData.subMeshCount];
            for (var sub = 0; sub < meshData.subMeshCount; sub++)
            {
                var descriptor = meshData.GetSubMesh(sub);
                subMeshTopology[sub] = descriptor.topology;
                using (var nativeIndices = new NativeArray<int>(
                           descriptor.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
                {
                    meshData.GetIndices(nativeIndices, sub, true);
                    subMeshIndices[sub] = nativeIndices.ToArray();
                }
            }
        }

        return vertices != null && vertices.Length > 0;
    }

    static bool IsExportable(SkinnedMeshRenderer smr)
    {
        return smr != null && smr.sharedMesh != null && smr.sharedMesh.vertexCount > 0 &&
               smr.enabled && smr.gameObject.activeInHierarchy;
    }

    static bool IsFaceDetailRenderer(SkinnedMeshRenderer smr)
    {
        if (smr == null || smr.sharedMesh == null || IsFaceCloseRenderer(smr))
            return false;

        var key = (smr.gameObject.name + " " + smr.sharedMesh.name).ToLowerInvariant();
        var facialWords = new[]
        {
            "faceline", "faceop", "eyebrow", "eyelash", "eyesclera",
            "eyepattern", "eyeball", "mouthline", "mouth_inner", "mouth_hole", "teeth", "tongue",
            "noseline", "glass", "glasses", "megane", "goggle",
            "spectacle", "eyewear", "眼镜", "眼鏡"
        };
        if (facialWords.Any(word => key.Contains(word)))
            return true;

        // Names are not reliable for imported accessories.  A renderer whose
        // weights include the dedicated face rig is a facial detail even when
        // its GameObject was given an opaque asset name.
        if (smr.bones != null)
        {
            foreach (var bone in smr.bones)
            {
                if (bone == null)
                    continue;
                if (IsUnderFaceRig(bone))
                    return true;
                var boneName = bone.name.ToLowerInvariant();
                if (boneName == "eye_l" || boneName == "eye_r" ||
                    boneName == "eye_brow_l" || boneName == "eye_brow_r" ||
                    boneName == "mouth" || boneName == "nose" ||
                    boneName == "chin" || boneName.Contains("tongue") ||
                    boneName.Contains("teeth") || boneName.Contains("eyelash") ||
                    boneName.Contains("megane") || boneName.Contains("glass"))
                    return true;
            }
        }
        return false;
    }

    static Dictionary<SkinnedMeshRenderer, FaceGeometrySnapshot>
        CaptureFaceGeometrySnapshots(GameObject root)
    {
        var result = new Dictionary<SkinnedMeshRenderer, FaceGeometrySnapshot>();
        if (root == null)
            return result;

        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!IsExportable(smr) || (!IsFaceCloseRenderer(smr) && !IsFaceDetailRenderer(smr)))
                continue;

            Mesh baked = null;
            float[] baseShapeWeights = null;
            try
            {
                if (smr.sharedMesh.blendShapeCount > 0)
                {
                    // The aligned base mesh must not already include the
                    // expression offsets that FBX writes as separate shapes.
                    baseShapeWeights = new float[smr.sharedMesh.blendShapeCount];
                    for (var i = 0; i < baseShapeWeights.Length; i++)
                    {
                        baseShapeWeights[i] = smr.GetBlendShapeWeight(i);
                        smr.SetBlendShapeWeight(i, 0f);
                    }
                }
                baked = new Mesh { name = smr.name + "_FaceFrame0Bake" };
                smr.BakeMesh(baked, true);
                if (!TryReadMeshArrays(
                        baked,
                        out var localVertices,
                        out var localNormals,
                        out _,
                        out _,
                        out _))
                    continue;

                if (localVertices == null || localVertices.Length != smr.sharedMesh.vertexCount)
                {
                    Debug.LogWarning(
                        $"[RuntimeFBX] Face frame-0 bake skipped for {smr.name}: " +
                        $"bakedVerts={localVertices?.Length ?? 0}, " +
                        $"sourceVerts={smr.sharedMesh.vertexCount}");
                    continue;
                }

                var localToWorld = smr.transform.localToWorldMatrix;
                var worldVertices = new Vector3[localVertices.Length];
                var worldNormals = localNormals != null &&
                                   localNormals.Length == localVertices.Length
                    ? new Vector3[localNormals.Length]
                    : null;
                for (var i = 0; i < localVertices.Length; i++)
                {
                    worldVertices[i] = localToWorld.MultiplyPoint3x4(localVertices[i]);
                    if (worldNormals != null)
                        worldNormals[i] = localToWorld.MultiplyVector(localNormals[i]).normalized;
                }

                result[smr] = new FaceGeometrySnapshot
                {
                    worldVertices = worldVertices,
                    worldNormals = worldNormals,
                    meshToWorld = localToWorld,
                    shapeTargets = CaptureFaceShapeTargets(smr, baked)
                };
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"[RuntimeFBX] Face frame-0 bake failed for {smr.name}: {ex.Message}");
            }
            finally
            {
                if (baseShapeWeights != null)
                    for (var i = 0; i < baseShapeWeights.Length; i++)
                        smr.SetBlendShapeWeight(i, baseShapeWeights[i]);
                if (baked != null)
                    Object.Destroy(baked);
            }
        }

        Debug.Log($"[RuntimeFBX] Captured Unity face-frame geometry: {result.Count} detail meshes");
        return result;
    }

    static (Vector3[] vertices, Vector3[] normals)[] CaptureFaceShapeTargets(SkinnedMeshRenderer renderer, Mesh scratch)
    {
        var count = renderer.sharedMesh.blendShapeCount;
        if (count == 0) return null;
        var targets = new (Vector3[] vertices, Vector3[] normals)[count];
        for (var i = 0; i < count; i++)
        {
            // Bake through the same skin pose as the base mesh. Raw authored
            // deltas belong to the source bind space, before the face rig rolls.
            renderer.SetBlendShapeWeight(i, 100f);
            try
            {
                renderer.BakeMesh(scratch, true);
                if (scratch.vertexCount != renderer.sharedMesh.vertexCount)
                    throw new InvalidOperationException("Face shape vertex count differs: " + renderer.name);
                targets[i] = (scratch.vertices, scratch.normals);
            }
            finally { renderer.SetBlendShapeWeight(i, 0f); }
        }
        return targets;
    }

    static bool IsFaceCloseRenderer(SkinnedMeshRenderer smr)
    {
        if (smr == null || smr.sharedMesh == null)
            return false;

        var key = (smr.gameObject.name + " " + smr.sharedMesh.name).ToLowerInvariant();
        return key.Contains("face_close");
    }

    static FbxMesh ExportMesh(
        FbxScene scene,
        FbxNode node,
        Mesh mesh,
        Vector3[] vertices,
        Vector3[] normals,
        Vector2[] uvs,
        int[][] subMeshIndices,
        MeshTopology[] subMeshTopology,
        Material[] materials,
        string textureFolder,
        Dictionary<Material, FbxSurfaceMaterial> materialCache,
        SkinnedMeshRenderer blendShapeRenderer = null,
        Dictionary<SkinnedMeshRenderer, Dictionary<int, FbxBlendShapeChannel>> blendShapeChannels = null,
        (Vector3[] vertices, Vector3[] normals)[] shapeTargets = null)
    {
        if (mesh == null || vertices == null || vertices.Length == 0)
            return null;

        var fbxMesh = FbxMesh.Create(scene, mesh.name);
        fbxMesh.InitControlPoints(vertices.Length);
        for (var i = 0; i < vertices.Length; i++)
        {
            var v = vertices[i];
            fbxMesh.SetControlPointAt(
                new FbxVector4(v.x * UnitScale, v.y * UnitScale, v.z * UnitScale), i);
        }

        if (fbxMesh.GetLayer(0) == null)
            fbxMesh.CreateLayer();
        var layer = fbxMesh.GetLayer(0);

        if (normals != null && normals.Length == vertices.Length)
        {
            var normalElement = FbxLayerElementNormal.Create(fbxMesh, "Normals");
            normalElement.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
            normalElement.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
            var direct = normalElement.GetDirectArray();
            foreach (var n in normals)
                direct.Add(new FbxVector4(n.x, n.y, n.z));
            layer.SetNormals(normalElement);
        }

        if (uvs != null && uvs.Length == vertices.Length)
        {
            var uvElement = FbxLayerElementUV.Create(fbxMesh, "UVSet0");
            uvElement.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
            uvElement.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
            var direct = uvElement.GetDirectArray();
            foreach (var uv in uvs)
                direct.Add(new FbxVector2(uv.x, uv.y));
            layer.SetUVs(uvElement, FbxLayerElement.EType.eTextureDiffuse);
        }

        var materialCount = Mathf.Max(1, materials != null ? materials.Length : 0);
        for (var i = 0; i < materialCount; i++)
        {
            var material = materials != null && i < materials.Length ? materials[i] : null;
            node.AddMaterial(GetOrCreateMaterial(
                scene, material, textureFolder, materialCache));
        }

        if (subMeshIndices != null)
        {
            for (var sub = 0; sub < subMeshIndices.Length; sub++)
            {
                if (subMeshTopology != null &&
                    sub < subMeshTopology.Length &&
                    subMeshTopology[sub] != MeshTopology.Triangles)
                    continue;
                var indices = subMeshIndices[sub];
                if (indices == null)
                    continue;
                var materialIndex = Mathf.Clamp(sub, 0, materialCount - 1);
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    fbxMesh.BeginPolygon(materialIndex);
                    fbxMesh.AddPolygon(indices[i]);
                    fbxMesh.AddPolygon(indices[i + 1]);
                    fbxMesh.AddPolygon(indices[i + 2]);
                    fbxMesh.EndPolygon();
                }
            }
        }

        ExportBlendShapes(
            scene, fbxMesh, mesh, vertices, normals,
            blendShapeRenderer,
            blendShapeChannels, shapeTargets);
        node.SetNodeAttribute(fbxMesh);
        node.SetShadingMode(FbxNode.EShadingMode.eTextureShading);
        return fbxMesh;
    }

    static void ExportBlendShapes(
        FbxScene scene,
        FbxMesh fbxMesh,
        Mesh mesh,
        Vector3[] baseVertices,
        Vector3[] baseNormals,
        SkinnedMeshRenderer renderer,
        Dictionary<SkinnedMeshRenderer, Dictionary<int, FbxBlendShapeChannel>> blendShapeChannels,
        (Vector3[] vertices, Vector3[] normals)[] shapeTargets)
    {
        if (renderer == null || mesh == null || (shapeTargets == null && !mesh.isReadable) ||
            mesh.blendShapeCount <= 0 || baseVertices == null ||
            baseVertices.Length != mesh.vertexCount)
            return;

        try
        {
            var blendShape = FbxBlendShape.Create(scene, mesh.name + "_BlendShape");
            fbxMesh.AddDeformer(blendShape);
            Dictionary<int, FbxBlendShapeChannel> channelsForRenderer = null;
            if (blendShapeChannels != null)
            {
                channelsForRenderer = new Dictionary<int, FbxBlendShapeChannel>();
                blendShapeChannels[renderer] = channelsForRenderer;
            }
            var deltaVertices = new Vector3[mesh.vertexCount];
            var deltaNormals = new Vector3[mesh.vertexCount];
            var deltaTangents = new Vector3[mesh.vertexCount];

            for (var shapeIndex = 0; shapeIndex < mesh.blendShapeCount; shapeIndex++)
            {
                var shapeName = mesh.GetBlendShapeName(shapeIndex);
                var frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
                if (frameCount <= 0)
                    continue;

                var channel = FbxBlendShapeChannel.Create(scene, shapeName);
                blendShape.AddBlendShapeChannel(channel);
                if (channelsForRenderer != null)
                    channelsForRenderer[shapeIndex] = channel;
                channel.DeformPercent.Set(renderer.GetBlendShapeWeight(shapeIndex));

                // Blender imports one target per channel. Use the baked 100%
                // target when the facial base was baked through the rig.
                if (shapeTargets == null)
                {
                    mesh.GetBlendShapeFrameVertices(shapeIndex, frameCount - 1,
                        deltaVertices, deltaNormals, deltaTangents);
                }
                var shape = FbxShape.Create(scene, shapeName);
                shape.InitControlPoints(baseVertices.Length);
                for (var vertex = 0; vertex < baseVertices.Length; vertex++)
                {
                    var value = shapeTargets != null ? shapeTargets[shapeIndex].vertices[vertex] :
                        baseVertices[vertex] + deltaVertices[vertex];
                    shape.SetControlPointAt(new FbxVector4(
                        value.x * UnitScale,
                        value.y * UnitScale,
                        value.z * UnitScale), vertex);
                }

                var targetNormals = shapeTargets?[shapeIndex].normals;
                if (baseNormals != null && baseNormals.Length == baseVertices.Length &&
                    (targetNormals == null || targetNormals.Length == baseVertices.Length))
                {
                    var normalElement = shape.CreateElementNormal();
                    normalElement.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
                    normalElement.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
                    var direct = normalElement.GetDirectArray();
                    for (var vertex = 0; vertex < baseNormals.Length; vertex++)
                    {
                        var value = targetNormals != null ? targetNormals[vertex] :
                            (baseNormals[vertex] + deltaNormals[vertex]).normalized;
                        direct.Add(new FbxVector4(value.x, value.y, value.z));
                    }
                }
                channel.AddTargetShape(shape, 100.0);
                channel.DeformPercent.Set(renderer.GetBlendShapeWeight(shapeIndex));
                if (frameCount > 1)
                    Debug.Log($"[RuntimeFBX] BlendShape '{shapeName}' reduced from {frameCount} in-between targets to one Blender-compatible target");
            }

            Debug.Log($"[RuntimeFBX] BlendShapes: {renderer.name}/{mesh.name} " +
                      $"channels={blendShape.GetBlendShapeChannelCount()}");
        }
        catch (Exception ex)
        {
            // Blend shapes are additive metadata; never lose the complete
            // skinned model because a decorative renderer has malformed data.
            Debug.LogWarning($"[RuntimeFBX] BlendShape export skipped for {renderer.name}: {ex.Message}");
        }
    }

    static FbxSurfaceMaterial GetOrCreateMaterial(
        FbxScene scene,
        Material unityMaterial,
        string textureFolder,
        Dictionary<Material, FbxSurfaceMaterial> cache)
    {
        if (unityMaterial != null && cache.TryGetValue(unityMaterial, out var existing))
            return existing;

        var name = unityMaterial != null ? unityMaterial.name : "DefaultMaterial";
        var material = FbxSurfaceLambert.Create(scene, name);
        var color = Color.white;
        if (unityMaterial != null)
        {
            if (unityMaterial.HasProperty("_BaseColor"))
                color = unityMaterial.GetColor("_BaseColor");
            else if (unityMaterial.HasProperty("_Color"))
                color = unityMaterial.GetColor("_Color");
        }
        string fileName = null;
        var offset = Vector2.zero;
        var scale = Vector2.one;
        if (unityMaterial != null && !string.IsNullOrEmpty(textureFolder))
        {
            if (unityMaterial.shader.name == "Prism/EyeBall")
            {
                var iris = unityMaterial.GetTexture("_IrisTex");
                fileName = SafeTextureFileName($"{name}__EyeSurface_{iris?.name}.png");
                Directory.CreateDirectory(textureFolder);
                FbxExporter.WriteEyeSurfaceTexture(unityMaterial, Path.Combine(textureFolder, fileName));
                color = Color.white;
            }
            else if (TryFindDiffuseTexture(unityMaterial, out var propertyName, out var texture))
            {
                fileName = SafeTextureFileName($"{name}_{propertyName}_{texture.name}.png");
                offset = unityMaterial.GetTextureOffset(propertyName);
                scale = unityMaterial.GetTextureScale(propertyName);
            }
        }

        material.Diffuse.Set(new FbxDouble3(color.r, color.g, color.b));
        material.DiffuseFactor.Set(1.0);
        material.TransparencyFactor.Set(1.0 - color.a);
        if (fileName != null)
        {
            var absolutePath = Path.Combine(textureFolder, fileName);
            var relativePath = Path.Combine(
                    new DirectoryInfo(textureFolder).Name, fileName)
                .Replace('\\', '/');
            var property = material.FindProperty(FbxSurfaceMaterial.sDiffuse);
            if (property != null && property.IsValid())
            {
                var fbxTexture = FbxFileTexture.Create(material, name + "_Diffuse");
                fbxTexture.SetFileName(absolutePath);
                fbxTexture.SetRelativeFileName(relativePath);
                fbxTexture.SetTextureUse(FbxTexture.ETextureUse.eStandard);
                fbxTexture.SetMappingType(FbxTexture.EMappingType.eUV);
                fbxTexture.SetTranslation(offset.x, offset.y);
                fbxTexture.SetScale(scale.x, scale.y);
                fbxTexture.ConnectDstProperty(property);
            }
        }

        if (unityMaterial != null)
            cache[unityMaterial] = material;
        return material;
    }

    static bool TryFindDiffuseTexture(
        Material material,
        out string propertyName,
        out Texture texture)
    {
        var properties = new[]
        {
            "_BaseMap", "_MainTex", "_BaseTex", "_ColorMap",
            "_ColorTex", "_IrisTex", "_Albedo"
        };
        foreach (var property in properties)
        {
            if (!material.HasProperty(property)) continue;
            var found = material.GetTexture(property);
            if (found == null) continue;
            propertyName = property;
            texture = found;
            return true;
        }
        propertyName = null;
        texture = null;
        return false;
    }

    static string SafeTextureFileName(string value)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value;
    }

    static void ExportSkin(
        FbxScene scene,
        SkinnedMeshRenderer smr,
        FbxMesh mesh,
        FbxNode meshNode,
        Dictionary<Transform, FbxNode> nodes)
    {
        var bones = smr.bones;
        if (bones == null || bones.Length == 0) return;

        // Prefer original sharedMesh weights (bind-pose topology), not any temp mesh.
        // AssetBundle hair commonly has Read/Write disabled, so mesh.boneWeights
        // throws even though AcquireReadOnlyMeshData can read the same skin data.
        var sourceMesh = smr.sharedMesh;
        if (sourceMesh == null) return;
        var weights = ReadBoneWeights(sourceMesh);
        if (weights == null || weights.Length != sourceMesh.vertexCount)
        {
            Debug.LogWarning($"[RuntimeFBX] Missing boneWeights on {smr.name}/{sourceMesh.name}");
            return;
        }

        if (mesh.GetControlPointsCount() != sourceMesh.vertexCount &&
            mesh.GetControlPointsCount() != weights.Length)
        {
            Debug.LogWarning(
                $"[RuntimeFBX] Vertex count mismatch skin vs mesh on {smr.name}: " +
                $"fbx={mesh.GetControlPointsCount()} unity={sourceMesh.vertexCount}");
            return;
        }

        var skin = FbxSkin.Create(scene, smr.name + "_Skin");
        var clusters = new FbxCluster[bones.Length];
        // Standard bind-space path: nodes were authored after ApplyMeshBindPoses,
        // so the mesh bind matrix must be the node's rest to avoid double-skinning.
        var meshBind = meshNode.EvaluateGlobalTransform();
        for (var i = 0; i < bones.Length; i++)
        {
            if (bones[i] == null || !nodes.TryGetValue(bones[i], out var boneNode))
                continue;
            var cluster = FbxCluster.Create(scene, bones[i].name + "_Cluster");
            cluster.SetLink(boneNode);
            cluster.SetLinkMode(FbxCluster.ELinkMode.eNormalize);
            cluster.SetTransformMatrix(meshBind);
            cluster.SetTransformLinkMatrix(boneNode.EvaluateGlobalTransform());
            skin.AddCluster(cluster);
            clusters[i] = cluster;
        }

        var fallbackBone = Array.IndexOf(bones, smr.rootBone);
        if (fallbackBone < 0 || fallbackBone >= clusters.Length || clusters[fallbackBone] == null)
            fallbackBone = Array.FindIndex(clusters, cluster => cluster != null);
        var fallbackCount = 0;
        var weightCount = Mathf.Min(weights.Length, mesh.GetControlPointsCount());
        for (var vertex = 0; vertex < weightCount; vertex++)
        {
            var weight = weights[vertex];
            var total = weight.weight0 + weight.weight1 + weight.weight2 + weight.weight3;
            if (total <= 0.000001f && fallbackBone >= 0)
            {
                AddWeight(clusters, vertex, fallbackBone, 1f);
                fallbackCount++;
                continue;
            }
            AddWeight(clusters, vertex, weight.boneIndex0, weight.weight0);
            AddWeight(clusters, vertex, weight.boneIndex1, weight.weight1);
            AddWeight(clusters, vertex, weight.boneIndex2, weight.weight2);
            AddWeight(clusters, vertex, weight.boneIndex3, weight.weight3);
        }
        if (fallbackCount > 0)
            Debug.Log($"[RuntimeFBX] Assigned {fallbackCount} zero-weight vertices on " +
                      $"{smr.name} to {(smr.rootBone != null ? smr.rootBone.name : bones[fallbackBone].name)}");
        mesh.AddDeformer(skin);
    }

    static BoneWeight[] ReadBoneWeights(Mesh sourceMesh)
    {
        if (sourceMesh == null || sourceMesh.vertexCount <= 0)
            return null;

        if (sourceMesh.isReadable)
            return sourceMesh.boneWeights;

        try
        {
            var bonesPerVertex = sourceMesh.GetBonesPerVertex();
            var allWeights = sourceMesh.GetAllBoneWeights();
            if (bonesPerVertex.Length != sourceMesh.vertexCount || allWeights.Length == 0)
                return ReadFixedBoneWeightsFromMeshData(sourceMesh);

            var result = new BoneWeight[sourceMesh.vertexCount];
            var weightOffset = 0;
            for (var vertex = 0; vertex < sourceMesh.vertexCount; vertex++)
            {
                var influenceCount = bonesPerVertex[vertex];
                var keepCount = Mathf.Min(4, influenceCount);
                var keptWeight = 0f;
                var converted = new BoneWeight();
                for (var influence = 0; influence < influenceCount; influence++)
                {
                    var value = allWeights[weightOffset + influence];
                    if (influence >= keepCount)
                        continue;

                    switch (influence)
                    {
                        case 0:
                            converted.boneIndex0 = value.boneIndex;
                            converted.weight0 = value.weight;
                            break;
                        case 1:
                            converted.boneIndex1 = value.boneIndex;
                            converted.weight1 = value.weight;
                            break;
                        case 2:
                            converted.boneIndex2 = value.boneIndex;
                            converted.weight2 = value.weight;
                            break;
                        case 3:
                            converted.boneIndex3 = value.boneIndex;
                            converted.weight3 = value.weight;
                            break;
                    }
                    keptWeight += value.weight;
                }

                if (keptWeight > 0.000001f)
                {
                    var scale = 1f / keptWeight;
                    converted.weight0 *= scale;
                    converted.weight1 *= scale;
                    converted.weight2 *= scale;
                    converted.weight3 *= scale;
                }

                result[vertex] = converted;
                weightOffset += influenceCount;
            }

            Debug.Log(
                $"[RuntimeFBX] Read non-readable skin weights: " +
                $"{sourceMesh.name}, vertices={result.Length}, influences={allWeights.Length}");
            return result;
        }
        catch (Exception ex)
        {
            Debug.LogWarning(
                $"[RuntimeFBX] Variable skin-weight readback failed for '{sourceMesh.name}': {ex.Message}; " +
                "trying fixed BlendWeight/BlendIndices vertex streams.");
            return ReadFixedBoneWeightsFromMeshData(sourceMesh);
        }
    }

    static BoneWeight[] ReadFixedBoneWeightsFromMeshData(Mesh sourceMesh)
    {
        using var meshDataArray = Mesh.AcquireReadOnlyMeshData(sourceMesh);
        var meshData = meshDataArray[0];
        if (!meshData.HasVertexAttribute(VertexAttribute.BlendWeight) ||
            !meshData.HasVertexAttribute(VertexAttribute.BlendIndices))
        {
            Debug.LogWarning(
                $"[RuntimeFBX] No readable skin-weight streams on '{sourceMesh.name}'");
            return null;
        }

        var weightStream = meshData.GetVertexAttributeStream(VertexAttribute.BlendWeight);
        var indexStream = meshData.GetVertexAttributeStream(VertexAttribute.BlendIndices);
        var weightStride = meshData.GetVertexBufferStride(weightStream);
        var indexStride = meshData.GetVertexBufferStride(indexStream);
        var weightOffset = meshData.GetVertexAttributeOffset(VertexAttribute.BlendWeight);
        var indexOffset = meshData.GetVertexAttributeOffset(VertexAttribute.BlendIndices);
        var weightFormat = meshData.GetVertexAttributeFormat(VertexAttribute.BlendWeight);
        var indexFormat = meshData.GetVertexAttributeFormat(VertexAttribute.BlendIndices);
        var weightDimension = Mathf.Min(4,
            meshData.GetVertexAttributeDimension(VertexAttribute.BlendWeight));
        var indexDimension = Mathf.Min(4,
            meshData.GetVertexAttributeDimension(VertexAttribute.BlendIndices));
        var dimension = Mathf.Min(weightDimension, indexDimension);
        var weightElementSize = VertexFormatByteSize(weightFormat);
        var indexElementSize = VertexFormatByteSize(indexFormat);
        if (dimension <= 0 || weightElementSize <= 0 || indexElementSize <= 0)
            return null;

        var weightBytes = meshData.GetVertexData<byte>(weightStream);
        var indexBytes = meshData.GetVertexData<byte>(indexStream);
        var result = new BoneWeight[meshData.vertexCount];
        for (var vertex = 0; vertex < meshData.vertexCount; vertex++)
        {
            var converted = new BoneWeight();
            var total = 0f;
            for (var influence = 0; influence < dimension; influence++)
            {
                var weight = ReadVertexWeight(
                    weightBytes,
                    vertex * weightStride + weightOffset + influence * weightElementSize,
                    weightFormat);
                var bone = ReadVertexIndex(
                    indexBytes,
                    vertex * indexStride + indexOffset + influence * indexElementSize,
                    indexFormat);
                SetBoneWeight(ref converted, influence, bone, weight);
                total += weight;
            }

            if (total > 0.000001f)
            {
                var scale = 1f / total;
                converted.weight0 *= scale;
                converted.weight1 *= scale;
                converted.weight2 *= scale;
                converted.weight3 *= scale;
            }
            result[vertex] = converted;
        }

        Debug.Log(
            $"[RuntimeFBX] Read fixed skin weights from MeshData: {sourceMesh.name}, " +
            $"vertices={result.Length}, dimension={dimension}, " +
            $"weightFormat={weightFormat}, indexFormat={indexFormat}");
        return result;
    }

    static void SetBoneWeight(ref BoneWeight value, int slot, int bone, float weight)
    {
        switch (slot)
        {
            case 0: value.boneIndex0 = bone; value.weight0 = weight; break;
            case 1: value.boneIndex1 = bone; value.weight1 = weight; break;
            case 2: value.boneIndex2 = bone; value.weight2 = weight; break;
            case 3: value.boneIndex3 = bone; value.weight3 = weight; break;
        }
    }

    static int VertexFormatByteSize(VertexAttributeFormat format)
    {
        return format switch
        {
            VertexAttributeFormat.Float32 => 4,
            VertexAttributeFormat.UInt32 => 4,
            VertexAttributeFormat.SInt32 => 4,
            VertexAttributeFormat.Float16 => 2,
            VertexAttributeFormat.UNorm16 => 2,
            VertexAttributeFormat.SNorm16 => 2,
            VertexAttributeFormat.UInt16 => 2,
            VertexAttributeFormat.SInt16 => 2,
            VertexAttributeFormat.UNorm8 => 1,
            VertexAttributeFormat.SNorm8 => 1,
            VertexAttributeFormat.UInt8 => 1,
            VertexAttributeFormat.SInt8 => 1,
            _ => 0,
        };
    }

    static float ReadVertexWeight(
        NativeArray<byte> data,
        int offset,
        VertexAttributeFormat format)
    {
        return format switch
        {
            VertexAttributeFormat.Float32 => BitConverter.Int32BitsToSingle(ReadInt32(data, offset)),
            VertexAttributeFormat.Float16 => HalfToFloat(ReadUInt16(data, offset)),
            VertexAttributeFormat.UNorm8 => data[offset] / 255f,
            VertexAttributeFormat.UNorm16 => ReadUInt16(data, offset) / 65535f,
            VertexAttributeFormat.SNorm8 => Mathf.Max(-1f, (sbyte)data[offset] / 127f),
            VertexAttributeFormat.SNorm16 => Mathf.Max(-1f, (short)ReadUInt16(data, offset) / 32767f),
            _ => 0f,
        };
    }

    static int ReadVertexIndex(
        NativeArray<byte> data,
        int offset,
        VertexAttributeFormat format)
    {
        return format switch
        {
            VertexAttributeFormat.UInt8 => data[offset],
            VertexAttributeFormat.SInt8 => (sbyte)data[offset],
            VertexAttributeFormat.UInt16 => ReadUInt16(data, offset),
            VertexAttributeFormat.SInt16 => (short)ReadUInt16(data, offset),
            VertexAttributeFormat.UInt32 => ReadInt32(data, offset),
            VertexAttributeFormat.SInt32 => ReadInt32(data, offset),
            _ => 0,
        };
    }

    static ushort ReadUInt16(NativeArray<byte> data, int offset)
    {
        return (ushort)(data[offset] | (data[offset + 1] << 8));
    }

    static int ReadInt32(NativeArray<byte> data, int offset)
    {
        return data[offset] |
               (data[offset + 1] << 8) |
               (data[offset + 2] << 16) |
               (data[offset + 3] << 24);
    }

    static float HalfToFloat(ushort value)
    {
        var sign = (uint)(value & 0x8000) << 16;
        var exponent = (uint)(value >> 10) & 0x1f;
        var mantissa = (uint)value & 0x3ff;
        uint bits;
        if (exponent == 0)
        {
            if (mantissa == 0)
                bits = sign;
            else
            {
                exponent = 1;
                while ((mantissa & 0x400) == 0)
                {
                    mantissa <<= 1;
                    exponent--;
                }
                mantissa &= 0x3ff;
                bits = sign | ((exponent + 112) << 23) | (mantissa << 13);
            }
        }
        else if (exponent == 31)
        {
            bits = sign | 0x7f800000 | (mantissa << 13);
        }
        else
        {
            bits = sign | ((exponent + 112) << 23) | (mantissa << 13);
        }
        return BitConverter.Int32BitsToSingle((int)bits);
    }

    static void AddWeight(FbxCluster[] clusters, int vertex, int bone, float weight)
    {
        if (weight <= 0f || bone < 0 || bone >= clusters.Length || clusters[bone] == null)
            return;
        clusters[bone].AddControlPointIndex(vertex, weight);
    }

    static void ExportBindPose(
        FbxScene scene,
        GameObject root,
        Dictionary<Transform, FbxNode> nodes,
        FbxNode armatureNode)
    {
        var included = new HashSet<FbxNode> { nodes[root.transform], armatureNode };
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!IsExportable(smr)) continue;
            if (nodes.TryGetValue(smr.transform, out var meshNode))
                included.Add(meshNode);
            foreach (var bone in smr.bones)
                if (bone != null && nodes.TryGetValue(bone, out var boneNode))
                    included.Add(boneNode);
        }
        // Facial surfaces can be authored on dedicated identity nodes because
        // their Unity renderer hierarchy uses a second rotated Head space. Add
        // every actual mesh node to the bind pose, including those nodes that do
        // not correspond one-to-one with a Unity Transform in `nodes`.
        AddMeshNodesToPose(scene.GetRootNode(), included);
        if (included.Count == 0) return;

        var pose = FbxPose.Create(scene, "BindPose");
        pose.SetIsBindPose(true);
        foreach (var node in included)
            pose.Add(node, new FbxMatrix(node.EvaluateGlobalTransform()));
        scene.AddPose(pose);
    }

    static void AddMeshNodesToPose(FbxNode node, HashSet<FbxNode> included)
    {
        if (node == null) return;
        if (node.GetMesh() != null)
            included.Add(node);
        for (var i = 0; i < node.GetChildCount(); i++)
            AddMeshNodesToPose(node.GetChild(i), included);
    }

    static IEnumerator ExportAnimationRoutine(
        FbxScene scene,
        Dictionary<Transform, FbxNode> nodes,
        AnimationBake bake,
        Transform exportRoot,
        FbxNode armatureNode,
        Dictionary<SkinnedMeshRenderer, Dictionary<int, FbxBlendShapeChannel>> blendShapeChannels = null,
        HashSet<Transform> rigidFaceMeshes = null)
    {
        // Blender treats the sole "Default Take" as the conventional active
        // stack. Keep the original clip name in the description so the FBX
        // remains traceable while importing without an extra take-selection
        // step in DCC tools.
        var stack = FbxAnimStack.Create(scene, "Default Take");
        stack.Description.Set("Baked character animation: " + bake.name + " + secondary bone physics");
        var layer = FbxAnimLayer.Create(scene, "Animation Base Layer");
        stack.AddMember(layer);
        stack.SetLocalTimeSpan(new FbxTimeSpan(
            FbxTime.FromSecondDouble(0),
            FbxTime.FromSecondDouble(bake.length)));
        scene.SetCurrentAnimationStack(stack);

        var tracks = bake.tracks.ToList();
        var total = tracks.Count;
        for (var i = 0; i < tracks.Count; i++)
        {
            var pair = tracks[i];
            var track = pair.Value;
            if (rigidFaceMeshes?.Contains(pair.Key) == true || !nodes.TryGetValue(pair.Key, out var node)) continue;

            // Always write full TRS for every sampled bone. After ApplyMeshBindPoses
            // the node rest is bind pose, while bake samples are absolute locals from
            // the clip — partial channels or missing secondary-bone keys explode in Blender.
            WriteVectorCurves(node.LclTranslation, layer, bake.times,
                track.positions, UnitScale);
            WriteRotationCurves(node.LclRotation, layer, bake.times,
                track.rotations);
            var scaleNode = pair.Key == exportRoot ? armatureNode : node;
            WriteVectorCurves(scaleNode.LclScaling, layer, bake.times,
                track.scales, 1f);

            if (i % 1 == 0 || i == tracks.Count - 1)
            {
                var t = 0.92f + 0.05f * ((i + 1) / (float)Mathf.Max(1, total));
                FbxExporter.ReportProgress(
                    $"写动画曲线 {i + 1}/{total}",
                    t,
                    i + 1,
                    total);
                yield return null;
            }
        }

        var blendShapeCount = 0;
        if (blendShapeChannels != null && bake.blendShapeTracks.Count > 0)
        {
            foreach (var pair in bake.blendShapeTracks)
            {
                if (!blendShapeChannels.TryGetValue(pair.Key, out var channels) ||
                    channels == null)
                    continue;
                var shapes = pair.Value;
                for (var shapeIndex = 0; shapes != null && shapeIndex < shapes.Length; shapeIndex++)
                {
                    var values = shapes[shapeIndex];
                    if (values == null || values.Length != bake.times.Length ||
                        !channels.TryGetValue(shapeIndex, out var channel) ||
                        channel == null)
                        continue;

                    // The FBX default pose and its first animation key must
                    // both reflect the first sample, even if Export was pressed mid-blink.
                    channel.DeformPercent.Set(values[0]);
                    var curve = channel.DeformPercent.GetCurve(layer, true);
                    if (curve == null)
                        continue;
                    curve.KeyModifyBegin();
                    for (var frame = 0; frame < bake.times.Length; frame++)
                    {
                        var time = FbxTime.FromSecondDouble(bake.times[frame]);
                        AddKey(curve, time, values[frame]);
                    }
                    curve.KeyModifyEnd();
                    blendShapeCount++;
                }
            }
        }
        if (blendShapeCount > 0)
            Debug.Log($"[RuntimeFBX] Animated facial blend-shape channels: {blendShapeCount}");
    }

    static void WriteVectorCurves(
        FbxPropertyDouble3 property,
        FbxAnimLayer layer,
        float[] times,
        Vector3[] values,
        float scale)
    {
        var x = property.GetCurve(layer, Globals.FBXSDK_CURVENODE_COMPONENT_X, true);
        var y = property.GetCurve(layer, Globals.FBXSDK_CURVENODE_COMPONENT_Y, true);
        var z = property.GetCurve(layer, Globals.FBXSDK_CURVENODE_COMPONENT_Z, true);
        BeginCurves(x, y, z);
        for (var i = 0; i < times.Length; i++)
        {
            var time = FbxTime.FromSecondDouble(times[i]);
            AddKey(x, time, values[i].x * scale);
            AddKey(y, time, values[i].y * scale);
            AddKey(z, time, values[i].z * scale);
        }
        EndCurves(x, y, z);
    }

    static void WriteRotationCurves(
        FbxPropertyDouble3 property,
        FbxAnimLayer layer,
        float[] times,
        Quaternion[] values)
    {
        var x = property.GetCurve(layer, Globals.FBXSDK_CURVENODE_COMPONENT_X, true);
        var y = property.GetCurve(layer, Globals.FBXSDK_CURVENODE_COMPONENT_Y, true);
        var z = property.GetCurve(layer, Globals.FBXSDK_CURVENODE_COMPONENT_Z, true);
        BeginCurves(x, y, z);
        var previous = values[0].eulerAngles;
        for (var i = 0; i < times.Length; i++)
        {
            var euler = i == 0 ? previous : UnwrapEuler(previous, values[i].eulerAngles);
            var time = FbxTime.FromSecondDouble(times[i]);
            AddKey(x, time, euler.x);
            AddKey(y, time, euler.y);
            AddKey(z, time, euler.z);
            previous = euler;
        }
        EndCurves(x, y, z);
    }

    static Vector3 UnwrapEuler(Vector3 previous, Vector3 current)
    {
        current.x = previous.x + Mathf.DeltaAngle(previous.x, current.x);
        current.y = previous.y + Mathf.DeltaAngle(previous.y, current.y);
        current.z = previous.z + Mathf.DeltaAngle(previous.z, current.z);
        return current;
    }

    static void BeginCurves(params FbxAnimCurve[] curves)
    {
        foreach (var curve in curves) curve.KeyModifyBegin();
    }

    static void EndCurves(params FbxAnimCurve[] curves)
    {
        foreach (var curve in curves) curve.KeyModifyEnd();
    }

    static void AddKey(FbxAnimCurve curve, FbxTime time, float value)
    {
        var index = curve.KeyAdd(time);
        // Every frame is sampled explicitly. Linear keys preserve the sampled
        // local TRS and prevent FBX cubic tangents from overshooting Euler
        // rotation channels between frames (visible as violent bone flips in
        // Blender/Unity when a character turns or bends quickly).
        curve.KeySet(index, time, value, FbxAnimCurveDef.EInterpolationType.eInterpolationLinear);
    }

    static string SafeName(string value)
    {
        if (string.IsNullOrEmpty(value)) return "BakedAnimation";
        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value;
    }
}
#endif

