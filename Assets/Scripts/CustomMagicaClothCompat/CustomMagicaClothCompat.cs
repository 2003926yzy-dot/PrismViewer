using System.Collections.Generic;
using MagicaCloth2;
using UnityEngine;

namespace PRISM.Module.CustomMagicaCloth
{
    // Serialization-compatible shells for SONG for PRISM's custom layer on top
    // of MagicaClothV2. They preserve prefab-authored body-parameter collider
    // and cloth settings for the viewer.
    public static class MagicaClothEnums
    {
        public enum BodyParamType
        {
            None = 0,
            Height = 1,
            Bust = 2,
            Head = 3,
        }
    }

    [System.Serializable]
    public abstract class ABodyParamProperty<T>
    {
        public bool IsEnable;
        public T MinValue;
        public T MaxValue;

        public T GetValue(float t)
        {
            // Game ABodyParamProperty<float>.GetValue, RVA 0x17A8D10:
            // disabled properties evaluate the minimum endpoint (t = 0).
            return GetValueImpl(IsEnable ? Mathf.Clamp01(t) : 0f);
        }

        protected abstract T GetValueImpl(float t);
    }

    [System.Serializable]
    public sealed class BodyParamFloatProperty : ABodyParamProperty<float>
    {
        protected override float GetValueImpl(float t) => Mathf.Lerp(MinValue, MaxValue, t);
    }

    [System.Serializable]
    public sealed class BodyParamVector3Property : ABodyParamProperty<Vector3>
    {
        protected override Vector3 GetValueImpl(float t) => Vector3.Lerp(MinValue, MaxValue, t);
    }

    public interface IAffectedByBodyParam
    {
        MagicaClothEnums.BodyParamType BodyParamType { get; set; }
        float MinBodyParamValue { get; set; }
        float MaxBodyParamValue { get; set; }
        void ApplyBodyParam(float t);
    }

    public static class AffectedByBodyParamExtensions
    {
        // Game RVA 0x492D3D0. Master values are not interpolation factors:
        // every receiver first remaps its own authored Min/MaxBodyParamValue.
        public static bool TryGetInterpolation(
            this IAffectedByBodyParam target, float height, float bust, float head, out float t)
        {
            t = 0f;
            if (target == null || target.BodyParamType == MagicaClothEnums.BodyParamType.None)
                return false;
            var value = target.BodyParamType == MagicaClothEnums.BodyParamType.Height ? height
                : target.BodyParamType == MagicaClothEnums.BodyParamType.Bust ? bust : head;
            t = Mathf.InverseLerp(target.MinBodyParamValue, target.MaxBodyParamValue, value);
            return true;
        }

        public static void ApplyBodyParam(this IAffectedByBodyParam target, float height, float bust, float head)
        {
            if (target.TryGetInterpolation(height, bust, head, out var t))
                target.ApplyBodyParam(t);
        }
    }

    public abstract class AMagicaBodyParamColliderController : MonoBehaviour, IAffectedByBodyParam
    {
        [SerializeField] private string category;
        [SerializeField] private MagicaClothEnums.BodyParamType bodyParamType;
        [SerializeField] private float minBodyParamValue;
        [SerializeField] private float maxBodyParamValue;
        [SerializeField] protected BodyParamVector3Property center;

        public MagicaClothEnums.BodyParamType BodyParamType { get => bodyParamType; set => bodyParamType = value; }
        public float MinBodyParamValue { get => minBodyParamValue; set => minBodyParamValue = value; }
        public float MaxBodyParamValue { get => maxBodyParamValue; set => maxBodyParamValue = value; }
        public string Category { get => category; set => category = value; }
        public abstract ColliderComponent Collider { get; }
        public BodyParamVector3Property Center => center;
        public abstract void ApplyBodyParam(float t);
    }

    [RequireComponent(typeof(MagicaCapsuleCollider))]
    public class MagicaBodyParamCapsuleColliderController : AMagicaBodyParamColliderController
    {
        [SerializeField] private MagicaCapsuleCollider capsuleCollider;
        [SerializeField] private BodyParamFloatProperty length;
        [SerializeField] private BodyParamFloatProperty startRadius;
        [SerializeField] private BodyParamFloatProperty endRadius;

