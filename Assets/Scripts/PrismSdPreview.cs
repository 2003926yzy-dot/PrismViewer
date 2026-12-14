using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

// Separate model family: the dress Animator owns the shipped SD Avatar.
internal sealed class PrismSdPreview
{
    [Serializable]
    internal sealed class Part
    {
        public string role, id, address, bundle;
        public bool available;
        public int meshCount;
        public string[] deps;
    }

    [Serializable]
    sealed class Catalog { public Part[] parts; }

    internal static GameObject RenderRoot { get; private set; }
    internal static GameObject RenderHead { get; private set; }
    static Dictionary<Material, int> _drawPasses = new();
    static readonly UnityEngine.Rendering.ShaderTagId LightMode = new("LightMode");
    static readonly UnityEngine.Rendering.ShaderTagId Forward = new("UniversalForward");
    internal static bool TryGetAuthoredPass(Material material, out int pass) => _drawPasses.TryGetValue(material, out pass);
    internal static bool UsesAuthoredMaterial(Material material) => _drawPasses.ContainsKey(material);
    internal Part[] Parts { get; }
    internal Animator Animator { get; private set; }
    internal string Error { get; private set; }
    internal AnimationClip Clip { get; private set; }
    PlayableGraph _motion;
    AnimationClipPlayable _playable;

    internal PrismSdPreview()
    {
        var path = Path.Combine(Application.streamingAssetsPath, "PrismData", "prism_sd_model_catalog.json");
        Parts = JsonUtility.FromJson<Catalog>(File.ReadAllText(path)).parts;
    }

    internal IEnumerable<Part> Options(string role, string id) => Parts.Where(p => p.role == role &&
        (p.id == id || (role == "dress" || role == "acce") && p.id == "00"));

    internal IEnumerator Load(Part body, Part head, Part hair, Part[] accessories)
    {
        Error = null;
        if (body == null || head == null || hair == null || accessories == null)
        {
            Error = "SD 头部、发型或身体未选定。";
            yield break;
        }
        var parts = new[] { body, head, hair }.Concat(accessories).ToArray();
        var prefabs = new GameObject[parts.Length];
        var requested = new HashSet<string>(StringComparer.Ordinal);
        var manager = BundleManager.Instance;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (!part.available)
            {
                Error = "本机 SD 资源不完整：" + part.address;
                yield break;
            }
            var depMissing = false;
            foreach (var dep in part.deps)
            {
                if (!requested.Add(dep)) continue;
                yield return manager.LoadWithDepsAsync(dep, result => depMissing = result == null);
                if (depMissing)
                {
                    Error = $"SD 部件依赖未加载：{part.address} ({dep})";
                    yield break;
                }
            }
            AssetBundle bundle = null;
            yield return manager.LoadWithDepsAsync(part.bundle, result => bundle = result);
            if (bundle == null)
            {
                Error = "无法读取 SD 部件：" + part.address;
                yield break;
            }
            var request = bundle.LoadAssetAsync<GameObject>(part.address);
            yield return request;
            prefabs[i] = request.asset as GameObject;
            if (prefabs[i] == null)
            {
                Error = "SD 包里未找到指定预制体：" + part.address;
                yield break;
            }
        }

