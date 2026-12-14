using System;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace PRISM
{
    // Serialized types used by the original FuySOS Timeline bundle. Only the
    // Viewer reader samples these tracks; it does not start the game director.
    [TrackClipType(typeof(LightingClip)), TrackBindingType(typeof(Light))]
    public sealed class LightingTrack : TrackAsset { }

    [Serializable]
    public sealed class LightingBehaviour : PlayableBehaviour
    {
        public float intensity;
        public Color color;
    }

    public sealed class LightingClip : PlayableAsset
    {
        public LightingBehaviour behaviour;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
            => ScriptPlayable<LightingBehaviour>.Create(graph, behaviour);
    }

    [TrackClipType(typeof(RotationClip)), TrackBindingType(typeof(Transform))]
    public sealed class RotationTrack : TrackAsset { }

    [Serializable]
    public sealed class RotationBehaviour : PlayableBehaviour
    {
        public Vector3 eulerRotation;
    }

    public sealed class RotationClip : PlayableAsset
    {
        public RotationBehaviour behaviour;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
            => ScriptPlayable<RotationBehaviour>.Create(graph, behaviour);
    }

    [TrackClipType(typeof(PersonalLightClip))]
    public sealed class PersonalLightTrack : TrackAsset { }

    [Serializable]
    public sealed class PersonalLightBehaviour : PlayableBehaviour
    {
        public Color color, planeDropShadowColor;
        public float raiseBaseLightInfluence, highlightLightInfluence, highlightMaxColor;
    }

    public sealed class PersonalLightClip : PlayableAsset
    {
        public PersonalLightBehaviour behaviour;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
            => ScriptPlayable<PersonalLightBehaviour>.Create(graph, behaviour);
    }
}
