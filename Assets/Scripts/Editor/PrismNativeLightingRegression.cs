using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

/// <summary>Real bundled shaders, real preparation/draw helpers, no screenshot parity claim.</summary>
public static class PrismNativeLightingRegression
{
    public static void RunBatchAndBuild()
    {
        try
        {
            Run();
            PrismViewerPlayerBuilder.BuildWindowsPlayerBatch();
        }
        catch (Exception ex)
        {
            Debug.LogError("[NativeLightingRegression] FAIL " + ex);
            EditorApplication.Exit(1);
        }
    }

    public static void Run()
    {
        var pass = typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass", BindingFlags.NonPublic);
        if (pass == null) throw new Exception("Native draw helper missing");
        var sanitize = pass.GetMethod("SanitizeMaterialForViewer", BindingFlags.NonPublic | BindingFlags.Static);
        var lift = pass.GetMethod("LiftNativeAnim2D3DBodyMaterial", BindingFlags.NonPublic | BindingFlags.Static);
        if (sanitize == null || lift == null) throw new Exception("Native material methods missing");
        var count = 0;
        foreach (var family in new[] { "Anim2D3D/CharacterOutline", "Anim2D3D/Hair" })
        {
            if (!RecoveredPrismOriginalShaders.TryGetCompatibleShader(family, false, family.EndsWith("Hair"), out var shader, out var reason) || shader.name != family)
                throw new Exception("Cannot test exact bundled family " + family + ": " + reason);
            foreach (var caseId in new[] { 0, 1, 2 })
            {
                var material = new Material(shader) { name = caseId == 1 ? "m_face_regression" : "native_regression" };
                try
                {
                    var bright = caseId == 2 ? Color.black : new Color(.5019608f, .4941176f, .4862745f, 1);
                    var dark = caseId == 1 ? new Color(.8f, .6f, .3f, 1) : new Color(.0763617f, .4150943f, .4129229f, 1);
                    var color = caseId == 2 ? new Color(0, 0, 0, .1f) : new Color(.8f, .6f, .3f, 1);
                    var influence = caseId == 1 ? .67f : 1f;
                    var shade = family.EndsWith("Hair") ? 0f : 1f;
                    var effect = caseId == 1 ? .73f : .3f;
                    material.SetColor("_Color", color);
                    material.SetColor("_BrightColor", bright);
                    material.SetColor("_DarkColor", dark);
                    material.SetFloat("_LightInfluence", influence);
                    material.SetFloat("_ShadeOn", shade);
                    material.SetFloat("_ShadeEffect", effect);
                    var outlineWidth=caseId==0 ? 0f : .0006f;
                    material.SetFloat("_OutlineWidth",outlineWidth);
                    // Black specular / transparent emission are authored data, not missing values.
                    material.SetColor("_SpecularColor", Color.black);
                    material.SetColor("_EmissionColor", Color.clear);
                    if(material.HasProperty("_PersonalLight")) material.SetColor("_PersonalLight",new Color(.2f,.4f,.6f,1));
                    var rim=new Texture2D(1,1) { name="authored_rim_regression" };
                    material.SetTexture("_RimTex",rim);
                    material.DisableKeyword("ENABLE_TOON_RIM_LIGHT");
                    material.DisableKeyword("ENABLE_DEPTH_OFFSET_RIM_LIGHT");
                    try
                    {
                    for (var repeat = 0; repeat < 3; repeat++)
                    {
                        RecoveredPrismOriginalShaders.PrepareMaterial(material);
                        sanitize.Invoke(null, new object[] { material });
                        lift.Invoke(null, new object[] { material });
                        CheckColor(material, "_Color", color);
                        CheckColor(material, "_BrightColor", bright);
                        CheckColor(material, "_DarkColor", dark);
                        CheckFloat(material, "_LightInfluence", influence);
                        CheckFloat(material, "_ShadeOn", shade);
                        CheckFloat(material, "_ShadeEffect", effect);
                        CheckFloat(material, "_OutlineWidth", outlineWidth);
                        CheckColor(material,"_SpecularColor",Color.black);
                        CheckColor(material,"_EmissionColor",Color.clear);
                        if(material.HasProperty("_PersonalLight")) CheckColor(material,"_PersonalLight",new Color(.2f,.4f,.6f,1));
                        if(material.IsKeywordEnabled("ENABLE_TOON_RIM_LIGHT") || material.IsKeywordEnabled("ENABLE_DEPTH_OFFSET_RIM_LIGHT"))
                            throw new Exception("Texture presence incorrectly enabled a lighting variant");
                        // Lighting preservation must not undo single-viewer slot remapping.
                        CheckFloat(material, "_CharacterIndex", 0);
                    }
                    }
                    finally { UnityEngine.Object.DestroyImmediate(rim); }
                    count++;
                }
                finally { UnityEngine.Object.DestroyImmediate(material); }
            }
        }
        RecoveredPrismShaderGlobals.BindGlobal();
        if (!Mathf.Approximately(Shader.GetGlobalFloat("_DiffuseBorder"), .45f) ||
            !Mathf.Approximately(Shader.GetGlobalFloat("_DiffuseBlur"), .05f))
            throw new Exception("Missing capture-profile diffuse globals");
        Debug.Log("[NativeLightingRegression] PASS cases=" + count + " repeats=3 marker=" + RecoveredPrismRendererFeature.ForceDrawBuildMarker);
    }

    private static void CheckFloat(Material m, string property, float expected)
    {
        if (!m.HasProperty(property) || !Mathf.Approximately(m.GetFloat(property), expected))
            throw new Exception(m.shader.name + " changed " + property + " expected=" + expected);
    }

    private static void CheckColor(Material m, string property, Color expected)
    {
        if (!m.HasProperty(property) || ((Vector4)m.GetColor(property) - (Vector4)expected).sqrMagnitude > 1e-10f)
            throw new Exception(m.shader.name + " changed " + property + " expected=" + expected);
    }
}
