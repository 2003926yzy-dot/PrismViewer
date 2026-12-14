using UnityEngine;

namespace PRISM
{
    /// <summary>
    /// Minimal compatibility shell for PRISM.Character references serialized in
    /// PRISM scene prefabs.  Runtime character logic remains handled by
    /// CharacterLoader/AnimationPlayer; this class only lets AssetBundle object
    /// references bind instead of becoming missing scripts.
    /// </summary>
    [RequireComponent(typeof(Animator))]
    public class Character : MonoBehaviour
    {
        [SerializeField] private Animator _myAnimator;
        [SerializeField] private Animator _faceAnimator;
        [SerializeField] private HumanoidIKEvent _humanoidIKEvent;

        public int CharacterIndex;

        public HumanoidIKEvent HumanoidIKEvent => _humanoidIKEvent;
        public Animator faceAnimator => _faceAnimator;
        public float HeightScale => heightScale;

        // These fields match the original PRISM.Character serialized/runtime
        // state.  Character.OnAnimatorIK is a second IK pass; it is separate
        // from HumanoidIKEvent.OnAnimatorIK in the game.
        [SerializeField] private bool flagNeckControl;
        [SerializeField] private float neckRate = 0.8f;
        [SerializeField] private float neckWeight;
        [SerializeField] private Vector3 neckTarget;
        [SerializeField] private bool flagHandControl;
        [SerializeField] private float heightScale = 1f;
        [SerializeField] private Quaternion handBaseRotL = Quaternion.identity;
        [SerializeField] private Quaternion handBaseRotR = Quaternion.identity;

        private void Awake()
        {
            ResolveAnimators();
        }

        private void OnEnable()
        {
            ResolveAnimators();
        }

        private void ResolveAnimators()
        {
            if (_myAnimator == null)
                _myAnimator = GetComponent<Animator>() ?? GetComponentInChildren<Animator>(true);
            if (_faceAnimator == null)
                _faceAnimator = _myAnimator;
            if (_humanoidIKEvent == null)
                _humanoidIKEvent = GetComponent<HumanoidIKEvent>();
        }

        public Animator GetAnimator()
        {
            ResolveAnimators();
            return _myAnimator;
        }

        public void SetupIK()
        {
            ResolveAnimators();
            if (_humanoidIKEvent == null)
                _humanoidIKEvent = gameObject.AddComponent<HumanoidIKEvent>();
            _humanoidIKEvent.Setup(this, gameObject);
        }

        private void OnAnimatorIK(int layerIndex)
        {
            ResolveAnimators();
            var animator = _myAnimator;
            if (animator == null)
                return;

            if (flagNeckControl)
            {
                var rate = Mathf.Clamp01(neckRate);
                animator.SetLookAtWeight(
                    Mathf.Clamp01(neckWeight),
                    1f - rate,
                    rate,
                    0f,
                    0.65f);
                animator.SetLookAtPosition(neckTarget);
            }

            if (!flagHandControl)
                return;

            ApplyCurrentHand(animator, AvatarIKGoal.LeftHand, HumanBodyBones.LeftHand, handBaseRotL);
            ApplyCurrentHand(animator, AvatarIKGoal.RightHand, HumanBodyBones.RightHand, handBaseRotR);
        }

        private static void ApplyCurrentHand(
            Animator animator,
            AvatarIKGoal goal,
            HumanBodyBones boneId,
            Quaternion baseRotation)
        {
            var hand = animator.GetBoneTransform(boneId);
            if (hand == null)
                return;

            var weight = 1f;
            animator.SetIKPositionWeight(goal, weight);
            animator.SetIKRotationWeight(goal, weight);
            animator.SetIKPosition(goal, hand.position);
            animator.SetIKRotation(goal, hand.rotation * baseRotation);
        }

        public void SetHeightScale(float scale)
        {
            if (!float.IsNaN(scale) && !float.IsInfinity(scale))
                heightScale = scale;
        }

        public void SetNeckIKTarget(
            Vector3 target,
            float weight,
            float rate = 0.8f,
            bool handOn = false)
        {
            neckTarget = target;
            neckWeight = weight;
            neckRate = rate;
            flagNeckControl = true;
            flagHandControl = handOn;
        }

        public void DisableNeckIK()
        {
            flagNeckControl = false;
            flagHandControl = false;
        }
    }
}
