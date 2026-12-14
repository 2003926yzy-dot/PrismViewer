using UnityEngine;

// Exact capsule sphere centers from Magica's ColliderManager pre-update job
// (Core/Manager/Simulation/ColliderManager.cs). size.z includes both end caps;
// the end sphere extends along NEGATIVE local axis, not center + axis * size.z.
public static class PrismMagicaColliderGeometry
{
    public static void CapsulePoints(Vector3 center, Vector3 axis, float length,
        float startRadius, float endRadius, bool alignedOnCenter,
        out Vector3 start, out Vector3 end)
    {
        axis = axis.sqrMagnitude > .000001f ? axis.normalized : Vector3.up;
        length = Mathf.Max(0f, length);
        startRadius = Mathf.Max(0f, startRadius);
        endRadius = Mathf.Max(0f, endRadius);
        var startLength = alignedOnCenter ? Mathf.Max(length * .5f - startRadius, 0f) : 0f;
        var endLength = Mathf.Max((alignedOnCenter ? length * .5f : length - startRadius) - endRadius, 0f);
        start = center + axis * startLength;
        end = center - axis * endLength;
    }
}
