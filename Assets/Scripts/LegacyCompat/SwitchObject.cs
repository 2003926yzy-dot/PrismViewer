using System;
using UnityEngine;
using UnityEngine.Scripting;

namespace PRISM
{
    [Preserve]
    public sealed class SwitchObject : MonoBehaviour
    {
        public enum Condition { TimeOfDay, Weather, Season, NatureEvent, CultureEvent }

        [Serializable]
        public sealed class SwitchObjectCondition
        {
            public Condition condition;
            public string value;
        }

        [Serializable]
        public sealed class SwitchObjectData
        {
            public SwitchObjectCondition[] conditions;
            public GameObject objectsRoot;
        }

        [SerializeField] SwitchObjectData[] switchObject;
        public SwitchObjectData[] Entries => switchObject;
    }
}
