using UnityEngine;

/// <summary>
/// Keeps common viewer shaders referenced so Player builds don't strip them.
/// Prefer Resources material over Shader.Find (Find fails for stripped custom shaders).
/// </summary>
public static class PrismShaderBootstrap
{
    static Material _keepAlive;
    static Shader _viewerUnlit;
    static Shader _viewerOutline;
    static Shader _screenOutline;
    static Material _screenOutlineTemplate;
    static Shader _fullscreenTint;
    static Material _fullscreenTintTemplate;
    static Shader _toon;
    static Shader _face;
    static Shader _hair;
    static Shader _eyeBall;
    static Shader _scenePreview;
    static Material _viewerUnlitTemplate;
    static Material _viewerOutlineTemplate;

    public static Shader ViewerUnlitShader
    {
        get
        {
            EnsureLoaded();
            return _viewerUnlit;
        }
    }

    public static Material ViewerUnlitTemplate
    {
        get
        {
            EnsureLoaded();
            return _viewerUnlitTemplate;
        }
    }

    public static Shader ViewerOutlineShader
    {
        get
        {
            EnsureLoaded();
            return _viewerOutline;
        }
    }

    public static Shader ScreenOutlineShader
    {
        get
        {
            EnsureLoaded();
            return _screenOutline;
        }
    }

    public static Shader FullscreenTintShader
    {
        get { EnsureLoaded(); return _fullscreenTint; }
    }

    public static Material FullscreenTintTemplate
    {
        get { EnsureLoaded(); return _fullscreenTintTemplate; }
    }

    public static Material ScreenOutlineTemplate
    {
        get
        {
            EnsureLoaded();
            return _screenOutlineTemplate;
        }
    }

    public static Material ViewerOutlineTemplate
    {
        get
        {
            EnsureLoaded();
            return _viewerOutlineTemplate;
        }
    }

    public static Shader ToonShader { get { EnsureLoaded(); return _toon; } }
    public static Shader FaceShader { get { EnsureLoaded(); return _face; } }
    public static Shader HairShader { get { EnsureLoaded(); return _hair; } }
    public static Shader EyeBallShader { get { EnsureLoaded(); return _eyeBall; } }
    public static Shader ScenePreviewShader { get { EnsureLoaded(); return _scenePreview; } }

    public static Shader GetPinnedShader(string shaderName)
    {
        EnsureLoaded();
        return shaderName switch
        {
            "Prism/ViewerUnlit" => _viewerUnlit,
            "Prism/ViewerOutline" => _viewerOutline,
            "Prism/ScreenOutline" => _screenOutline,
            "Prism/FullscreenTint" => _fullscreenTint,
            "Prism/Toon" => _toon,
            "Prism/Face" => _face,
            "Prism/Hair" => _hair,
            "Prism/EyeBall" => _eyeBall,
            "Prism/ScenePreview" => _scenePreview,
            _ => null
        };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void KeepShaders()
    {
        EnsureLoaded();
        if (_viewerUnlit != null)
            Debug.Log($"[ShaderBoot] keep-alive shaders viewer={NameOrNull(_viewerUnlit)}, outline={NameOrNull(_viewerOutline)}, screenOutline={NameOrNull(_screenOutline)}, fullscreenTint={NameOrNull(_fullscreenTint)}, toon={NameOrNull(_toon)}, face={NameOrNull(_face)}, hair={NameOrNull(_hair)}, eye={NameOrNull(_eyeBall)}, scene={NameOrNull(_scenePreview)}");
        else if (_keepAlive != null)
            Debug.Log($"[ShaderBoot] keep-alive shader={_keepAlive.shader.name}");
        else
            Debug.LogWarning("[ShaderBoot] No common shader found at boot. CharacterLoader will try fallbacks.");
    }

    static void EnsureLoaded()
    {
        if (_viewerUnlit != null)
            return;

        // Resources material is a hard reference — Unity includes its shader in the player.
        _scenePreview = LoadResourceShader("PrismScenePreview");
        _toon = LoadResourceShader("PrismToon");
        _face = LoadResourceShader("PrismFace");
        _hair = LoadResourceShader("PrismHair");
        _eyeBall = LoadResourceShader("PrismEyeBall");
        var fullscreenTintMat = Resources.Load<Material>("PrismFullscreenTint");
        if (fullscreenTintMat != null && fullscreenTintMat.shader != null)
        {
            _fullscreenTintTemplate = fullscreenTintMat;
            _fullscreenTint = fullscreenTintMat.shader;
        }
        var screenOutlineMat = Resources.Load<Material>("PrismScreenOutline");
        if (screenOutlineMat != null && screenOutlineMat.shader != null)
        {
            _screenOutlineTemplate = screenOutlineMat;
            _screenOutline = screenOutlineMat.shader;
        }
        var outlineMat = Resources.Load<Material>("PrismViewerOutline");
        if (outlineMat != null && outlineMat.shader != null)
        {
            _viewerOutlineTemplate = outlineMat;
            _viewerOutline = outlineMat.shader;
        }
        var resMat = Resources.Load<Material>("PrismViewerUnlit");
        if (resMat != null && resMat.shader != null)
        {
            _viewerUnlitTemplate = resMat;
            _viewerUnlit = resMat.shader;
            _keepAlive = new Material(resMat) { name = "PrismShaderKeepAlive", hideFlags = HideFlags.HideAndDontSave };
            return;
        }

        var names = new[]
        {
            "Prism/ViewerUnlit",
            "Universal Render Pipeline/Unlit",
            "Unlit/Color",
            "Unlit/Texture",
            "Sprites/Default",
            "UI/Default",
            "Standard",
        };

        foreach (var n in names)
        {
            var s = Shader.Find(n);
            if (s == null) continue;
            _viewerUnlit = s;
            _keepAlive = new Material(s) { name = "PrismShaderKeepAlive", hideFlags = HideFlags.HideAndDontSave };
            break;
        }
    }

    static Shader LoadResourceShader(string materialName)
    {
        var mat = Resources.Load<Material>(materialName);
        return mat != null ? mat.shader : null;
    }

    static string NameOrNull(Shader shader)
    {
        return shader != null ? shader.name : "NULL";
    }
}