        public override ColliderComponent Collider => GetCapsuleCollider();
        public BodyParamFloatProperty Length => length;
        public BodyParamFloatProperty StartRadius => startRadius;
        public BodyParamFloatProperty EndRadius => endRadius;
        public MagicaCapsuleCollider GetCapsuleCollider() => capsuleCollider != null ? capsuleCollider : (capsuleCollider = GetComponent<MagicaCapsuleCollider>());

        public override void ApplyBodyParam(float t)
        {
            var c = GetCapsuleCollider();
            if (c == null) return;
            if (center != null && center.IsEnable) c.center = center.GetValue(t);
            var size = c.GetSize();
            if (startRadius != null && startRadius.IsEnable) size.x = startRadius.GetValue(t);
            if (endRadius != null && endRadius.IsEnable) size.y = endRadius.GetValue(t);
            if (length != null && length.IsEnable) size.z = length.GetValue(t);
            c.SetSize(size);
        }
    }

    [RequireComponent(typeof(MagicaPlaneCollider))]
    public class MagicaBodyParamPlaneColliderController : AMagicaBodyParamColliderController
    {
        [SerializeField] private MagicaPlaneCollider planeCollider;
        public override ColliderComponent Collider => GetPlaneCollider();
        public MagicaPlaneCollider GetPlaneCollider() => planeCollider != null ? planeCollider : (planeCollider = GetComponent<MagicaPlaneCollider>());
        public override void ApplyBodyParam(float t)
        {
            var c = GetPlaneCollider();
            if (c != null && center != null && center.IsEnable) c.center = center.GetValue(t);
        }
    }

    [RequireComponent(typeof(MagicaSphereCollider))]
    public class MagicaBodyParamSphereColliderController : AMagicaBodyParamColliderController
    {
        [SerializeField] private MagicaSphereCollider sphereCollider;
        [SerializeField] private BodyParamFloatProperty radius;

        public override ColliderComponent Collider => GetSphereCollider();
        public BodyParamFloatProperty Radius => radius;
        public MagicaSphereCollider GetSphereCollider() => sphereCollider != null ? sphereCollider : (sphereCollider = GetComponent<MagicaSphereCollider>());

        public override void ApplyBodyParam(float t)
        {
            var c = GetSphereCollider();
            if (c == null) return;
            if (center != null && center.IsEnable) c.center = center.GetValue(t);
            if (radius != null && radius.IsEnable) c.SetSize(radius.GetValue(t));
        }
    }

    [System.Serializable]
    public sealed class MagicaColliderCategoryData
    {
        [SerializeField] private string category;
        [SerializeField] private List<AMagicaBodyParamColliderController> colliderControllers;

        public string Category { get => category; set => category = value; }
        public List<AMagicaBodyParamColliderController> ColliderControllers => colliderControllers ??= new List<AMagicaBodyParamColliderController>();
    }

    public sealed class MagicaClothController : MonoBehaviour, IAffectedByBodyParam
    {
        [SerializeField] private MagicaClothGroup clothGroup;
        [SerializeField] private MagicaCloth magicaCloth;
        [SerializeField] private MagicaClothEnums.BodyParamType bodyParamType;
        [SerializeField] private float minBodyParamValue;
        [SerializeField] private float maxBodyParamValue;
        [SerializeField] private BodyParamFloatProperty springPower;
        [SerializeField] private BodyParamFloatProperty limitDistance;
        [SerializeField] private BodyParamFloatProperty inertia;
        [SerializeField] private BodyParamFloatProperty radius;
        [SerializeField] private List<string> collideCategories;
        [SerializeField] private bool isSupportedAdditiveAnimation;
        private bool currentDoAdditiveAnim;
        private readonly List<AMagicaBodyParamColliderController> loadedColliderControllers = new();

        public MagicaCloth MagicaCloth => magicaCloth;
        public MagicaClothGroup ClothGroup => clothGroup;
        public BodyParamFloatProperty SpringPower => springPower;
        public BodyParamFloatProperty LimitDistance => limitDistance;
        public BodyParamFloatProperty Inertia => inertia;
        public BodyParamFloatProperty Radius => radius;
        public IReadOnlyList<string> CollideCategories => collideCategories;
        public bool IsSupportedAdditiveAnimation { get => isSupportedAdditiveAnimation; set => isSupportedAdditiveAnimation = value; }
        public MagicaClothEnums.BodyParamType BodyParamType { get => bodyParamType; set => bodyParamType = value; }
        public float MinBodyParamValue { get => minBodyParamValue; set => minBodyParamValue = value; }
        public float MaxBodyParamValue { get => maxBodyParamValue; set => maxBodyParamValue = value; }
        public ClothSerializeData SerializeData => magicaCloth != null ? magicaCloth.SerializeData : null;
        public IReadOnlyList<AMagicaBodyParamColliderController> LoadedColliderControllers => loadedColliderControllers;

