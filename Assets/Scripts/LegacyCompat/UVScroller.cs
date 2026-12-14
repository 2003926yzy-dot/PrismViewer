using UnityEngine;
using UnityEngine.Scripting;

namespace PRISM
{
    [Preserve]
    public sealed class UVScroller : MonoBehaviour
    {
        [SerializeField] Vector2 _scrollSpeed;
        [SerializeField] bool _isClamp;
        [SerializeField] Vector2 _clampMin;
        [SerializeField] Vector2 _clampMax = Vector2.one;
        [SerializeField] Vector2 _step;

        public Vector2 Speed => _scrollSpeed;
        public bool Continuous => !_isClamp && _step == Vector2.zero;
    }
}
