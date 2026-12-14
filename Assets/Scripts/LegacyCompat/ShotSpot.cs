using UnityEngine;

namespace PRISM.Interactions
{
    /// <summary>
    /// Serialized shell for PRISM.Interactions.ShotSpot.
    /// Keeps the original HumanoidIKTarget reference available for preview.
    /// </summary>
    public class ShotSpot : MonoBehaviour
    {
        [SerializeField] private PRISM.HumanoidIKTarget ikTarget;
        [SerializeField] private Transform temporaryLookAtObject;

        public PRISM.HumanoidIKTarget IkTarget => ikTarget;
        public Transform TemporaryLookAtObject => temporaryLookAtObject;
    }
}
