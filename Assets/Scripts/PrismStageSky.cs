using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class PrismStageSky
{
    internal const string GeometryName = "__OriginalSceneSkyGeometry";

    // Exact original scene roots outside the extracted stage. Do not treat
    // similarly named spotlights or arbitrary FX / Timeline objects as skies.
    static readonly Dictionary<string, string[]> ExternalGeometry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OG4DPQIU553EMHOKVWONJMZTXY"] = new[] {
            "EffectPlayer/Effects_042/ef_Lv_042_always01/ms_Lv_042_stage01/stage000800_sky01",
            "EffectPlayer/Effects_042/ef_Lv_042_always01/ms_Lv_042_stage01/stage000800_sky02"
        },
        ["Z7CPF2LBY7RJA64X3NLYUIMIAA"] = new[] {
            "EffectPlayer/Effects_123/ef_Lv_123_Stage_BG/Act_Stage_BG/offset_SkyDome/ms_Lv_123_Stage_SkyDome"
        },
        ["YHALSXOEZDOL6CJIL4EZ6KEWNM"] = new[] {
            "EffectPlayer/172_Effects/ef_Lv_172_BG/Out/Sky"
        }
    };

    internal readonly struct Geometry
    {
        public readonly Transform Source;
        public readonly bool Active;
        public Geometry(Transform source, bool active) { Source = source; Active = active; }
    }

    internal static Material ReadSkybox(Scene source)
    {
        // RenderSettings belongs to the active scene. Activate the already loaded
        // source only for this synchronous read, then restore Viewer state.
        var previous = SceneManager.GetActiveScene();
        if (previous == source) return RenderSettings.skybox;
        if (!SceneManager.SetActiveScene(source))
            throw new InvalidOperationException("Cannot read original scene skybox: " + source.name);
        try { return RenderSettings.skybox; }
        finally { SceneManager.SetActiveScene(previous); }
    }

    internal static Geometry[] ReadExternalGeometry(string bundle, Scene source, HashSet<GameObject> originallyActiveRoots)
    {
        if (!ExternalGeometry.TryGetValue(bundle, out var paths))
            return Array.Empty<Geometry>();
        var result = new Geometry[paths.Length];
        var roots = source.GetRootGameObjects();
        for (var i = 0; i < paths.Length; i++)
        {
            var nodes = paths[i].Split('/');
            Transform current = null;
            foreach (var root in roots)
                if (root.name == nodes[0])
                {
                    if (current != null) throw new InvalidOperationException("Ambiguous sky root: " + paths[i]);
                    current = root.transform;
                }
            if (current == null) throw new InvalidOperationException("Original sky root missing: " + paths[i]);
            var active = originallyActiveRoots.Contains(current.gameObject);
            for (var j = 1; j < nodes.Length; j++)
            {
                Transform next = null;
                foreach (Transform child in current)
                    if (child.name == nodes[j])
                    {
                        if (next != null) throw new InvalidOperationException("Ambiguous sky child: " + paths[i]);
                        next = child;
                    }
                current = next ?? throw new InvalidOperationException("Original sky child missing: " + paths[i]);
                active &= current.gameObject.activeSelf;
            }
            result[i] = new Geometry(current, active);
        }
        return result;
    }

    internal static void AddGeometry(Transform stage, Geometry[] sky)
    {
        if (sky == null || sky.Length == 0) return;
        var group = new GameObject(GeometryName).transform;
        group.SetParent(stage, false);
        foreach (var item in sky)
            CopyWorldGeometry(group, item.Source, item.Source.name, item.Active);
    }

    internal static GameObject CopyWorldGeometry(Transform parent, Transform original, string name, bool active)
    {
        var copy = UnityEngine.Object.Instantiate(original.gameObject, parent);
        copy.name = name;
        copy.transform.SetPositionAndRotation(original.position, original.rotation);
        var scale = original.lossyScale;
        var parentScale = parent.lossyScale;
        copy.transform.localScale = new Vector3(scale.x / parentScale.x, scale.y / parentScale.y, scale.z / parentScale.z);
        var originalMatrix = original.localToWorldMatrix;
        var actualMatrix = copy.transform.localToWorldMatrix;
        for (var c = 0; c < 4; c++)
            if ((originalMatrix.GetColumn(c) - actualMatrix.GetColumn(c)).sqrMagnitude > .0001f)
                throw new InvalidOperationException("Original scene transform could not be preserved: " + original.name);
        copy.SetActive(active);
        return copy;
    }
}
