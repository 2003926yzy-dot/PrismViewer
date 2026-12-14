using UnityEngine;
using UnityEngine.Scripting;

namespace PRISM.Scenario
{
    [Preserve]
    public sealed class DummyModel : MonoBehaviour
    {
        [SerializeField] AnimationClip animClip;
        public AnimationClip Clip => animClip;
    }
}
