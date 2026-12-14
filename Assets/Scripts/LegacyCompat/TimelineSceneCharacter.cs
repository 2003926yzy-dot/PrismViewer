using UnityEngine;

namespace PRISM.Interactions
{
    public enum TimelineSceneCharacterPositionType
    {
        Origin = 0,
        Head = 1,
        EyeCenter = 2,
        Nose = 3,
        Mouth = 4,
        Neck = 5,
        LeftHand = 6,
        RightHand = 7,
        Bust = 8,
        Hip = 9,
        LeftFoot = 10,
        RightFoot = 11
    }

    /// <summary>
    /// Serialized shell for PRISM.Interactions.TimelineSceneCharacter.
    /// This keeps the original scene's HumanoidIKTarget reference alive without
    /// executing PRISM's full Timeline/character setup stack.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class TimelineSceneCharacter : MonoBehaviour, ICharacterHolder
    {
        [SerializeField] private Transform locator;
        [SerializeField] private PRISM.Character character;
        [SerializeField] private int charaId;
        [SerializeField] private int hairId;
        [SerializeField] private int clothId;
        [SerializeField] private int[] accessoryIds;
        [SerializeField] private bool isOverrideCustomCasualCostume;
        [SerializeField] private PRISM.HumanoidIKTarget ikTarget;

        public Transform Locator => locator;
        public PRISM.Character Character => character;
        public int CharaId => charaId;
        public int HairId => hairId;
        public int ClothId => clothId;
        public int[] AccessoryIds => accessoryIds;
        public bool IsOverrideCustomCasualCostume => isOverrideCustomCasualCostume;
        public PRISM.HumanoidIKTarget IkTarget => ikTarget;
    }
}
