using UnityEngine;

// Compatibility shell for the IL2CPP game component. Keeping the original
// assembly, namespace, class and serialized field names lets AssetBundle
// prefabs restore their authored capsule data without shipping game code.
public sealed class SwayBoneCollider : MonoBehaviour
{
    [SerializeField] public Vector3 C0;
    [SerializeField] public float R0;
    [SerializeField] public Vector3 C1;
    [SerializeField] public float R1;

    // Equivalent C# reconstruction of the game's native function at
    // runtime VA 0x184569080 (PRISM.Legacy token 0x06000133).
    public static float CapsuleCollide(in Vector3 posIn, out Vector3 pos,
        Vector3 p0, Vector3 p1, float r0, float r1)
    {
        pos = posIn;
        var axis = p1 - p0;
        var radial = posIn - p0;
        var projection = Vector3.Dot(radial, axis);

        if (projection <= 0f)
            return SphereCollide(posIn, out pos, p0, r0);

        var axisLengthSquared = axis.sqrMagnitude;
        if (projection >= axisLengthSquared)
            return SphereCollide(posIn, out pos, p1, r1);
        if (axisLengthSquared <= 0f)
            return -1f;

        var rate = projection / axisLengthSquared;
        radial -= axis * rate;
        var radius = r0 * (1f - rate) + r1 * rate;
        var distanceSquared = radial.sqrMagnitude;
        if (distanceSquared <= 0f || radius * radius <= distanceSquared)
            return -1f;

        var distance = Mathf.Sqrt(distanceSquared);
        pos += radial * (radius / distance - 1f);
        return radius - distance;
    }

    static float SphereCollide(in Vector3 posIn, out Vector3 pos, Vector3 center, float radius)
    {
        pos = posIn;
        var radial = posIn - center;
        var distanceSquared = radial.sqrMagnitude;
        if (distanceSquared <= 0f || radius * radius <= distanceSquared)
            return -1f;

        var distance = Mathf.Sqrt(distanceSquared);
        pos = center + radial * (radius / distance);
        return radius - distance;
    }

    // Equivalent reconstruction of token 0x06000134,
    // runtime VA 0x184569700.  The native helper is a little unusual: it uses a
    // triangle and a front-side reference point to compute the allowed
    // penetration depth, then moves the point along the p0->p1 edge direction
    // rather than along the face normal.  Keeping that detail matters for PRISM
    // head/face collision, otherwise hair can be pushed away from the head in a
    // non-game-like direction.
    public static float FaceCollide(
        ref Vector3 pos,
        Vector3 p0,
        Vector3 p1,
        Vector3 p2,
        Vector3 front,
        float radius)
    {
        var edge01 = p1 - p0;
        var edge12 = p2 - p1;
        var edge20 = p0 - p2;
        var normal = Vector3.Cross(edge12, edge01).normalized;
        if (normal.sqrMagnitude <= 0.000001f || radius <= 0f)
            return 0f;

        if (Vector3.Dot(Vector3.Cross(pos - p0, edge01), normal) <= 0f ||
            Vector3.Dot(Vector3.Cross(pos - p1, edge12), normal) <= 0f ||
            Vector3.Dot(Vector3.Cross(pos - p2, edge20), normal) <= 0f)
            return 0f;

        var frontDistance = Vector3.Dot(front - p0, normal);
        var signedNormal = frontDistance >= 0f ? normal : -normal;
        var allowedDistance = Mathf.Min(radius, Mathf.Abs(frontDistance));
        var distance = Vector3.Dot(pos - p0, signedNormal);
        if (allowedDistance <= distance)
            return 0f;

        var push = allowedDistance - distance;
        var moveDirection = edge01.normalized;
        if (moveDirection.sqrMagnitude <= 0.000001f)
            return 0f;

        pos += moveDirection * push;
        return push;
    }

    // Equivalent reconstruction of token 0x06000135, runtime VA 0x184569C90.
    public static float PlaneCollide(ref Vector3 pos, Vector4 plane, float radius)
    {
        var distance = Vector3.Dot(pos, new Vector3(plane.x, plane.y, plane.z)) - plane.w - radius;
        if (distance >= 0f) return 0f;
        pos -= new Vector3(plane.x, plane.y, plane.z) * distance;
        return -distance;
    }
}
