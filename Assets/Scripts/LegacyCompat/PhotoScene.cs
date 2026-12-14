using UnityEngine;

namespace PRISM.Interactions
{
    /// <summary>
    /// Serialized shell for PRISM.Interactions.PhotoScene.
    /// Keeps the original HumanoidIKTarget reference available for preview.
    /// </summary>
    public class PhotoScene : MonoBehaviour
    {
        [SerializeField] private int characterId;
        [SerializeField] private int clothId;
        [SerializeField] private PRISM.HumanoidIKTarget humanoidIKTarget;

        public int CharacterId { get => characterId; set => characterId = value; }
        public int ClothId { get => clothId; set => clothId = value; }
        public PRISM.HumanoidIKTarget HumanoidIKTarget => humanoidIKTarget;
    }
}
