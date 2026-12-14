using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// Lightweight serialization shells for PRISM/game components that are present
// on AssetBundle prefabs/scenes but are not needed for the viewer runtime yet.
// Matching class names prevents Unity native "referenced script is missing"
// spam that freezes the Editor console during deserialize.

public sealed class InverseConstrain : MonoBehaviour { }
public sealed class XRotConstrain : MonoBehaviour { }
public sealed class TwoBoneConstrain : MonoBehaviour { }
public sealed class QuaternionConstrain : MonoBehaviour { }
public sealed class FaceBoneController : MonoBehaviour { }
public sealed class ExpressionAndIkController : MonoBehaviour { }
public sealed class Render3DManager : MonoBehaviour { }

namespace Cinemachine
{
    // Package not installed; provide shell so AB cameras do not emit missing-script.
    public sealed class CinemachineBrain : MonoBehaviour { }
}

namespace ENTERPRISE.UI
{
    public sealed class ColorToOutlineForTextMeshProUGUI : MonoBehaviour { }
    public sealed class UITextMeshProUGUI : MonoBehaviour { }
}

namespace PRISM
{
    public interface IPartsMeta
    {
        IReadOnlyList<SkinnedMeshRenderer> MeshRenderers { get; }
        void LoadMeta(bool loadIfNeed = true);
        Transform SearchBone(string name);
        Transform SearchBoneStartsWith(string name);
    }

    [System.Serializable]
    public sealed class ApplyMaterialData
    {
        [SerializeField] private string id;
        [SerializeField] private List<Material> materials;
        [SerializeField] private int applyOrder;

        public string Id => id;
        public IReadOnlyList<Material> Materials => materials;
        public int ApplyOrder => applyOrder;
    }

    public sealed class MaterialHolderComponent : MonoBehaviour
    {
        [SerializeField] private List<ApplyMaterialData> applyMaterialDataList;
        public IReadOnlyList<ApplyMaterialData> ApplyMaterialDataList => applyMaterialDataList;
    }

    public sealed class ParentConstraint : MonoBehaviour { }
    public sealed class OutlineController : MonoBehaviour { }
    public sealed class ConeConstrain : MonoBehaviour { }
    public sealed class AnimatorLayerWeightReceiver : MonoBehaviour { }
    public sealed class CameraController : MonoBehaviour { }
    public sealed class FaceAnimParam : MonoBehaviour { }
    public sealed class LightDirectionConstraint : MonoBehaviour { }
    public sealed class RawImage4Normals : MonoBehaviour { }

    public sealed class DressMetaComponent : MonoBehaviour, IPartsMeta
    {
        [SerializeField] private List<Transform> searchTargetBones;
        [SerializeField] private SkinnedMeshRenderer[] meshRenderers;
        [SerializeField] private MeshRenderer[] materialHolderMeshRenderers;
        [SerializeField] private SwayBone swayBone;
        [SerializeField] private MonoBehaviour magicaClothGroup;
        [SerializeField] private ConeConstrain coneConstrain;
        [SerializeField] private List<MonoBehaviour> skirtConstraints;
        [SerializeField] private MaterialHolderComponent materialHolderComponent;
        private IReadOnlyList<ApplyMaterialData> applyMaterialDataList;
        private Transform dressRoot;

        public IReadOnlyList<SkinnedMeshRenderer> MeshRenderers => meshRenderers;
        public SwayBone SwayBone => swayBone;
        public MonoBehaviour MagicaClothGroup => magicaClothGroup;
        public IReadOnlyList<ApplyMaterialData> ApplyMaterialDataList => applyMaterialDataList ??= materialHolderComponent != null ? materialHolderComponent.ApplyMaterialDataList : null;
        public Transform DressRoot => dressRoot;
        public void LoadMeta(bool loadIfNeed = true) { if (dressRoot == null) dressRoot = transform; }
        public Transform SearchBone(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, false);
        public Transform SearchBoneStartsWith(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, true);
        public void AddSearchTargetBone(Transform bone) { searchTargetBones ??= new List<Transform>(); if (bone != null && !searchTargetBones.Contains(bone)) searchTargetBones.Add(bone); }
    }

    public sealed class AccessoryMetaComponent : MonoBehaviour, IPartsMeta
    {
        [SerializeField] private List<Transform> searchTargetBones;
        [SerializeField] private List<SkinnedMeshRenderer> meshRenderers;
        [SerializeField] private MeshRenderer[] materialHolderMeshRenderers;
        [SerializeField] private SwayBone swayBone;
        [SerializeField] private MonoBehaviour magicaClothGroup;
        [SerializeField] private MaterialHolderComponent materialHolderComponent;
        private IReadOnlyList<ApplyMaterialData> applyMaterialDataList;
        private Transform accessoryRoot;