        var staged = new GameObject("SD_" + head.id + "_" + Path.GetFileNameWithoutExtension(body.address));
        staged.SetActive(false);
        var committed = false;
        var materials = new Dictionary<Material, Material>();
        var passes = new Dictionary<Material, int>();
        PrismCharacterSkinColors.SkinColors? skinColors =
            int.TryParse(head.id, out var characterId) && PrismCharacterSkinColors.TryGet(characterId, out var palette)
                ? palette : null;
        try
        {
            RecoveredPrismShaderGlobals.Initialize();
            var instances = new GameObject[prefabs.Length];
            for (var i = 0; i < instances.Length; i++)
            {
                var instance = UnityEngine.Object.Instantiate(prefabs[i], staged.transform, false);
                instance.name = prefabs[i].name;
                MagicaClothRuntimeActivator.NeutralizeAutoBuild(instance);
                var bound = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true).Count(r => r.sharedMesh != null)
                    + instance.GetComponentsInChildren<MeshFilter>(true).Count(r => r.sharedMesh != null);
                if (bound < parts[i].meshCount)
                    throw new InvalidOperationException($"SD 网格未完整加载：{parts[i].address} ({bound}/{parts[i].meshCount})");
                PrepareMaterials(instance, parts[i].role, skinColors, materials, passes);
                instances[i] = instance;
            }
            var animator = instances[0].GetComponent<Animator>();
            if (!UsesSdAvatar(animator))
                throw new InvalidOperationException("服装没有绑定原版 SD_Body_00Avatar。");
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var headBone = instances[0].GetComponentsInChildren<Transform>(true)
                .SingleOrDefault(t => t.name == "Head" && t.parent != null && t.parent.name == "Neck");
            if (headBone == null)
                throw new InvalidOperationException("SD 身体内找不到 Neck/Head。");
            for (var i = 1; i < instances.Length; i++)
                instances[i].transform.SetParent(headBone, true);
            // Keep optional prefab renderers in their authored state. Do not
            // force masks, tears, holders or alternate skin meshes visible.
            Clear();
            RenderRoot = staged;
            RenderHead = instances[1];
            _drawPasses = passes;
            Animator = animator;
            staged.SetActive(true);
            RecoveredPrismRendererFeature.InvalidateDrawList();
            Frame();
            committed = true;
            Debug.Log($"[SDPreview] equipped char={head.id} avatar={animator.avatar.name} " +
                $"dress={body.address} hair={hair.address} accessories={accessories.Length}");
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Debug.LogWarning("[SDPreview] " + ex);
        }
        finally
        {
            if (!committed)
            {
                if (staged != null) UnityEngine.Object.Destroy(staged);
                foreach (var material in materials.Values) UnityEngine.Object.Destroy(material);
            }
        }
    }

    static void PrepareMaterials(GameObject part, string role, PrismCharacterSkinColors.SkinColors? skinColors,
        Dictionary<Material, Material> materials, Dictionary<Material, int> passes)
    {
        var probe = Environment.GetCommandLineArgs().Contains("-prismSdPreviewProbe");
        foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
        {
            var slots = renderer.sharedMaterials;
            for (var i = 0; i < slots.Length; i++)
            {
                var source = slots[i];
                if (source == null)
                    throw new InvalidOperationException($"SD 原始材质未绑定：{part.name}/{renderer.name}[{i}]");
                if (!materials.TryGetValue(source, out var material))
                {
                    var original = source.shader;
                    var shader = original;
                    // This exact shader's color pass is rebuilt from its bundled
                    // D3D11 programs; the original bundle has no usable pass in
                    // the Windows Player. Do not substitute CharacterOutline.
                    if (original != null && original.name == "Anim2D3D/Character Unlit")
                        shader = Resources.Load<Shader>("PrismSdCharacterUnlit");
                    var forward = FindForwardPass(shader);
                    if (forward < 0)
                        throw new InvalidOperationException($"SD 着色器缺少可用的原版颜色通道：{part.name}/{source.name} ({original?.name})");

                    material = new Material(source) { name = source.name };
                    materials.Add(source, material);
                    if (shader != original)
                    {
                        material.shader = shader;
                        material.renderQueue = source.rawRenderQueue;
                        material.SetKeyword(new UnityEngine.Rendering.LocalKeyword(shader, "_ALPHATEST_ON"),
                            source.IsKeywordEnabled("_ALPHATEST_ON"));
                    }
                    passes.Add(material, forward);
                    if (probe)
                        VerifyMaterial(source, material, forward);
                    if (skinColors is { } colors)
                    {
                        // SD serializes neutral skin parameters just like the
                        // ordinary prefabs. Apply the character palette with
                        // the same GPU color-space encoding after cloning.
                        if (role == "dress")
                            PrismCharacterSkinColors.ApplyDressPrimary(material, source.name, colors);
                        else if (role == "head" && source.name == "SD_face")
                            PrismCharacterSkinColors.ApplyFaceMeta(material, colors);
                    }
                }
                slots[i] = material;
            }
            renderer.sharedMaterials = slots;
        }
    }

    static int FindForwardPass(Shader shader)
    {
        if (shader == null || !shader.isSupported) return -1;
        for (var pass = 0; pass < shader.passCount; pass++)
            if (shader.FindPassTagValue(pass, LightMode) == Forward) return pass;
        return -1;
    }

    static void VerifyMaterial(Material source, Material target, int pass)
    {
        var shader = target.shader;
        if (source.rawRenderQueue != target.rawRenderQueue)
            throw new InvalidOperationException($"SD material queue changed: {source.name}");
        for (var index = 0; index < shader.GetPropertyCount(); index++)
        {
            var key = shader.GetPropertyName(index);
            if (!source.HasProperty(key)) continue;
            var same = shader.GetPropertyType(index) switch
            {
                UnityEngine.Rendering.ShaderPropertyType.Texture => source.GetTexture(key) == target.GetTexture(key) &&
                    source.GetTextureScale(key) == target.GetTextureScale(key) && source.GetTextureOffset(key) == target.GetTextureOffset(key),
                UnityEngine.Rendering.ShaderPropertyType.Color => source.GetColor(key) == target.GetColor(key),
                UnityEngine.Rendering.ShaderPropertyType.Vector => source.GetVector(key) == target.GetVector(key),
                UnityEngine.Rendering.ShaderPropertyType.Int => source.GetInteger(key) == target.GetInteger(key),
                _ => source.GetFloat(key).Equals(target.GetFloat(key))
            };
            if (!same) throw new InvalidOperationException($"SD material input changed: {source.name}/{key}");
        }
        if (source.IsKeywordEnabled("_ALPHATEST_ON") != target.IsKeywordEnabled("_ALPHATEST_ON"))
            throw new InvalidOperationException($"SD alpha-clip keyword changed: {source.name}");
        Debug.Log($"[SDShaderProbe] {source.name}: {source.shader.name} (supported={source.shader.isSupported}) " +
            $"-> {shader.name} forward={pass} queue={target.renderQueue} authoredInputs=True");
    }

    internal IEnumerator Play(PrismAnimationClipCatalog.Clip entry)
    {
        Error = null;
        if (Animator == null || !entry.IsSDMotion || !entry.IsHumanoid)
            yield break;
        AssetBundle bundle = null;
        yield return BundleManager.Instance.LoadWithDepsAsync(entry.Bundle, result => bundle = result);
        if (bundle == null)
        {
            Error = "找不到 SD 动作包：" + entry.Address;
            yield break;
        }
        var request = bundle.LoadAssetAsync<AnimationClip>(entry.Address);
        yield return request;
        var clip = request.asset as AnimationClip;
        if (clip == null || !clip.humanMotion || !string.Equals(clip.name, entry.Name, StringComparison.Ordinal))
        {
            Error = "SD 动作与原始索引不匹配：" + entry.Address;
            yield break;
        }
        Stop();
        Animator.Rebind();
        Animator.Update(0f);
        _motion = CreateMotionGraph(Animator, clip, out _playable);
        Clip = clip;
        _motion.Evaluate(0);
        Debug.Log($"[SDPreview] motion={entry.Address} length={clip.length:F3} avatar={Animator.avatar.name}");
    }

    internal static bool UsesSdAvatar(Animator animator) => animator != null && animator.avatar != null &&
        animator.avatar.isValid && animator.avatar.isHuman && animator.avatar.name == "SD_Body_00Avatar";

    internal static PlayableGraph CreateMotionGraph(Animator animator, AnimationClip clip, out AnimationClipPlayable playable)
    {
        var graph = PlayableGraph.Create("Prism SD motion");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        playable = AnimationClipPlayable.Create(graph, clip);
        playable.SetApplyFootIK(false);
        playable.SetTime(0d);
        playable.SetDuration(double.PositiveInfinity);
        var output = AnimationPlayableOutput.Create(graph, "SD", animator);
        output.SetSourcePlayable(playable);
        output.SetWeight(1f);
        graph.Play();
        return graph;
    }

    internal void Tick(float delta)
    {
        if (!_motion.IsValid() || Clip == null) return;
        if (_playable.GetTime() + delta >= Clip.length)
            _playable.SetTime((_playable.GetTime() + delta) % Clip.length - delta);
        _motion.Evaluate(delta);
    }

    internal void Stop()
    {
        if (_motion.IsValid()) _motion.Destroy();
        if (Clip != null && Animator != null)
        {
            Animator.Rebind();
            Animator.Update(0);
        }
        Clip = null;
    }

    internal void Clear()
    {
        Stop();
        if (RenderRoot != null)
        {
            RenderRoot.SetActive(false);
            UnityEngine.Object.Destroy(RenderRoot);
        }
        RenderRoot = RenderHead = null;
        foreach (var material in _drawPasses.Keys) UnityEngine.Object.Destroy(material);
        _drawPasses.Clear();
        Animator = null;
        RecoveredPrismRendererFeature.InvalidateDrawList();
    }

    internal static void Frame()
    {
        if (RenderRoot == null) return;
        var renderers = RenderRoot.GetComponentsInChildren<Renderer>()
            .Where(r => r.enabled && r.bounds.size.sqrMagnitude > 0f).ToArray();
        var camera = Camera.main?.GetComponent<OrbitCamera>();
        if (renderers.Length == 0 || camera == null) return;
        var bounds = renderers[0].bounds;
        foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
        var face = RenderHead.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == "face");
        if (face != null) camera.SetCharacterFacing(face.transform.forward);
        camera.FocusBounds(bounds);
    }
}