        public void ApplyBodyParam(float t)
        {
            var data = SerializeData;
            if (data == null) return;
            // Game RVA 0x492F7A0 writes springConstraint, NOT animationPoseRatio.
            if (springPower != null && springPower.IsEnable && data.springConstraint != null)
                data.springConstraint.springPower = springPower.GetValue(t);
            if (limitDistance != null && limitDistance.IsEnable && data.springConstraint != null)
                data.springConstraint.limitDistance = limitDistance.GetValue(t);
            if (inertia != null && inertia.IsEnable && data.inertiaConstraint != null)
            {
                var value = inertia.GetValue(t);
                data.inertiaConstraint.worldInertia = value;
                data.inertiaConstraint.localInertia = value;
            }
            if (radius != null && radius.IsEnable && data.radius != null)
                data.radius.value = radius.GetValue(t);
            magicaCloth.SetParameterChange();
        }

        public void LoadColliders()
        {
            RepairRuntimeBindings(null);
            loadedColliderControllers.Clear();
            if (collideCategories == null)
                return;

            foreach (var category in collideCategories)
                AddColliderControllers(clothGroup, category);
        }

        public void RepairRuntimeBindings(MagicaClothGroup fallbackGroup)
        {
            if (magicaCloth == null)
                magicaCloth = GetComponent<MagicaCloth>() ?? GetComponentInChildren<MagicaCloth>(true);

            if (clothGroup == null)
                clothGroup = fallbackGroup ?? GetComponentInParent<MagicaClothGroup>();

            if (collideCategories == null)
                collideCategories = new List<string>();
        }

        void AddColliderControllers(MagicaClothGroup group, string category)
        {
            if (group == null)
                return;

            foreach (var controller in group.GetColliderControllers(category))
                if (controller != null && !loadedColliderControllers.Contains(controller))
                    loadedColliderControllers.Add(controller);
        }

        public void RefreshCollider() => LoadColliders();

        public void ClearCollider(bool withCategory = true)
        {
            loadedColliderControllers.Clear();
            if (withCategory && collideCategories != null)
                collideCategories.Clear();
        }
        public void OnSetAdditiveAnimation(bool isDoAdditiveAnim)
        {
            // Game RVA 0x492FD50: only supported controllers change state, and
            // only on transitions. Ordinary body clips must not enter this path.
            if (!isSupportedAdditiveAnimation || currentDoAdditiveAnim == isDoAdditiveAnim)
                return;
            currentDoAdditiveAnim = isDoAdditiveAnim;
            if (magicaCloth != null) magicaCloth.enabled = !isDoAdditiveAnim;
        }
        public void SetClothEnable(bool enable) { if (magicaCloth != null) magicaCloth.enabled = enable; }
    }

    public sealed class MagicaClothGroup : MonoBehaviour
    {
        [SerializeField] private List<MagicaClothController> clothControllers;
        [SerializeField] private List<MagicaColliderCategoryData> colliderCategoryDatas;

        public IReadOnlyList<MagicaClothController> ClothControllers => clothControllers;
        public IReadOnlyList<MagicaColliderCategoryData> ColliderCategoryDatas => colliderCategoryDatas;

        public void Initialize()
        {
            RepairRuntimeBindings();
            if (clothControllers == null)
                return;
            foreach (var controller in clothControllers)
                controller?.LoadColliders();
        }

        public int RepairRuntimeBindings()
        {
            var repaired = 0;
            if (clothControllers == null)
                clothControllers = new List<MagicaClothController>();

            foreach (var controller in clothControllers)
            {
                if (controller == null)
                    continue;
                controller.RepairRuntimeBindings(this);
            }

            if (colliderCategoryDatas == null)
                colliderCategoryDatas = new List<MagicaColliderCategoryData>();

            foreach (var data in colliderCategoryDatas)
            {
                if (data == null || data.ColliderControllers == null)
                    continue;
                data.ColliderControllers.RemoveAll(controller => controller == null || controller.Collider == null);
            }

            return repaired;
        }

