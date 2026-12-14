using UnityEngine;
using UnityEngine.Scripting;

namespace PRISM
{
    // Serialization binding for reflection planes in the source scene bundles.
    [Preserve]
    public sealed class ReflectionPlane : MonoBehaviour
    {
        public float clipPlaneOffset;
    }
}
