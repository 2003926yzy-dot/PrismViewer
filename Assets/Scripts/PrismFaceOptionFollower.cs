using UnityEngine;

// Keep the body-owned face option in the same coordinates as the separate
// facial Head. The verified standalone penki prefab has identity root TRS;
// its curved mesh already includes the ~1mm surface clearance. The embedded
// dress placeholder's extra translation must not be added a second time.
[DefaultExecutionOrder(9300)]
public sealed class PrismFaceOptionFollower : MonoBehaviour
{
    Transform _faceHead;

    public void Configure(Transform faceHead)
    {
        _faceHead = faceHead;
        enabled = faceHead != null;
        ApplyNow();
    }

    public void ApplyNow()
    {
        if (_faceHead == null) return;
        var local = transform.parent != null
            ? transform.parent.worldToLocalMatrix * _faceHead.localToWorldMatrix
            : _faceHead.localToWorldMatrix;
        transform.localPosition = local.GetColumn(3);
        transform.localRotation = local.rotation;
        transform.localScale = local.lossyScale;
    }

    void LateUpdate() => ApplyNow();
}
