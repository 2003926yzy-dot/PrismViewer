using UnityEngine;

namespace PRISM
{
    public class RootAnimation : MonoBehaviour
    {
        [System.Serializable]
        public class RootCurveData
        {
            public bool root;
            public bool rootScaling;
            public AnimationCurve pos_x;
            public AnimationCurve pos_y;
            public AnimationCurve pos_z;
            public AnimationCurve rot_x;
            public AnimationCurve rot_y;
            public AnimationCurve rot_z;
            public AnimationCurve rot_w;
        }
    }
}