        public IReadOnlyList<AMagicaBodyParamColliderController> GetColliderControllers(string category)
        {
            if (string.IsNullOrEmpty(category) || colliderCategoryDatas == null)
                return System.Array.Empty<AMagicaBodyParamColliderController>();

            var result = new List<AMagicaBodyParamColliderController>();
            foreach (var data in colliderCategoryDatas)
                if (data != null && string.Equals(data.Category, category, System.StringComparison.Ordinal))
                    AddUniqueControllers(result, data.ColliderControllers);

            return result.Count > 0 ? result : System.Array.Empty<AMagicaBodyParamColliderController>();
        }

        public void AddRangeCollider(IReadOnlyList<MagicaColliderCategoryData> sourceCategoryDatas)
        {
            if (sourceCategoryDatas == null)
                return;

            if (colliderCategoryDatas == null)
                colliderCategoryDatas = new List<MagicaColliderCategoryData>();

            foreach (var source in sourceCategoryDatas)
            {
                if (source == null || source.ColliderControllers == null)
                    continue;

                foreach (var controller in source.ColliderControllers)
                    AddCollider(controller);
            }
        }

        public void AddRangeCollider(IReadOnlyList<AMagicaBodyParamColliderController> sourceColliderControllers)
        {
            if (sourceColliderControllers == null)
                return;

            foreach (var controller in sourceColliderControllers)
                AddCollider(controller);
        }

        public void AddCollider(AMagicaBodyParamColliderController colliderController)
        {
            if (colliderController == null || colliderController.Collider == null || string.IsNullOrEmpty(colliderController.Category))
                return;

            if (colliderCategoryDatas == null)
                colliderCategoryDatas = new List<MagicaColliderCategoryData>();

            MagicaColliderCategoryData target = null;
            foreach (var data in colliderCategoryDatas)
            {
                if (data != null && string.Equals(data.Category, colliderController.Category, System.StringComparison.Ordinal))
                {
                    target = data;
                    break;
                }
            }

            if (target == null)
            {
                target = new MagicaColliderCategoryData { Category = colliderController.Category };
                colliderCategoryDatas.Add(target);
            }

            if (!target.ColliderControllers.Contains(colliderController))
                target.ColliderControllers.Add(colliderController);
        }

        public void RefreshCollider()
        {
            if (clothControllers == null)
                return;

            foreach (var controller in clothControllers)
                controller?.RefreshCollider();
        }

        public void ClearCollider(bool withCategory = true)
        {
            if (clothControllers != null)
                foreach (var controller in clothControllers)
                    controller?.ClearCollider(withCategory);

            if (withCategory && colliderCategoryDatas != null)
                colliderCategoryDatas.Clear();
        }

        static void AddUniqueControllers(
            List<AMagicaBodyParamColliderController> result,
            IReadOnlyList<AMagicaBodyParamColliderController> controllers)
        {
            if (result == null || controllers == null)
                return;

            foreach (var controller in controllers)
                if (controller != null && !result.Contains(controller))
                    result.Add(controller);
        }


        public void ApplyBodyParam(float height, float bust, float head)
        {
            // Game RVA 0x4930970 dispatches the normalized extension to every
            // cloth/collider; it does not reinitialize or rebuild the groups.
            if (clothControllers != null)
                foreach (var controller in clothControllers)
                    if (controller != null)
                        AffectedByBodyParamExtensions.ApplyBodyParam(controller, height, bust, head);

            if (colliderCategoryDatas == null) return;
            foreach (var category in colliderCategoryDatas)
            {
                if (category?.ColliderControllers == null) continue;
                foreach (var controller in category.ColliderControllers)
                    if (controller != null)
                        AffectedByBodyParamExtensions.ApplyBodyParam(controller, height, bust, head);
            }
        }
    }
}

namespace PRISM.Module.CustomMagicaCloth.SkirtConstraint
{
    [System.Serializable]
    public sealed class BoneAxisData
    {
        public Transform Bone;
        public Vector3 Axis;
    }

