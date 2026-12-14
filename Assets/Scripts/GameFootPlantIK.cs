using UnityEngine;

/// <summary>
/// Lightweight preview-time foot planting for imported PRISM Humanoid clips.
///
/// The game has a HumanoidIKEvent pass that drives AvatarIKGoal targets after
/// the base animation pose.  We do not have those runtime target transforms in
/// the extracted AnimationClip, so this component reconstructs the most visible
/// part of that pass for preview/export checks: when a foot is near the floor
/// and slow enough to be considered planted, keep that foot anchored briefly.
/// </summary>
[DefaultExecutionOrder(300)]
[DisallowMultipleComponent]
public sealed class GameFootPlantIK : MonoBehaviour
{
    private enum Foot { None, Left, Right }

    [Header("Contact")]
    public float contactHeight = 0.095f;
    public float contactMaxSpeed = 3.0f;
    public float releaseHeight = 0.18f;
    public float releaseDistance = 0.48f;

    [Header("IK Blend")]
    [Range(0f, 1f)] public float plantedPositionWeight = 0.92f;
    [Range(0f, 1f)] public float plantedRotationWeight = 0.0f;
    public float blendSpeed = 12f;

    private Animator _animator;
    private Transform _leftFoot;
    private Transform _rightFoot;
    private Vector3 _leftPrevious;
    private Vector3 _rightPrevious;
    private Vector3 _leftAnchor;
    private Vector3 _rightAnchor;
    private Quaternion _leftAnchorRotation;
    private Quaternion _rightAnchorRotation;
    private Foot _supportFoot;
    private float _groundY;
    private float _leftWeight;
    private float _rightWeight;
    private bool _configured;

    public bool IsConfigured => _configured && enabled;

    public void Configure(Animator animator, bool active)
    {
        _animator = animator != null ? animator : GetComponent<Animator>();
        _configured = false;
        _supportFoot = Foot.None;
        _leftWeight = 0f;
        _rightWeight = 0f;

        if (!active || _animator == null || _animator.avatar == null ||
            !_animator.avatar.isValid || !_animator.avatar.isHuman)
        {
            enabled = false;
            return;
        }

        _leftFoot = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);
        _rightFoot = _animator.GetBoneTransform(HumanBodyBones.RightFoot);
        if (_leftFoot == null || _rightFoot == null)
        {
            enabled = false;
            return;
        }

        _leftPrevious = _leftFoot.position;
        _rightPrevious = _rightFoot.position;
        _groundY = Mathf.Min(_leftPrevious.y, _rightPrevious.y);
        _leftAnchor = WithGroundY(_leftPrevious);
        _rightAnchor = WithGroundY(_rightPrevious);
        _leftAnchorRotation = _leftFoot.rotation;
        _rightAnchorRotation = _rightFoot.rotation;
        _configured = true;
        enabled = true;
    }

    public void DisablePlanting()
    {
        _configured = false;
        _supportFoot = Foot.None;
        _leftWeight = 0f;
        _rightWeight = 0f;
        enabled = false;
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (!_configured || _animator == null || _leftFoot == null || _rightFoot == null)
            return;

        var dt = Mathf.Clamp(Time.unscaledDeltaTime, 1f / 240f, 1f / 15f);
        var left = _leftFoot.position;
        var right = _rightFoot.position;
        var leftContact = IsContact(left, _leftPrevious, dt);
        var rightContact = IsContact(right, _rightPrevious, dt);

        UpdateSupportFoot(left, right, leftContact, rightContact);

        var leftTargetWeight = _supportFoot == Foot.Left ? plantedPositionWeight : 0f;
        var rightTargetWeight = _supportFoot == Foot.Right ? plantedPositionWeight : 0f;
        _leftWeight = Mathf.MoveTowards(_leftWeight, leftTargetWeight, blendSpeed * dt);
        _rightWeight = Mathf.MoveTowards(_rightWeight, rightTargetWeight, blendSpeed * dt);

        ApplyFoot(AvatarIKGoal.LeftFoot, _leftAnchor, _leftAnchorRotation, _leftWeight);
        ApplyFoot(AvatarIKGoal.RightFoot, _rightAnchor, _rightAnchorRotation, _rightWeight);

        _leftPrevious = _leftFoot.position;
        _rightPrevious = _rightFoot.position;
    }

    private void UpdateSupportFoot(Vector3 left, Vector3 right, bool leftContact, bool rightContact)
    {
        if (_supportFoot == Foot.Left && IsStillUsable(left, _leftAnchor, leftContact))
            return;
        if (_supportFoot == Foot.Right && IsStillUsable(right, _rightAnchor, rightContact))
            return;

        if (!leftContact && !rightContact)
        {
            _supportFoot = Foot.None;
            return;
        }

        if (leftContact && (!rightContact || left.y <= right.y + 0.015f))
            SetSupportFoot(Foot.Left, left, _leftFoot.rotation);
        else
            SetSupportFoot(Foot.Right, right, _rightFoot.rotation);
    }

    private bool IsContact(Vector3 position, Vector3 previous, float dt)
    {
        var height = position.y - _groundY;
        var speed = Vector3.Distance(position, previous) / Mathf.Max(dt, 0.0001f);
        return height <= contactHeight && speed <= contactMaxSpeed;
    }

    private bool IsStillUsable(Vector3 current, Vector3 anchor, bool contact)
    {
        if (!contact)
            return false;

        var height = current.y - _groundY;
        if (height > releaseHeight)
            return false;

        var currentFlat = new Vector3(current.x, 0f, current.z);
        var anchorFlat = new Vector3(anchor.x, 0f, anchor.z);
        return Vector3.Distance(currentFlat, anchorFlat) <= releaseDistance;
    }

    private void SetSupportFoot(Foot foot, Vector3 position, Quaternion rotation)
    {
        _supportFoot = foot;
        if (foot == Foot.Left)
        {
            _leftAnchor = WithGroundY(position);
            _leftAnchorRotation = rotation;
        }
        else if (foot == Foot.Right)
        {
            _rightAnchor = WithGroundY(position);
            _rightAnchorRotation = rotation;
        }
    }

    private void ApplyFoot(AvatarIKGoal goal, Vector3 target, Quaternion rotation, float weight)
    {
        weight = Mathf.Clamp01(weight);
        _animator.SetIKPositionWeight(goal, weight);
        _animator.SetIKRotationWeight(goal, weight * plantedRotationWeight);
        if (weight <= 0f)
            return;

        _animator.SetIKPosition(goal, target);
        _animator.SetIKRotation(goal, rotation);
    }

    private Vector3 WithGroundY(Vector3 position)
    {
        position.y = _groundY;
        return position;
    }
}
