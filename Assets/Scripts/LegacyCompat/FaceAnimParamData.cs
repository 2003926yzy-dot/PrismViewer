using System;
using UnityEngine;

namespace PRISM
{
    // Typed fields for FaceAnimParam.AnimParamCurve so AssetBundle / JSON
    // payloads can deserialize when present. Catalog currently has no instances.

    [Serializable]
    public sealed class FaceCustomCurveData
    {
        public bool isMouthShape;
        public bool isEyelidShape;
        public bool isEyebrowShape;
        public AnimationCurve rate;
        public string stateName;
    }

    [Serializable]
    public sealed class FaceAnimParamCurve
    {
        public bool isPreset;
        public Vector3[] positionList;
        public AnimationCurve positionIndex;
        public AnimationCurve Mouth_A;
        public AnimationCurve Mouth_I;
        public AnimationCurve Mouth_U;
        public AnimationCurve Mouth_E;
        public AnimationCurve Mouth_O;
        public AnimationCurve Mouth_SA;
        public AnimationCurve Mouth_SI;
        public AnimationCurve Mouth_SE;
        public AnimationCurve MouthSerious;
        public AnimationCurve MouthShy;
        public AnimationCurve MouthSurprise;
        public AnimationCurve MouthAnger;
        public AnimationCurve EyeLClose;
        public AnimationCurve EyeRClose;
        public AnimationCurve EyeLSmile;
        public AnimationCurve EyeRSmile;
        public AnimationCurve EyeBrowSerious;
        public AnimationCurve EyeBrowSad;
        public AnimationCurve EyeBrowUnique;
        public AnimationCurve EyeBrowUp;
        public AnimationCurve EyeBrowDown;
        public AnimationCurve LipSyncRate;
        public FaceCustomCurveData[] faceCustom;
        [SerializeField] private int _frameRate = 60;

        public int FrameRate
        {
            get => _frameRate > 0 ? _frameRate : 60;
            set => _frameRate = value;
        }
    }

    [PreferBinarySerialization]
    public sealed class FaceAnimParamAsset : ScriptableObject
    {
        public FaceAnimParamCurve animParamCurve;
    }
}