    [System.Serializable]
    public struct RootBoneSerializeData
    {
        public int RootBoneIndex;
        public Vector3 LeftCenterToRootDirection;
        public Vector3 RightCenterToRootDirection;
        public int BoneCount;
        public bool NotReachLowLegBone;
        public float LeftRightImbalance;
    }

    [System.Serializable]
    public struct BoneSerializeData
    {
        public Vector3 InitLocalChildPosition;
        public Vector3 InitLocalPosition;
        public Quaternion InitLocalRotation;
    }

    [DisallowMultipleComponent]
    [RequireComponent(typeof(PRISM.Module.CustomMagicaCloth.MagicaClothController))]
    public sealed class SkirtConstraint : MonoBehaviour
    {
        public enum LeftRightImbalanceType
        {
            LegWeightSum = 0,
            PreCalculation = 1,
        }

        public enum LowLegConstraintType
        {
            SimpleInterp = 0,
            UsingBonePosition = 1,
        }

        [SerializeField, HideInInspector] private PRISM.Module.CustomMagicaCloth.MagicaClothController clothController;
        [SerializeField, Range(0, 1)] private float weight;
        [SerializeField] private LeftRightImbalanceType leftRightImbalanceType;
        [SerializeField, Range(0, 90)] private float borderMinAngle;
        [SerializeField, Range(0, 90)] private float borderMaxAngle;
        [SerializeField, HideInInspector] private bool constraintLowLegBone;
        [SerializeField, HideInInspector] private LowLegConstraintType lowLegConstraintType;
        [SerializeField, HideInInspector] private BoneAxisData hipData;
        [SerializeField, HideInInspector] private BoneAxisData leftUpLegData;
        [SerializeField, HideInInspector] private BoneAxisData rightUpLegData;
        [SerializeField, HideInInspector] private BoneAxisData leftLowLegData;
        [SerializeField, HideInInspector] private BoneAxisData rightLowLegData;
        [SerializeField, HideInInspector] private float lowLegToFootLength;
        [SerializeField, HideInInspector] private RootBoneSerializeData[] rootBoneDataArray;
        [SerializeField, HideInInspector] private BoneSerializeData[] boneDataArray;
        [SerializeField, HideInInspector] private Transform[] boneTransformArray;
        private float heightScale = 1f;

        public float Weight => weight;
        public float BorderMinAngle => borderMinAngle;
        public float BorderMaxAngle => borderMaxAngle;
        public bool ConstraintLowLegBone => constraintLowLegBone;
        public BoneAxisData HipData => hipData;
        public BoneAxisData LeftUpLegData => leftUpLegData;
        public BoneAxisData RightUpLegData => rightUpLegData;
        public BoneAxisData LeftLowLegData => leftLowLegData;
        public BoneAxisData RightLowLegData => rightLowLegData;
        public int BoneTransformCount => boneTransformArray != null ? boneTransformArray.Length : 0;
        public float HeightScale => heightScale;
        public MagicaClothController ClothController => clothController != null ? clothController : (clothController = GetComponent<MagicaClothController>());
        public float LowLegToFootScaledLength => lowLegToFootLength * Mathf.Max(0.0001f, heightScale);
        public LeftRightImbalanceType ImbalanceType => leftRightImbalanceType;
        public LowLegConstraintType LowLegMode => lowLegConstraintType;
        public IReadOnlyList<RootBoneSerializeData> RootBoneDataArray => rootBoneDataArray ?? System.Array.Empty<RootBoneSerializeData>();
        public IReadOnlyList<BoneSerializeData> BoneDataArray => boneDataArray ?? System.Array.Empty<BoneSerializeData>();
        public IReadOnlyList<Transform> BoneTransformArray => boneTransformArray ?? System.Array.Empty<Transform>();

        public void OnSetAdditiveAnimation(bool isDoAdditiveAnim)
        {
            if (ClothController != null && ClothController.IsSupportedAdditiveAnimation)
                enabled = !isDoAdditiveAnim;
        }
        public Transform GetBoneTransform(int index) =>
            boneTransformArray != null && index >= 0 && index < boneTransformArray.Length ? boneTransformArray[index] : null;
        public void SetBoneTransform(int index, Transform bone)
        {
            if (boneTransformArray == null || index < 0 || index >= boneTransformArray.Length) return;
            boneTransformArray[index] = bone;
        }
        public void SetHeightScale(float value) => heightScale = value;
    }
}
