using System.Collections.Generic;
using UnityEngine;

internal sealed class PrismHairProjections : MonoBehaviour
{
    private const string ShaderName = "Anim2D3D/FakeShadow";

    internal readonly struct Slot
    {
        internal readonly SkinnedMeshRenderer Hair;
        internal readonly int Submesh;
        internal readonly Material Material;
        internal Slot(SkinnedMeshRenderer hair, int submesh, Material material)
        {
            Hair = hair;
            Submesh = submesh;
            Material = material;
        }

        internal bool IsVisible => Hair != null && Hair.enabled && Hair.gameObject.activeInHierarchy;
    }

    private readonly List<Slot> _slots = new();
    internal IReadOnlyList<Slot> Slots => _slots;

    internal static void Preserve(GameObject root, SkinnedMeshRenderer hair, int submesh, Material authored)
    {
        if (!RecoveredPrismOriginalShaders.TryGetCompatibleShader(ShaderName, false, false, out var shader, out var reason) ||
            shader.name != ShaderName || shader.passCount != 1)
        {
            Debug.LogWarning($"[HairProjection] Could not use the authored projection on '{hair.name}': {reason}");
            return;
        }

        if (!root.TryGetComponent<PrismHairProjections>(out var projections))
            projections = root.AddComponent<PrismHairProjections>();
        var material = new Material(authored) { shader = shader, hideFlags = HideFlags.HideAndDontSave };
        projections._slots.Add(new Slot(hair, submesh, material));
    }

    void OnDestroy()
    {
        foreach (var slot in _slots)
            Destroy(slot.Material);
    }
}
