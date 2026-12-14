using UnityEngine;

/// <summary>Scene-owned lighting inputs for the Viewer, not the game's MV timeline.</summary>
internal sealed class PrismSceneLighting
{
    readonly GameObject root;
    readonly Bounds bounds;
    Light rim;
    Light fill;
    public Light AuthoredKey { get; }
    internal Light Rim => rim;
    internal Light Fill => fill;

    public PrismSceneLighting(GameObject root, Bounds bounds, Light authoredKey = null)
    {
        this.root = root;
        this.bounds = bounds;
        if (authoredKey != null)
        {
            AuthoredKey = authoredKey;
            return;
        }
        // Prefabs don't serialize RenderSettings.sun. Use an active authored
        // directional source, rather than replacing it with a guessed rig.
        foreach (var light in root.GetComponentsInChildren<Light>())
        {
            if (!light.isActiveAndEnabled || light.type != LightType.Directional ||
                light.bakingOutput.lightmapBakeType == LightmapBakeType.Baked || !(light.intensity > 0f))
                continue;
            if (AuthoredKey == null || light.intensity > AuthoredKey.intensity)
                AuthoredKey = light;
        }
    }

    public void ApplyExtras(bool enabled, float yaw, float rimIntensity, float fillIntensity)
    {
        UpdateExtra(ref rim, enabled ? rimIntensity : 0f, "Scene Preview Rim Light", LightType.Directional, new Color(.68f, .82f, 1f));
        if (rim != null && rim.enabled)
            rim.transform.rotation = Quaternion.Euler(35f, yaw + 180f, 0f);
        UpdateExtra(ref fill, enabled ? fillIntensity : 0f, "Scene Preview Fill Light", LightType.Point, new Color(.82f, .9f, 1f));
        if (fill != null && fill.enabled)
        {
            fill.transform.position = bounds.center + new Vector3(0f, bounds.extents.y + 4f, -bounds.extents.z - 4f);
            fill.range = Mathf.Max(18f, bounds.extents.magnitude * 1.8f);
        }
    }

    void UpdateExtra(ref Light light, float intensity, string name, LightType type, Color color)
    {
        if (intensity <= 0f || root == null || !root.activeInHierarchy)
        {
            if (light != null) light.enabled = false;
            return;
        }
        if (light == null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            light = go.AddComponent<Light>();
            light.type = type;
            light.shadows = LightShadows.None;
            light.color = color;
        }
        light.intensity = intensity;
        light.enabled = true;
    }
}
