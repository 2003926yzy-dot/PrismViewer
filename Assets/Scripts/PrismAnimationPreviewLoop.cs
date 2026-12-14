using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.LowLevel;

// Manual body sampling belongs after Unity's native Animator update, before
// both Magica's before-LateUpdate hook and Spring's MonoBehaviour.LateUpdate.
// Changing AnimationPlayer's script order alone cannot run before Magica.
public static class PrismAnimationPreviewLoop
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        RemoveMarker(ref loop);
        PlayerLoop.SetPlayerLoop(loop);
    }

    public static void EnsureInstalled()
    {
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        RemoveMarker(ref loop);
        if (!Insert(ref loop))
        {
            Debug.LogError("[AnimPlayer] Pre-physics preview phase could not be installed.");
            return;
        }
        PlayerLoop.SetPlayerLoop(loop);
    }

    static void Tick()
    {
        if (!Application.isPlaying) return;
        CharacterLoader.Instance?.TickHomeMv();
        var player = AnimationPlayer.Instance;
        if (player != null && player.isActiveAndEnabled)
            player.EvaluatePreviewBodyBeforePhysics();
    }

    static bool Insert(ref PlayerLoopSystem node)
    {
        if (node.subSystemList == null) return false;
        if (node.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate))
        {
            var systems = new List<PlayerLoopSystem>(node.subSystemList);
            var index = systems.FindIndex(s => s.type == typeof(MagicaCloth2.MagicaManager) ||
                s.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate.ScriptRunBehaviourLateUpdate));
            if (index < 0) return false;
            systems.Insert(index, new PlayerLoopSystem { type = typeof(PrismAnimationPreviewLoop), updateDelegate = Tick });
            node.subSystemList = systems.ToArray();
            return true;
        }
        for (var i = 0; i < node.subSystemList.Length; i++)
            if (Insert(ref node.subSystemList[i])) return true;
        return false;
    }

    static void RemoveMarker(ref PlayerLoopSystem node)
    {
        if (node.subSystemList == null) return;
        var systems = new List<PlayerLoopSystem>();
        foreach (var child in node.subSystemList)
        {
            if (child.type == typeof(PrismAnimationPreviewLoop)) continue;
            var next = child;
            RemoveMarker(ref next);
            systems.Add(next);
        }
        node.subSystemList = systems.ToArray();
    }
}