        public IReadOnlyList<SkinnedMeshRenderer> MeshRenderers => meshRenderers;
        public SwayBone SwayBone => swayBone;
        public MonoBehaviour MagicaClothGroup => magicaClothGroup;
        public IReadOnlyList<ApplyMaterialData> ApplyMaterialDataList => applyMaterialDataList ??= materialHolderComponent != null ? materialHolderComponent.ApplyMaterialDataList : null;
        public void LoadMeta(bool loadIfNeed = true) { if (accessoryRoot == null) accessoryRoot = transform; }
        public Transform SearchBone(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, false);
        public Transform SearchBoneStartsWith(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, true);
    }

    public sealed class HairMetaComponent : MonoBehaviour, IPartsMeta
    {
        [SerializeField] private List<Transform> searchTargetBones;
        [SerializeField] private SkinnedMeshRenderer[] meshRenderers;
        [SerializeField] private MeshRenderer[] materialHolderMeshRenderers;
        [SerializeField] private SwayBone swayBone;
        [SerializeField] private MonoBehaviour magicaClothGroup;
        [SerializeField] private MaterialHolderComponent materialHolderComponent;
        private IReadOnlyList<ApplyMaterialData> applyMaterialDataList;
        private Transform hairRoot;

        public IReadOnlyList<SkinnedMeshRenderer> MeshRenderers => meshRenderers;
        public SwayBone SwayBone => swayBone;
        public MonoBehaviour MagicaClothGroup => magicaClothGroup;
        public IReadOnlyList<ApplyMaterialData> ApplyMaterialDataList => applyMaterialDataList ??= materialHolderComponent != null ? materialHolderComponent.ApplyMaterialDataList : null;
        public void LoadMeta(bool loadIfNeed = true) { if (hairRoot == null) hairRoot = transform; }
        public Transform SearchBone(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, false);
        public Transform SearchBoneStartsWith(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, true);
    }

    public sealed class FaceMetaComponent : MonoBehaviour, IPartsMeta
    {
        [SerializeField] private List<Transform> searchTargetBones;
        [SerializeField] private SkinnedMeshRenderer[] meshRenderers;
        [SerializeField] private MaterialHolderComponent materialHolderComponent;
        private Transform faceRoot;

        public IReadOnlyList<SkinnedMeshRenderer> MeshRenderers => meshRenderers;
        public void LoadMeta(bool loadIfNeed = true) { if (faceRoot == null) faceRoot = transform; }
        public Transform SearchBone(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, false);
        public Transform SearchBoneStartsWith(string name) => MetaSearchUtility.SearchBoneInTargets(searchTargetBones, name, true);
    }

