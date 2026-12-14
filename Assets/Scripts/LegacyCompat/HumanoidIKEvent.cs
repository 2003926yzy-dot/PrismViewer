using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PRISM
{
    /// <summary>
    /// Compatibility implementation for the game's PRISM.HumanoidIKEvent.
    /// It only enables Unity's IK callback when a deserialized game
    /// HumanoidIKTarget is present, because Unity's built-in guessed FootIK
    /// folds these PRISM live clips badly without the original target objects.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Animator))]
    public sealed class HumanoidIKEvent : MonoBehaviour
    {
        private static readonly Quaternion HandBaseRotL = Quaternion.identity;
        private static readonly Quaternion HandBaseRotR = Quaternion.identity;
        private static readonly Quaternion FootBaseRot = Quaternion.identity;

        private Animator animator;
        [SerializeField] private HumanoidIKTarget ikTarget;
        private bool previewActive;
        private string activeTargetPath;

        public HumanoidIKTarget IkTarget { get => ikTarget; set => ikTarget = value; }
        public bool IsPreviewActive => previewActive && HasRealGameTarget;
        public string ActiveTargetPath => activeTargetPath;
        public bool HasRealGameTarget =>
            ikTarget != null && ikTarget.HasAnyActiveTarget && !IsSyntheticPreviewTarget(ikTarget);

        private void Awake() => animator = GetComponent<Animator>();
        private void OnEnable() => animator = GetComponent<Animator>();

        public void Setup(Character character, GameObject target)
        {
            if (character != null)
            {
                animator = character.GetComponent<Animator>();
                if (animator == null)
                    animator = character.GetComponentInChildren<Animator>(true);
            }

            if (animator == null)
                animator = GetComponent<Animator>();

            _setupIKTargets(target != null ? target : gameObject, character != null ? character.CharacterIndex : 0);
            ConfigureForPreview(target != null ? target : gameObject, character != null ? character.CharacterIndex : 0);
        }

        private void _setupIKTargets(GameObject rootObject, int charactorIndex)
        {
            ikTarget = FindBestTarget(rootObject != null ? rootObject : gameObject, charactorIndex);
        }

        public bool ConfigureForPreview(GameObject root, int characterIndex = 0)
        {
            animator = GetComponent<Animator>();
            if (animator == null && root != null)
                animator = root.GetComponentInChildren<Animator>(true);
            if (ikTarget == null || !ikTarget.HasAnyActiveTarget || IsSyntheticPreviewTarget(ikTarget))
                ikTarget = FindBestTarget(root != null ? root : gameObject, characterIndex);

            previewActive = animator != null && animator.avatar != null &&
                            animator.avatar.isValid && animator.avatar.isHuman &&
                            HasRealGameTarget;
            activeTargetPath = ikTarget != null ? GetPath(ikTarget.transform, null) : "<none>";
            enabled = previewActive;

            if (ikTarget != null)
            {
                Debug.Log($"[PrismIK] target='{activeTargetPath}', " +
                          $"handL={ikTarget.IsHandL}:{ikTarget.WeightHandL:F2}, " +
                          $"handR={ikTarget.IsHandR}:{ikTarget.WeightHandR:F2}, " +
                          $"footL={ikTarget.IsFootL}:{ikTarget.WeightFootL:F2}, " +
                          $"footR={ikTarget.IsFootR}:{ikTarget.WeightFootR:F2}, " +
                          $"hip={ikTarget.IsHipOffset}:{ikTarget.WeightHip:F2}, " +
                          $"lookAt={ikTarget.IsHead}:{ikTarget.WeightLookAt:F2}, active={previewActive}");
            }
            else
            {
                Debug.Log("[PrismIK] No HumanoidIKTarget found; game IK disabled");
            }

            return previewActive;
        }

        public void DisablePreview()
        {
            previewActive = false;
            enabled = false;
        }

        /// <summary>
        /// Configure the original PRISM target pass for an offline bake. The
        /// synthetic preview shell points each foot back at itself and must not
        /// be mistaken for game-authored IK on an export clone.
        /// </summary>
        public bool ConfigureForBake(GameObject root, int characterIndex = 0)
        {
            if (IsSyntheticPreviewTarget(ikTarget))
                ikTarget = null;
            var configured = ConfigureForPreview(root, characterIndex);
            if (configured && HasRealGameTarget)
                return true;

            DisablePreview();
            return false;
        }

        /// <summary>
        /// Legacy compatibility helper only. Normal playback never fabricates
        /// targets: a foot bone targeting itself is not game-authored IK data.
        /// </summary>
        public bool EnsurePreviewFootTargets(GameObject root, int characterIndex = 0)
        {
            animator = GetComponent<Animator>();
            if (animator == null && root != null)
                animator = root.GetComponentInChildren<Animator>(true);
            if (animator == null || animator.avatar == null ||
                !animator.avatar.isValid || !animator.avatar.isHuman)
                return false;

            if (HasRealGameTarget)
            {
                previewActive = true;
                enabled = true;
                activeTargetPath = GetPath(ikTarget.transform, null);
                return true;
            }

            var host = root != null ? root : gameObject;
            var existing = host.transform.Find("__PrismPreviewFootIKTarget");
            GameObject go;
            if (existing != null)
                go = existing.gameObject;
            else
            {
                go = new GameObject("__PrismPreviewFootIKTarget");
                go.transform.SetParent(host.transform, false);
            }

            var target = go.GetComponent<HumanoidIKTarget>();
            if (target == null)
                target = go.AddComponent<HumanoidIKTarget>();

            var leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            var rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (leftFoot == null || rightFoot == null)
                return false;

            SetFootTargetsViaSerialized(target, leftFoot, rightFoot);
            ikTarget = target;
            // Keep event disabled: self-bone targets do not improve motion.
            // Do not let a subsequent ConfigureForPreview adopt this shell.
            previewActive = false;
            enabled = false;
            activeTargetPath = GetPath(go.transform, null) + " (shell-only)";
            Debug.Log("[PrismIK] Legacy preview target ignored; no game-authored IK");
            return false;
        }

        static void SetFootTargetsViaSerialized(HumanoidIKTarget target, Transform leftFoot, Transform rightFoot)
        {
            if (target == null) return;
            try
            {
                var t = typeof(HumanoidIKTarget);
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var fL = t.GetField("targetTransformFootL", flags);
                var fR = t.GetField("targetTransformFootR", flags);
                var wL = t.GetField("weightFootL", flags);
                var wR = t.GetField("weightFootR", flags);
                if (fL != null) fL.SetValue(target, leftFoot);
                if (fR != null) fR.SetValue(target, rightFoot);
                if (wL != null) wL.SetValue(target, 0.85f);
                if (wR != null) wR.SetValue(target, 0.85f);
            }
            catch
            {
                // ignore reflection failures
            }
            target.WeightFootL = 0.85f;
            target.WeightFootR = 0.85f;
        }

        static bool IsSyntheticPreviewTarget(HumanoidIKTarget target)
        {
            return target != null &&
                   string.Equals(target.gameObject.name, "__PrismPreviewFootIKTarget",
                       StringComparison.Ordinal);
        }

        private static HumanoidIKTarget FindBestTarget(GameObject root, int characterIndex)
        {
            var referencedTargets = EnumerateReferencedTargets(root)
                .Where(t => t != null)
                .Distinct()
                .ToHashSet();
            var candidates = EnumerateTargets(root)
                .Where(t => t != null && !IsSyntheticPreviewTarget(t))
                .Distinct()
                .Select(t => new
                {
                    Target = t,
                    Score = ScoreTarget(t, characterIndex) + (referencedTargets.Contains(t) ? 1200 : 0),
                    Depth = GetDepth(t.transform)
                })
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Depth)
                .ToList();

            if (candidates.Count == 0)
                return null;

            var best = candidates[0];
            Debug.Log($"[PrismIK] candidates={candidates.Count}, best='{GetPath(best.Target.transform, null)}', score={best.Score}");
            return best.Target;
        }

        private static IEnumerable<HumanoidIKTarget> EnumerateTargets(GameObject root)
        {
            var seen = new HashSet<HumanoidIKTarget>();

            foreach (var target in EnumerateReferencedTargets(root))
                if (target != null && seen.Add(target))
                    yield return target;

            if (root != null)
            {
                foreach (var target in root.GetComponentsInChildren<HumanoidIKTarget>(true))
                    if (target != null && seen.Add(target))
                        yield return target;
            }

            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded)
                    continue;

                GameObject[] roots;
                try
                {
                    roots = scene.GetRootGameObjects();
                }
                catch
                {
                    continue;
                }

                foreach (var sceneRoot in roots)
                {
                    if (sceneRoot == null)
                        continue;
                    foreach (var target in sceneRoot.GetComponentsInChildren<HumanoidIKTarget>(true))
                        if (target != null && seen.Add(target))
                            yield return target;
                }
            }
        }

        private static IEnumerable<HumanoidIKTarget> EnumerateReferencedTargets(GameObject root)
        {
            var fieldNames = new[] { "ikTarget", "humanoidIKTarget" };
            foreach (var behaviour in EnumerateBehaviours(root))
            {
                if (behaviour == null)
                    continue;

                var type = behaviour.GetType();
                foreach (var fieldName in fieldNames)
                {
                    FieldInfo field;
                    try
                    {
                        field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }
                    catch
                    {
                        field = null;
                    }

                    if (field == null || !typeof(HumanoidIKTarget).IsAssignableFrom(field.FieldType))
                        continue;

                    HumanoidIKTarget target;
                    try
                    {
                        target = field.GetValue(behaviour) as HumanoidIKTarget;
                    }
                    catch
                    {
                        target = null;
                    }

                    if (target != null)
                        yield return target;
                }
            }
        }

        private static IEnumerable<MonoBehaviour> EnumerateBehaviours(GameObject root)
        {
            var seen = new HashSet<MonoBehaviour>();

            if (root != null)
            {
                foreach (var behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                    if (behaviour != null && seen.Add(behaviour))
                        yield return behaviour;
            }

            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded)
                    continue;

                GameObject[] roots;
                try
                {
                    roots = scene.GetRootGameObjects();
                }
                catch
                {
                    continue;
                }

                foreach (var sceneRoot in roots)
                {
                    if (sceneRoot == null)
                        continue;
                    foreach (var behaviour in sceneRoot.GetComponentsInChildren<MonoBehaviour>(true))
                        if (behaviour != null && seen.Add(behaviour))
                            yield return behaviour;
                }
            }
        }

        private static int ScoreTarget(HumanoidIKTarget target, int characterIndex)
        {
            if (target == null)
                return int.MinValue;

            var score = 0;
            var name = target.name ?? string.Empty;
            var oneBased = Mathf.Max(0, characterIndex) + 1;
            var exactOneBased = $"HumanoidIKTarget_{oneBased:00}";
            var exactZeroBased = $"HumanoidIKTarget_{Mathf.Max(0, characterIndex):00}";

            if (name.Equals(exactOneBased, StringComparison.OrdinalIgnoreCase))
                score += 1000;
            else if (name.Equals(exactZeroBased, StringComparison.OrdinalIgnoreCase))
                score += 850;
            else if (name.StartsWith("HumanoidIKTarget_", StringComparison.OrdinalIgnoreCase))
                score += 500;
            else if (name.IndexOf("IKTarget", StringComparison.OrdinalIgnoreCase) >= 0)
                score += 250;

            if (target.HasAnyActiveTarget)
                score += 300;
            if (target.IsFootL || target.IsFootR)
                score += 200;
            if (target.IsHandL || target.IsHandR)
                score += 80;
            if (target.gameObject.activeInHierarchy)
                score += 20;

            return score;
        }

        private void OnAnimatorIK(int layerIndex)
        {
            if (!IsPreviewActive || animator == null)
                return;

            // This is the order recovered from the original native methods:
            // _onAnimatorIkHipOffsetAndLegs -> _onAnimatorIkLookAt ->
            // _onAnimatorIkHands.  Keep the split explicit because body IK
            // changes the base pose used by the subsequent goals.
            _onAnimatorIkHipOffsetAndLegs();
            _onAnimatorIkLookAt();
            _onAnimatorIkHands();
        }

        private void OnAnimatorIK() => OnAnimatorIK(0);

        private void _onAnimatorIkHipOffsetAndLegs()
        {
            if (animator == null || ikTarget == null)
                return;

            if (ikTarget.IsHipOffset)
            {
                var weight = Mathf.Clamp01(ikTarget.WeightHip);
                // The game writes the target position into Animator.bodyPosition
                // before solving the feet.  Unity exposes this in world space.
                animator.bodyPosition = Vector3.Lerp(
                    animator.bodyPosition,
                    ikTarget.TargetTransformHipOffset.position,
                    weight);
            }

            ApplyGoal(AvatarIKGoal.LeftFoot, ikTarget.WeightFootL,
                ikTarget.TargetTransformFootL, FootBaseRot, true);
            ApplyGoal(AvatarIKGoal.RightFoot, ikTarget.WeightFootR,
                ikTarget.TargetTransformFootR, FootBaseRot, true);
        }

        private void _onAnimatorIkLookAt()
        {
            if (animator == null || ikTarget == null || !ikTarget.IsHead)
                return;

            animator.SetLookAtWeight(
                Mathf.Clamp01(ikTarget.WeightLookAt),
                Mathf.Clamp01(ikTarget.WeightBody),
                Mathf.Clamp01(ikTarget.WeightNeck),
                0f,
                0.65f);
            animator.SetLookAtPosition(ikTarget.TargetTransformLookAt.position);
        }

        private void _onAnimatorIkHands()
        {
            if (animator == null || ikTarget == null)
                return;

            ApplyGoal(AvatarIKGoal.LeftHand, ikTarget.WeightHandL,
                ikTarget.TargetTransformHandL, HandBaseRotL, false);
            ApplyGoal(AvatarIKGoal.RightHand, ikTarget.WeightHandR,
                ikTarget.TargetTransformHandR, HandBaseRotR, false);
        }

        private void ApplyGoal(
            AvatarIKGoal goal,
            float weight,
            Transform target,
            Quaternion baseRotation,
            bool applyRotation)
        {
            weight = Mathf.Clamp01(weight);
            var active = weight > 0f && target != null;
            animator.SetIKPositionWeight(goal, active ? weight : 0f);
            animator.SetIKRotationWeight(goal, active && applyRotation ? weight : 0f);
            if (!active)
                return;

            animator.SetIKPosition(goal, target.position);
            if (applyRotation)
                animator.SetIKRotation(goal, target.rotation * baseRotation);
        }

        private static int GetDepth(Transform transform)
        {
            var depth = 0;
            for (var t = transform; t != null; t = t.parent)
                depth++;
            return depth;
        }

        private static string GetPath(Transform transform, Transform root)
        {
            if (transform == null) return "<null>";
            if (transform == root) return transform.name;
            var path = transform.name;
            for (var parent = transform.parent; parent != null && parent != root; parent = parent.parent)
                path = parent.name + "/" + path;
            return root != null ? root.name + "/" + path : path;
        }
    }
}
