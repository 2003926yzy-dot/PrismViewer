using UnityEngine;
using UnityEngine.Playables;

namespace PRISM.Interactions
{
    public interface ICharacterHolder
    {
        PRISM.Character Character { get; }
    }

    /// <summary>
    /// Serialized shell for PRISM.Interactions.SpawnCharacter.
    /// The original component owns character creation, face, lip-sync and IK
    /// target references.  For PrismViewer we only need the deserialized IK
    /// target so AnimationPlayer can feed the same target into HumanoidIKEvent.
    /// </summary>
    [SelectionBase]
    [DisallowMultipleComponent]
    public sealed class SpawnCharacter : MonoBehaviour, ICharacterHolder
    {
        [SerializeField] private Transform locater;
        [SerializeField] private PRISM.Character character;
        [SerializeField] private PRISM.HumanoidIKTarget ikTarget;
        [SerializeField] private PlayableDirector director;

        public Transform Locater => locater;
        public PRISM.Character Character => character;
        public PRISM.HumanoidIKTarget IkTarget => ikTarget;
        public PlayableDirector Director => director;
    }
}
