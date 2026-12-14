using System.Collections.Generic;
using UnityEngine;

namespace PRISM
{
    // Serialization-compatible data shells reconstructed from IL2CPP metadata.
    // They intentionally contain no original executable implementation.
    public sealed class SwayBone : MonoBehaviour
    {
        public GameObject root;
        public GameObject atama;
        public GameObject kataL;
        public GameObject kataR;
        public GameObject armL;
        public GameObject armR;
        public GameObject chestL;
        public GameObject chestR;
        public GameObject thighL;
        public GameObject thighR;
        public GameObject spine1;
        public GameObject spine2;
        public GameObject calfL;
        public GameObject calfR;
        public GameObject foreArmL;
        public GameObject foreArmR;
        public GameObject tempAtama;
        public Vector4 groundPlane;
        [SerializeField] Transform[] additionalSearchBone;
        [SerializeField] List<SwayString> listStrings;

        public IReadOnlyList<SwayString> RestoredStrings => listStrings;

        public void RuntimeSetStrings(List<SwayString> values)
        {
            listStrings = values;
        }
    }

}
