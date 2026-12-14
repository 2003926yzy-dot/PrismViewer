using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Path-3 (game render parity): live-game capture → viewer replay of the same
/// pass order, keywords, globals, and RT bindings.
///
/// Offline bundles alone cannot match the game. This module owns:
/// - policy switches for force-draw / solid debug fallback
/// - viewer-side snapshot dump (compare against RenderDoc notes)
/// - capture folder layout under Desktop\PrismViewer_logs\original_shaders\captures
///
/// Marker: game-render-parity-v1
/// </summary>
public static class GameRenderParity
{
    public const string Marker = "game-render-parity-v1";

    /// <summary>Root for RenderDoc + viewer dumps (Desktop logs).</summary>
    public static string CaptureRoot
    {
        get
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return Path.Combine(desktop, "PrismViewer_logs", "original_shaders", "captures");
        }
    }

    public static string ViewerDumpDir => Path.Combine(CaptureRoot, "viewer_side");
    public static string GameCaptureDir => Path.Combine(CaptureRoot, "game_side");

    /// <summary>
    /// When true (default for path 3): force-draw Anim2D3D by pass index only,
    /// no Unlit solid underlay (underlay caused pink/purple see-through look).
    /// </summary>
    public static bool SolidFallbackEnabled
    {
        get => RecoveredPrismRendererFeature.DrawSolidFallbackFirst;
        set => RecoveredPrismRendererFeature.DrawSolidFallbackFirst = value;
    }

    /// <summary>
    /// Native effects default: solid fallback OFF, endCamera overlay ON, authored outline ON.
    /// MainTex probe OFF after v11 RT proof — judge real Anim2D3D + dither0.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ApplyPath3Defaults()
    {
        RecoveredPrismRendererFeature.DrawSolidFallbackFirst = false;
        RecoveredPrismRendererFeature.DrawMainTexProbe = false;
        RecoveredPrismRendererFeature.UseEndCameraOverlay = true;
        // Draw the authored character outlines with the character composite.
        RecoveredPrismRendererFeature.ForceDrawOutline = true;
        RecoveredPrismRendererFeature.PreferUrpAnim2D3DDraw = false;
        RecoveredPrismRendererFeature.PreferNativeAnim2D3DBody = true;
        EnsureCaptureFolders();
        Debug.Log($"[GameRenderParity] {Marker} defaults: solidFallback=OFF mainTexProbe=OFF outline=CHARACTER preferUrp=OFF nativeBody=ON endCamera=safe-src dither0 captureRoot={CaptureRoot}");
    }

    /// <summary>Killswitch: body-only force-draw (v13 behavior).</summary>
    public static bool OutlineEnabled
    {
        get => RecoveredPrismRendererFeature.ForceDrawOutline;
        set => RecoveredPrismRendererFeature.ForceDrawOutline = value;
    }

    /// <summary>Opt-in URP ShaderTag path (experimental; skips endCamera force-draw).</summary>
    public static bool PreferUrpDraw
    {
        get => RecoveredPrismRendererFeature.PreferUrpAnim2D3DDraw;
        set => RecoveredPrismRendererFeature.PreferUrpAnim2D3DDraw = value;
    }

    public static void EnsureCaptureFolders()
    {
        try
        {
            Directory.CreateDirectory(ViewerDumpDir);
            Directory.CreateDirectory(GameCaptureDir);
            var readme = Path.Combine(CaptureRoot, "README_PATH3.txt");
            if (!File.Exists(readme))
                File.WriteAllText(readme, BuildReadme(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[GameRenderParity] EnsureCaptureFolders: " + ex.Message);
        }
    }

    /// <summary>
    /// Dump current viewer Anim2D3D materials for side-by-side with RenderDoc bindings_notes.
    /// Hotkey: F8 in ViewerUI.
    /// </summary>
    public static string DumpViewerSideSnapshot(string label = null)
    {
        EnsureCaptureFolders();
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var tag = string.IsNullOrEmpty(label) ? "snapshot" : SanitizeFile(label);
        var path = Path.Combine(ViewerDumpDir, $"{stamp}_{tag}.txt");

        var sb = new StringBuilder(8192);
        sb.AppendLine($"# {Marker}");
        sb.AppendLine($"time={DateTime.Now:O}");
        sb.AppendLine($"originalOn={CharacterLoader.UseOriginalGameShaders}");
        sb.AppendLine($"solidFallback={SolidFallbackEnabled}");
        sb.AppendLine($"forceDrawOutline={RecoveredPrismRendererFeature.ForceDrawOutline}");
        sb.AppendLine($"preferUrp={RecoveredPrismRendererFeature.PreferUrpAnim2D3DDraw}");
        sb.AppendLine($"preferNativeBody={RecoveredPrismRendererFeature.PreferNativeAnim2D3DBody}");
        sb.AppendLine($"endCameraOverlay={RecoveredPrismRendererFeature.UseEndCameraOverlay}");
        sb.AppendLine($"forceDrawMarker={RecoveredPrismRendererFeature.ForceDrawBuildMarker}");
        sb.AppendLine($"sbCaptureSource={RecoveredPrismShaderGlobals.CaptureSource}");
        sb.AppendLine($"selfShadowMapValid={PrismCharSelfShadow.MapValidThisFrame}");
        sb.AppendLine($"selfShadowEnabled={PrismCharSelfShadow.Enabled}");
        sb.AppendLine($"unity={Application.unityVersion}");
        sb.AppendLine($"product={Application.productName}");
        sb.AppendLine();
        sb.AppendLine("## Compare with game_side/bindings_notes.txt + auto_main_color_binds.txt");
        sb.AppendLine("## Focus: shader, forceDrawPasses, keywords, _MainTex/_BaseTex, _CharacterIndex, selfShadowKw");
        sb.AppendLine($"## policy solidFallback={SolidFallbackEnabled} outline={RecoveredPrismRendererFeature.ForceDrawOutline} eye=Prism bridge (not recovered EyeBall)");
        sb.AppendLine("## SB: AngelRing/PersonalLight/Dither from frame_stand auto_sb; ScaleZ/Outline/Eye = all-slot viewer defaults (no capture bins); mat CBs unrecoverable (D3D12 auto_cb empty)");
        sb.AppendLine("## SelfShadow: cast+bind; Prism/Toon|Hair sample map (eid3347 layout); original Anim2D3D still has full soft kernel");
        sb.AppendLine();

        var renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        var count = 0;
        var anim2d3d = 0;
        var prismEye = 0;
        var forceNamed = 0;
        var forceFallback0 = 0;
        for (var i = 0; i < renderers.Length; i++)
        {
            var r = renderers[i];
            if (r == null || !r.enabled)
                continue;
            var mats = r.sharedMaterials;
            if (mats == null)
                continue;

            for (var m = 0; m < mats.Length; m++)
            {
                var mat = mats[m];
                if (mat == null || mat.shader == null)
                    continue;
                var sn = mat.shader.name ?? "";
                if (sn.IndexOf("Anim2D3D", StringComparison.OrdinalIgnoreCase) < 0 &&
                    sn.IndexOf("Prism/", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                count++;
                if (sn.IndexOf("Anim2D3D", StringComparison.OrdinalIgnoreCase) >= 0)
                    anim2d3d++;
                if (sn.IndexOf("Prism/EyeBall", StringComparison.OrdinalIgnoreCase) >= 0)
                    prismEye++;

                sb.AppendLine($"--- [{count}] renderer={r.name} sub={m} ---");
                sb.AppendLine($"  mat={mat.name}");
                sb.AppendLine($"  shader={sn}");
                sb.AppendLine($"  supported={mat.shader.isSupported}");
                sb.AppendLine($"  queue={mat.renderQueue}");
                sb.AppendLine($"  passCount={mat.shader.passCount}");
                sb.AppendLine($"  FindPass FORWARD={mat.FindPass("FORWARD")} OUTLINE={mat.FindPass("FORWARD_OUTLINE")} LB_Mask00={mat.FindPass("LB_Mask00")}");
                if (AppendForceDrawPlan(sb, mat))
                    forceNamed++;
                else
                    forceFallback0++;
                sb.AppendLine($"  selfShadowKw={mat.IsKeywordEnabled("_PRISM_RECEIVE_SELF_SHADOW")}");
                AppendFloat(sb, mat, "_CharacterIndex");
                AppendColor(sb, mat, "_Color");
                AppendColor(sb, mat, "_PersonalLight");
                AppendColor(sb, mat, "_DarkColor");
                AppendColor(sb, mat, "_BrightColor");
                AppendFloat(sb, mat, "_ZWrite");
                AppendFloat(sb, mat, "_ZTest");
                AppendFloat(sb, mat, "_Cull");
                AppendFloat(sb, mat, "_UseAlphaClip");
                AppendFloat(sb, mat, "_StencilComp");
                AppendFloat(sb, mat, "_StencilPass");
                AppendFloat(sb, mat, "_OutlineStencilComp");
                AppendFloat(sb, mat, "_OutlineWidth");
                AppendColor(sb, mat, "_OutlineColor");
                AppendTex(sb, mat, "_MainTex");
                AppendTex(sb, mat, "_BaseTex");
                AppendTex(sb, mat, "_ShadeTex");
                AppendTex(sb, mat, "_BumpMap");
                AppendTex(sb, mat, "_OutlineTex");
                AppendTex(sb, mat, "_RimTex");
                AppendTex(sb, mat, "_MaskTex");
                AppendTex(sb, mat, "_SpecularMap");
                AppendKeywords(sb, mat);
                sb.AppendLine();
            }
        }

        sb.AppendLine($"## total materials logged={count} anim2d3d={anim2d3d} prismEye={prismEye}");
        sb.AppendLine($"## forceDraw namedPasses={forceNamed} fallbackPass0={forceFallback0}");
        sb.AppendLine($"## runtime ForceDrawOutline={RecoveredPrismRendererFeature.ForceDrawOutline} PreferUrp={RecoveredPrismRendererFeature.PreferUrpAnim2D3DDraw}");
        sb.AppendLine("## outline path: character hull with material width, color and texture");
        sb.AppendLine();
        sb.AppendLine("## Next (path 3)");
        sb.AppendLine("1. Diff this file vs game_side/bindings_notes.txt + auto_main_color_binds.txt");
        sb.AppendLine("2. Albedo class: dress _MainTex must be atlas-like (game t4), not env/shadow");
        sb.AppendLine("3. Keep selfShadowKw=false until Viewer has real depth map + matrix");
        sb.AppendLine("4. Outline: Anim2D3D FORWARD_OUTLINE after body; black OutlineTex forced white");
        sb.AppendLine("5. Patch only differences proven by capture (one variable at a time)");

        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        Debug.Log($"[GameRenderParity] dumped viewer snapshot materials={count} path={path}");
        return path;
    }

    /// <summary>
    /// Mirrors RecoveredPrismRendererFeature: body FORWARD (or pass0 fallback) then
    /// FORWARD_OUTLINE when ForceDrawOutline is enabled. LB_Mask00 is inventory-only.
    /// Returns true if any named body/outline pass was resolved.
    /// </summary>
    private static bool AppendForceDrawPlan(StringBuilder sb, Material mat)
    {
        var passCount = mat.shader != null ? mat.shader.passCount : 0;
        var parts = new List<string>(4);
        var named = false;

        var forward = mat.FindPass("FORWARD");
        if (forward >= 0 && forward < passCount)
        {
            parts.Add("FORWARD=" + forward);
            named = true;
        }
        else
        {
            parts.Add("fallback_pass0");
        }

        if (RecoveredPrismRendererFeature.ForceDrawOutline)
        {
            var outline = mat.FindPass("FORWARD_OUTLINE");
            if (outline < 0)
                outline = mat.FindPass("OUTLINE");
            if (outline >= 0 && outline < passCount)
            {
                parts.Add("FORWARD_OUTLINE=" + outline + "(draw)");
                named = true;
            }
            else
            {
                parts.Add("FORWARD_OUTLINE=-1(skip)");
            }
        }
        else
        {
            parts.Add("outline=OFF");
        }

        // Inventory only — not force-drawn in v14.
        var mask = mat.FindPass("LB_Mask00");
        if (mask >= 0 && mask < passCount)
            parts.Add("LB_Mask00=" + mask + "(inventory)");

        sb.AppendLine("  forceDrawPasses=[" + string.Join(", ", parts) + "]");
        return named;
    }

    private static void AppendFloat(StringBuilder sb, Material mat, string name)
    {
        if (!mat.HasProperty(name))
            return;
        sb.AppendLine($"  {name}={mat.GetFloat(name)}");
    }

    private static void AppendColor(StringBuilder sb, Material mat, string name)
    {
        if (!mat.HasProperty(name))
            return;
        var c = mat.GetColor(name);
        sb.AppendLine($"  {name}=({c.r:0.###},{c.g:0.###},{c.b:0.###},{c.a:0.###})");
    }

    private static void AppendTex(StringBuilder sb, Material mat, string name)
    {
        if (!mat.HasProperty(name))
            return;
        var t = mat.GetTexture(name);
        sb.AppendLine($"  {name}={(t != null ? t.name : "NULL")}");
    }

    private static void AppendKeywords(StringBuilder sb, Material mat)
    {
        try
        {
            var enabled = new List<string>();
            foreach (var k in mat.enabledKeywords)
            {
                var name = k.name;
                if (!string.IsNullOrEmpty(name))
                    enabled.Add(name);
            }

            enabled.Sort(StringComparer.Ordinal);
            sb.AppendLine("  enabledKeywords=[" + string.Join(", ", enabled) + "]");
        }
        catch
        {
            sb.AppendLine("  enabledKeywords=<unavailable>");
        }
    }

    private static string SanitizeFile(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return s;
    }

    private static string BuildReadme()
    {
        return
@"PATH 3 — Game render parity captures
====================================

Directories
-----------
game_side/     Put RenderDoc .rdc + exported DXBC + bindings_notes.txt HERE
viewer_side/   Auto dumps from Viewer (F8) for side-by-side compare

Minimum game capture (one idle stand pose frame)
------------------------------------------------
1. RenderDoc → Launch/Inject SONGforPRISM
2. Full character idle, face+hair+body in view
3. Capture 1 frame → game_side/frame_stand.rdc
4. For each of face / body / hair / eye main color pass:
   - Export PS (DXBC or disasm)
   - Note enabled keywords
   - Note texture resource names on slots
   - Note CBuffer / structured buffer slot0 values (PersonalLight, ScaleZ, …)
5. Write game_side/bindings_notes.txt using the template in this folder

Viewer
------
- Original Shaders ON
- Press F8 → writes viewer_side/<timestamp>_snapshot.txt
- Diff vs game_side/bindings_notes.txt
- Only change viewer when a capture proves a mismatch

What NOT to do
--------------
- Do not re-enable solid Unlit fallback for final parity (debug only)
- Do not re-bind face skeleton
- Do not treat isSupported=true as visual parity
";
    }
}
