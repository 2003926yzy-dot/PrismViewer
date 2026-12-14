using UnityEngine;

/// <summary>Transcribed from game RVA48B4F90/48B4F00/48B4F50; see AngelRingV91.md.</summary>
public static class RecoveredPrismAngelRing
{
    private static bool warnedAmbiguous;
    public static void UpdateForCamera(Camera camera)
    {
        if (camera == null || camera.cameraType != CameraType.Game) return;
        var loader = CharacterLoader.Instance;
        var model = loader != null ? loader.CurrentModel : null;
        if (model == null) return;
        PRISM.AngelRingController selected = null;
        foreach (var item in PRISM.AngelRingController.ActiveControllers)
        {
            if (item == null || !item.isActiveAndEnabled || item.baseObject == null ||
                !item.transform.IsChildOf(model.transform) || item.SphereRadius <= 0f) continue;
            // Viewer uses slot 0; never silently let an accessory claim the same slot.
            if (selected != null)
            {
                if (!warnedAmbiguous) Debug.LogWarning("[AngelRing] Multiple authored controllers for viewer slot0; retaining prior data rather than guessing ownership.");
                warnedAmbiguous = true;
                return;
            }
            selected = item;
        }
        if (selected == null) return;
        var basis = selected.baseObject.transform;
        var position = basis.position;
        var left = basis.TransformDirection(Vector3.left);
        var radius = CalculateRadius(selected.SphereRadius, basis);
        var center = CalculateCenter(basis, selected.Offset);
        var follower = loader.CurrentHair != null ? loader.CurrentHair.GetComponent<PrismHairRigFollower>() : null;
        if (follower != null && follower.TryGetLightingFrame(basis, out var frame))
        {
            position = frame.GetColumn(3);
            left = frame.rotation * Vector3.left;
            radius = Mathf.Abs(selected.SphereRadius * frame.lossyScale.x);
            center = frame.MultiplyPoint3x4(selected.Offset);
        }
        var viewDirection = (position - camera.transform.position).normalized;
        RecoveredPrismShaderGlobals.SetAngelRing(0,
            CalculateMatrix(viewDirection, left, selected.TiltTopRate, selected.Left), radius, center);
    }

    public static Matrix4x4 CalculateMatrix(Vector3 viewDirection, Transform basis, float tiltTopRate, bool left) =>
        CalculateMatrix(viewDirection, basis.TransformDirection(Vector3.left), tiltTopRate, left);

    static Matrix4x4 CalculateMatrix(Vector3 viewDirection, Vector3 baseLeft, float tiltTopRate, bool left)
    {
        var flatView = new Vector3(viewDirection.x, 0f, viewDirection.z);
        var angle = Vector3.Angle(Vector3.back, flatView);
        var sign = Vector3.Cross(Vector3.back, flatView).y < 0f ? -1f : 1f;
        var yaw = -(angle * sign + (left ? 0f : -180f)) - 90f;
        var yawRotation = Quaternion.AngleAxis(yaw, Vector3.up);
        var tiltRotation = Quaternion.AngleAxis(-90f * tiltTopRate * Mathf.Abs(baseLeft.y),
            Vector3.Cross(flatView, baseLeft));
        var alignment = Quaternion.FromToRotation(baseLeft, Vector3.up);
        return Matrix4x4.TRS(Vector3.zero, yawRotation * tiltRotation * alignment, Vector3.one);
    }

    public static Vector3 CalculateCenter(Transform basis, Vector3 offset) => basis.TransformPoint(offset);
    public static float CalculateRadius(float radius, Transform basis) => Mathf.Abs(radius * basis.lossyScale.x);
}
