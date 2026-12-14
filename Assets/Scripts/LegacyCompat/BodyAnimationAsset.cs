using UnityEngine;

namespace PRISM
{
    // Lives in the PRISM.Legacy asmdef so AssetBundle MonoScripts that reference
    // the original PRISM.Legacy.dll can resolve this compatibility type.
    [PreferBinarySerialization]
    public sealed class BodyAnimationAsset : ScriptableObject
    {
        public AnimationClip clip;
    }
}
