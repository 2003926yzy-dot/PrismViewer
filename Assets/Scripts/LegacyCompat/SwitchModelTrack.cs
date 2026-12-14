using System;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace PRISM
{
    [TrackClipType(typeof(SwitchModelClip))]
    public sealed class SwitchModelTrack : TrackAsset { }

    [Serializable]
    public sealed class SwitchModelBehaviour : PlayableBehaviour
    {
        public int unitID;
        public string switchID;
        public int targetNum;
    }

    public sealed class SwitchModelClip : PlayableAsset
    {
        public SwitchModelBehaviour behaviour;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
            => ScriptPlayable<SwitchModelBehaviour>.Create(graph, behaviour);
    }
}
