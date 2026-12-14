using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static class PrismSkinColorRegressionTests
{
    // Run with Unity -batchmode -executeMethod PrismSkinColorRegressionTests.Run.
    // GPU upload itself is verified separately by RenderDoc, not GetColor().
    public static void Run()
    {
        Material material = null;
        Texture2D albedo = null;
        try
        {
            var shader = Shader.Find("Prism/ViewerUnlit");
            Require(shader != null, "test shader must exist");
            material = new Material(shader) { name = "M_face" };
            albedo = new Texture2D(1, 1) { name = "18_face_00_col" };
            material.SetTexture("_MainTex", albedo);
            var pass = typeof(RecoveredPrismRendererFeature).GetNestedType(
                "DrawAnim2D3DForwardPass", BindingFlags.NonPublic);
            var face = pass.GetMethod("IsFrame1158FuyukoFaceMaterial", BindingFlags.NonPublic | BindingFlags.Static);
            var skin = pass.GetMethod("IsFrame1158FuyukoSkinTexture", BindingFlags.NonPublic | BindingFlags.Static);
            Require((bool)face.Invoke(null, new object[] { material }), "Fuyuko face identified by albedo");
            material.name = "M_face (Instance)";
            Require((bool)face.Invoke(null, new object[] { material }), "instanced face identified");
            albedo.name = "01_face_00_col";
            Require(!(bool)face.Invoke(null, new object[] { material }), "other character's generic M_face excluded");
            albedo.name = "18_face_00_col";
            material.name = "M_eyelash";
            Require(!(bool)face.Invoke(null, new object[] { material }), "face detail excluded");
            foreach (var name in new[] { "18_bodyskin_2219_col", "18_bodyskin_2220_col", "18_bodyskin_2164_col" })
            {
                albedo.name = name;
                Require((bool)skin.Invoke(null, new object[] { material, "18_bodyskin_" }), name);
            }
            albedo.name = "118_bodyskin_2219_col";
            Require(!(bool)skin.Invoke(null, new object[] { material, "18_bodyskin_" }), "character ID boundary");
            material.SetTexture("_MainTex", null);
            Require(!(bool)skin.Invoke(null, new object[] { material, "18_bodyskin_" }), "missing albedo excluded");

            Require(PrismCharacterSkinColors.Count >= 35, "game master data covers the viewer's characters");
            Require(PrismCharacterSkinColors.TryGet(18, out var fuyuko) &&
                    ((Color32)fuyuko.BodyBright).Equals(new Color32(128, 126, 124, 255)) &&
                    ((Color32)fuyuko.BodyDark).Equals(new Color32(104, 70, 67, 255)) &&
                    ((Color32)fuyuko.FaceBright).Equals(new Color32(128, 128, 128, 255)) &&
                    ((Color32)fuyuko.FaceDark).Equals(new Color32(104, 71, 69, 255)),
                    "master colors match all four independently captured Fuyuko constants");
            Require(PrismCharacterSkinColors.TryGet(19, out var mei) &&
                    ((Color32)mei.BodyBright).Equals(new Color32(102, 55, 53, 255)) &&
                    ((Color32)mei.BodyDark).Equals(new Color32(74, 12, 13, 255)) &&
                    ((Color32)mei.FaceDark).Equals(new Color32(96, 68, 70, 255)),
                    "different character retains its distinct game colors");
            Require(PrismCharacterSkinColors.TryGet(24, out var nichika) &&
                    ((Color32)nichika.BodyBright).Equals(new Color32(128, 130, 133, 255)) &&
                    ((Color32)nichika.BodyDark).Equals(new Color32(104, 62, 65, 255)) &&
                    ((Color32)nichika.FaceDark).Equals(new Color32(104, 59, 56, 255)),
                    "Nichika uses separate game body and face values");
            Require(!PrismCharacterSkinColors.TryGet(999, out _), "unknown character is not assigned guessed colors");
            material.SetTexture("_MainTex", albedo);
            albedo.name = "19_bodyskin_0650_col";
            Require(PrismCharacterSkinColors.TryIdentifyMaterial(material, out var id, out var isBody) &&
                    id == 19 && isBody, "body identified from character albedo");
            albedo.name = "00_bodyskin_00_col";
            Require(!PrismCharacterSkinColors.TryIdentifyMaterial(material, out _, out _),
                    "shared body albedo is not a character identity");
            material.name = "M_face (Instance)";
            albedo.name = "21_face_00_col";
            Require(PrismCharacterSkinColors.TryIdentifyMaterial(material, out id, out isBody) &&
                    id == 21 && !isBody, "generic face identified from its character albedo");
            material.name = "M_eyelash";
            Require(!PrismCharacterSkinColors.TryIdentifyMaterial(material, out _, out _), "face details not recolored");
            material.name = "M_face";
            albedo.name = "unknown_face_00_col";
            Require(!PrismCharacterSkinColors.TryIdentifyMaterial(material, out _, out _), "unidentified albedo excluded");

            var gpu = new Vector4(104f / 255f, 70f / 255f, 67f / 255f, 0.375f);
            RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_Color", gpu);
            var first = material.GetVector("_Color");
            var decoded = QualitySettings.activeColorSpace == ColorSpace.Linear
                ? ((Color)first).linear : (Color)first;
            Require(Mathf.Abs(decoded.r - gpu.x) < 0.000002f &&
                    Mathf.Abs(decoded.g - gpu.y) < 0.000002f &&
                    Mathf.Abs(decoded.b - gpu.z) < 0.000002f, "captured color upload encoding");
            Require(Mathf.Abs(first.w - gpu.w) < 0.000001f, "alpha not gamma transformed");
            RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_Color", gpu);
            Require(material.GetVector("_Color") == first, "repeated application is idempotent");
            RecoveredPrismMaterialLighting.SetCapturedGpuColor(material, "_AbsentProperty", gpu);
            RecoveredPrismMaterialLighting.SetCapturedGpuColor(null, "_Color", gpu);
            Debug.Log("[SkinColorRegression] PASS game master values, identity, exclusion, encoding, alpha, idempotence");
        }
        finally
        {
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            if (albedo != null) UnityEngine.Object.DestroyImmediate(albedo);
        }
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[SkinColorRegression] FAIL " + message);
    }
}
