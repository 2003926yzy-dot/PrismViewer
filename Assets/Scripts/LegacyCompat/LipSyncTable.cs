using System;
using UnityEngine;

namespace PRISM
{
    // Game-compatible shells so AssetBundle LipSyncTable assets
    // (e.g. fuysos_fuyuko.asset) deserialize with typed fields.
    [Serializable]
    public sealed class LipData
    {
        public float tongue;
        public float a;
        public float i;
        public float u;
        public float e;
        public float o;
        public float db;
    }

    [Serializable]
    public sealed class LipCurveData
    {
        public AnimationCurve a;
        public AnimationCurve i;
        public AnimationCurve u;
        public AnimationCurve e;
        public AnimationCurve o;
    }

    [PreferBinarySerialization]
    public sealed class LipSyncTable : ScriptableObject
    {
        public int frameRate = 60;
        public int offsetFrame;
        public LipData[] datas;
        public double lastFrame;
        public LipCurveData curveData;

        public double GetDuration()
        {
            if (datas == null || datas.Length == 0)
                return 0d;
            var rate = frameRate > 0 ? frameRate : 60;
            return datas.Length / (double)rate;
        }
    }
}