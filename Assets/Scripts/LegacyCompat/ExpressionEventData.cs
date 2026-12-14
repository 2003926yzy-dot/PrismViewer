using System;
using UnityEngine;

namespace PRISM
{
    // Game-compatible shells for ExpressionAndIkController event timelines.
    // Live songs load `{song}_{charId:D2}_exp.json` / TextAsset payloads into this shape.
    // Local catalog currently has no such assets; shells stay ready for deserialize.

    public enum ExpressionMoveType
    {
        OpenEye = 0,
        CloseEye = 1,
        Blink = 2,
        WinkL = 3,
        WinkR = 4,
        OpenEyeSmile = 5,
        CloseEyeSmile = 6,
        BlinkSmile = 7,
        WinkLSmile = 8,
        WinkRSmile = 9,
        EyelidEnd = 10,
        ChangeTarget = 11,
        LeftIKOn = 12,
        LeftIKOff = 13,
        LeftIKAttract = 14,
        LeftIKEnd = 15,
        RightIKOn = 16,
        RightIKOff = 17,
        RightIKAttract = 18,
        RightIKEnd = 19,
        EyebrowNormal = 20,
        EyebrowSad = 21,
        EyebrowSerious = 22,
        EyebrowUnique = 23,
        EyebrowUp = 24,
        EyebrowDown = 25,
        EyebrowEnd = 26,
        EyebrowAddNone = 27,
        EyebrowAddUp = 28,
        EyebrowAddDown = 29,
        EyebrowAddEnd = 30,
        MouthNormal = 31,
        MouthOverwriteLip = 32,
        MouthLipSerious = 33,
        MouthEnd = 34,
        EyeLimit = 35,
        FaceCustomNone = 36,
        FaceCustom = 37
    }

    [Serializable]
    public sealed class ExpressionEventIO
    {
        public string eventName;
        public int startFrame;
        public string arg1;
        public string arg2;
        [SerializeField] private int _frameRate = 60;

        public int FrameRate
        {
            get => _frameRate > 0 ? _frameRate : 60;
            set => _frameRate = value;
        }
    }

    [Serializable]
    public sealed class ExpressionEventData
    {
        public int defaultCharacterID;
        public ExpressionEventIO[] events;
        public string[] customFaceList;
    }

    // Optional ScriptableObject wrapper if a future bundle ships typed assets.
    [PreferBinarySerialization]
    public sealed class ExpressionEventAsset : ScriptableObject
    {
        public ExpressionEventData data;
    }
}