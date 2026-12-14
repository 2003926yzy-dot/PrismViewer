using UnityEngine;

namespace PRISM
{
    /// <summary>
    /// Compatibility shell for the game's PRISM.HumanoidIKTarget.
    /// Field names intentionally match the original IL2CPP dump so Unity can
    /// deserialize AssetBundle MonoBehaviour data into this project.
    /// </summary>
    public sealed class HumanoidIKTarget : MonoBehaviour
    {
        [Header("Left hand IK")]
        [Range(0f, 1f)]
        [SerializeField] private float weightHandL;
        [SerializeField] private Transform targetTransformHandL;

        [Header("Right hand IK")]
        [Range(0f, 1f)]
        [SerializeField] private float weightHandR;
        [SerializeField] private Transform targetTransformHandR;

        [Header("Left foot IK")]
        [Range(0f, 1f)]
        [SerializeField] private float weightFootL;
        [SerializeField] private Transform targetTransformFootL;

        [Header("Right foot IK")]
        [Range(0f, 1f)]
        [SerializeField] private float weightFootR;
        [SerializeField] private Transform targetTransformFootR;

        [Header("Hip offset IK")]
        [Range(0f, 1f)]
        [SerializeField] private float weightHip;
        [SerializeField] private Transform targetTransformHipOffset;

        [Header("LookAt IK")]
        [Range(0f, 1f)]
        [SerializeField] private float weightLookAt;
        [SerializeField] private Transform targetTransformLookAt;

        [Range(0f, 1f)]
        [SerializeField] private float weightBody;
        [Range(0f, 1f)]
        [SerializeField] private float weightNeck;

        public float WeightHandL { get => weightHandL; set => weightHandL = value; }
        public bool IsHandL => weightHandL > 0f && targetTransformHandL != null;
        public Transform TargetTransformHandL => targetTransformHandL;

        public float WeightHandR { get => weightHandR; set => weightHandR = value; }
        public bool IsHandR => weightHandR > 0f && targetTransformHandR != null;
        public Transform TargetTransformHandR => targetTransformHandR;

        public float WeightFootL { get => weightFootL; set => weightFootL = value; }
        public bool IsFootL => weightFootL > 0f && targetTransformFootL != null;
        public Transform TargetTransformFootL => targetTransformFootL;

        public float WeightFootR { get => weightFootR; set => weightFootR = value; }
        public bool IsFootR => weightFootR > 0f && targetTransformFootR != null;
        public Transform TargetTransformFootR => targetTransformFootR;

        public float WeightHip { get => weightHip; set => weightHip = value; }
        public bool IsHipOffset => weightHip > 0f && targetTransformHipOffset != null;
        public Transform TargetTransformHipOffset => targetTransformHipOffset;

        public float WeightLookAt { get => weightLookAt; set => weightLookAt = value; }
        public bool IsHead => weightLookAt > 0f && targetTransformLookAt != null;
        public Transform TargetTransformLookAt { get => targetTransformLookAt; set => targetTransformLookAt = value; }

        public float WeightBody { get => weightBody; set => weightBody = value; }
        public float WeightNeck { get => weightNeck; set => weightNeck = value; }

        public bool HasAnyActiveTarget =>
            IsHandL || IsHandR || IsFootL || IsFootR || IsHipOffset || IsHead;
    }
}