    static class MetaSearchUtility
    {
        public static Transform SearchBoneInTargets(List<Transform> targets, string name, bool startsWith)
        {
            if (targets == null || string.IsNullOrEmpty(name)) return null;
            foreach (var t in targets)
            {
                if (t == null) continue;
                if (startsWith)
                {
                    if (t.name.StartsWith(name, System.StringComparison.OrdinalIgnoreCase))
                        return t;
                }
                else if (string.Equals(t.name, name, System.StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }
            return null;
        }
    }

    public sealed class DropShadowParameter : MonoBehaviour { }
    public sealed class SwitchModel : MonoBehaviour
    {
        [System.Serializable]
        public sealed class SwitchUnitData
        {
            public GameObject[] listMesh;
            public SwayString[] listSwayString;
        }

        [SerializeField] private string switchID;
        [SerializeField] private SwitchUnitData[] switchUnitData;
        [SerializeField] private Renderer[] switchMaterialRenderer;
        [SerializeField] private Texture2D[] texture;

        public string Id => switchID;

        public void SelectMeshes(int index)
        {
            if (switchUnitData == null || index < 0 || index >= switchUnitData.Length)
                throw new System.InvalidOperationException($"缺少模型切换资源 {switchID}[{index}]");
            for (var i = 0; i < switchUnitData.Length; ++i)
                foreach (var mesh in switchUnitData[i].listMesh)
                    if (mesh != null) mesh.SetActive(i == index);
        }
    }
    public sealed class AdditiveAnimation : MonoBehaviour { }
    public sealed class AnimationClipHolder : MonoBehaviour { }
    // Serialized on the original eyeball renderers. The Viewer samples these
    // references after its own body animation and MV camera have evaluated.
    public sealed class EyeController : MonoBehaviour
    {
        public GameObject baseObject;
        [SerializeField] GameObject headObject;
        [SerializeField] Transform targetTransform;
        public Texture2D[] paramTex;
        public bool left;
        public float hightLightTraceRate;
        public int eyeTargetNo, lastTargetNo, baseTarget;
        [SerializeField] Texture2D areaTex;

        public Transform Eye => baseObject != null ? baseObject.transform : null;
        public Transform Head => headObject != null ? headObject.transform : null;
        public Texture2D Area => areaTex;
    }
    public sealed class AngelRingController : MonoBehaviour
    {
        // Names/types match the serialized game component, including the object reference.
        public GameObject baseObject;
        [SerializeField] private Vector3 offset;
        [SerializeField] private float tiltTopRate;
        [SerializeField, UnityEngine.Serialization.FormerlySerializedAs("SphereRadius")]
        private float sphereRadius;
        [SerializeField] private bool left;
        private static readonly HashSet<AngelRingController> Active = new();
        public static IEnumerable<AngelRingController> ActiveControllers => Active;

        public Vector3 Offset => offset;
        public float TiltTopRate => tiltTopRate;
        public float SphereRadius => sphereRadius;
        public bool Left => left;
        private void OnEnable() => Active.Add(this);
        private void OnDisable() => Active.Remove(this);
        private void OnDestroy() => Active.Remove(this);

    }
    public sealed class HairZBiasController : MonoBehaviour { }
    public sealed class CyalumeClip : PlayableAsset
    {
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Create(graph);
    }

}

namespace PRISM.Rendering
{
    public sealed class CameraRenderData : MonoBehaviour { }
    public sealed class CharacterLighting : MonoBehaviour { }
}

namespace PRISM.Legacy
{
    public sealed class FaceController : MonoBehaviour { }
    public sealed class FaceBonePlayableGraph : MonoBehaviour { }
    public sealed class TimelineFaceController : MonoBehaviour { }
    public sealed class UISafeArea : MonoBehaviour { }
    public sealed class AnimationOverrideTrackAdditiveChanger : MonoBehaviour { }
}

namespace PRISM.Legacy.EditorOnly
{
    public sealed class TimelineSceneCriInitializerForEditorPreview : MonoBehaviour { }
}

namespace PRISM.Interactions
{
    public sealed class MusicRateSprites : MonoBehaviour { }
    public sealed class ButtonView : MonoBehaviour { }
    public sealed class DramaEyeController : MonoBehaviour { }
    public sealed class DramaSceneProps : MonoBehaviour { }
    public sealed class EyeHighlightFlipChecker : MonoBehaviour { }
    public sealed class LetterboxView : MonoBehaviour { }
    public sealed class TimelineScene : MonoBehaviour { }
    // TimelineSceneCharacter lives in TimelineSceneCharacter.cs
    public sealed class ViewStateChangerGameObject : MonoBehaviour { }
}

namespace PRISM.Interactions.Drama
{
    public sealed class DramaChoiceButtonGroupView : MonoBehaviour { }
    public sealed class DramaChoiceButtonView : MonoBehaviour { }
    public sealed class DramaNotificationReceiver : MonoBehaviour { }
    public sealed class DramaScene : MonoBehaviour { }
    public sealed class DramaSceneChoiceHandler : MonoBehaviour { }
    public sealed class DramaSceneDebugInformation : MonoBehaviour { }
    public sealed class DramaSceneDebugInput : MonoBehaviour { }
    public sealed class DramaSceneForEditorPreview : MonoBehaviour { }
    public sealed class DramaSceneGuidelines : MonoBehaviour { }
    public sealed class DramaSceneHandler : MonoBehaviour { }
    public sealed class DramaSceneJumpHandler : MonoBehaviour { }
    public sealed class DramaSceneOperationHandler : MonoBehaviour { }
    public sealed class DramaScenePhysicsHandler : MonoBehaviour { }
    public sealed class DramaSceneSoundHandler : MonoBehaviour { }
    public sealed class DramaSceneText : MonoBehaviour { }
    public sealed class DramaSceneTimeHandler : MonoBehaviour { }
}

namespace PRISM.Interactions.Drama.UI
{
    public sealed class DramaSubtitleView : MonoBehaviour { }
}

namespace PRISM.Timeline.PostProcess.UniversalRP
{
    public sealed class LdrBloomClip : PlayableAsset
    {
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Create(graph);
    }
}
