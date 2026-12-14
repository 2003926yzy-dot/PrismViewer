using UnityEngine;

// PRISM SwayBoneManager.CalcJob.Execute, native RVA 0x48CD500.
// `angleCap` is a POINT INDEX cutoff, not an angle in degrees:
// 0x48CE550: cmp pointIndex, SwayStringData.angleCap; jg skip.
// 0x48CE600..0x48CE6B1: above 60 degrees retain half the excess.
public static class PrismSwayAngleConstraint
{
    public static Vector3 Apply(Vector3 reference, Vector3 direction, int pointIndex, int angleCap)
    {
        if (pointIndex > angleCap || reference.sqrMagnitude < .000001f || direction.sqrMagnitude < .000001f)
            return direction;
        var angle = Vector3.Angle(reference, direction);
        if (angle <= 60f) return direction;
        return Vector3.RotateTowards(reference.normalized, direction.normalized,
            (60f + (angle - 60f) * .5f) * Mathf.Deg2Rad, 0f).normalized;
    }
}
