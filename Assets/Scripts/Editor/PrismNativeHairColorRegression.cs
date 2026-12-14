using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismNativeHairColorRegression
{
    public static void Run()
    {
        CharacterLoader.EnableOriginalGameShadersDefault();
        RecoveredPrismOriginalShaders.Preload();
        var host = new GameObject("__NativeHairColorTest");
        GameObject hair = null;
        try
        {
            var manager = host.AddComponent<BundleManager>();
            var loader = host.AddComponent<CharacterLoader>();
            var bundle = manager.LoadWithDeps("22H5Z4F6ZRBQTGSDR7DI5NBXLY");
            var prefab = bundle?.LoadAsset<GameObject>("m_hair_18_028_00000.prefab");
            if (prefab == null) throw new Exception("Original hairstyle fixture missing");
            hair = UnityEngine.Object.Instantiate(prefab);
            hair.name = "Hair";
            var meta = hair.GetComponentInChildren<PRISM.HairMetaComponent>(true);
            var tracked = meta?.MeshRenderers?.FirstOrDefault(r => r != null && r.sharedMaterial?.name == "M_hair_2621");
            if (tracked == null) throw new Exception("Real HairMeta binding for M_hair_2621 not present");
            var source = tracked.sharedMaterial;
            var originalDark = source.GetVector("_DarkColor");
            var originalBright = source.GetVector("_BrightColor");
            // Use the exact same source material in both excluded cases. A name
            // filter or an indiscriminate per-hair-slot override would fail here.
            tracked.sharedMaterials = tracked.sharedMaterials.Concat(new[] { source }).ToArray();
            var outsideMeta = new GameObject("secondary_test").AddComponent<SkinnedMeshRenderer>();
            outsideMeta.transform.SetParent(hair.transform, false);
            outsideMeta.sharedMaterial = source;
            var id = typeof(CharacterLoader).GetField("_currentCharacterId", BindingFlags.Instance | BindingFlags.NonPublic);
            var fix = typeof(CharacterLoader).GetMethod("FixMaterials", BindingFlags.Instance | BindingFlags.NonPublic);
            foreach (var character in new[] { 18, 19, 18 })
            {
                id.SetValue(loader, character.ToString());
                fix.Invoke(loader, new object[] { hair, false });
                var actual = tracked.sharedMaterial;
                if (actual.shader.name != "Anim2D3D/Hair" || actual == source)
                    throw new Exception("Native material clone path not exercised");
                if (!PrismCharacterSkinColors.TryGet(character, out var colors)) throw new Exception("Master colors missing");
                var expectedDark = character == 18 ? new Vector4(104f/255,70f/255,67f/255,1) : (Vector4)colors.BodyDark;
                var expectedBright = character == 18 ? new Vector4(128f/255,126f/255,124f/255,1) : (Vector4)colors.BodyBright;
                Check(Decode(actual,"_DarkColor"), expectedDark,"master/captured hair dark");
                Check(Decode(actual,"_BrightColor"), expectedBright,"master/captured hair bright");
                Check(tracked.sharedMaterials.Last().GetVector("_DarkColor"), originalDark,"secondary material slot untouched");
                Check(outsideMeta.sharedMaterial.GetVector("_BrightColor"), originalBright,"non-HairMeta renderer untouched");
                Check(source.GetVector("_DarkColor"), originalDark,"source AssetBundle material untouched");
                foreach(var prop in new[] { "_ShadeOn", "_ShadeEffect", "_LightInfluence", "_AngelRingNoiseScale", "_AngelRingNoiseOffset" })
                    if (Mathf.Abs(actual.GetFloat(prop) - source.GetFloat(prop)) > 1e-6f) throw new Exception(prop + " changed during recolor");
                if (actual.GetTexture("_MainTex") != source.GetTexture("_MainTex")) throw new Exception("Hair atlas changed");
                Debug.Log($"[NativeHairColorRegression] char={character} shader={actual.shader.name} dark={Decode(actual,"_DarkColor"):F6} bright={Decode(actual,"_BrightColor"):F6}");
            }
            Debug.Log("[NativeHairColorRegression] PASS EID3664/EID3676 color encoding, native HairMeta first slot, repeat/cross-character, untouched atlas/secondary slots");
        }
        finally
        {
            if (hair != null) UnityEngine.Object.DestroyImmediate(hair);
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    public static void VerifyFaceMeta()
    {
        var host = new GameObject("__NativeFaceColorTest");
        GameObject head = null;
        try
        {
            var manager = host.AddComponent<BundleManager>();
            var loader = host.AddComponent<CharacterLoader>();
            var prefab = manager.LoadWithDeps("6RSREOSPEZX7TUOQCQ3LDESBTU")?.LoadAsset<GameObject>("m_head_18.prefab");
            if (prefab == null) throw new Exception("Original head fixture missing");
            head = UnityEngine.Object.Instantiate(prefab);
            head.name = "Head";
            var listed = head.GetComponentsInChildren<PRISM.FaceMetaComponent>(true).SelectMany(m => m.MeshRenderers)
                .Where(r => r != null).Distinct().ToDictionary(r => r.name);
            var targets = new[] { "face", "face_close", "faceline", "mouthline", "eyebrow_L", "eyelash_L", "teeth", "tongue" };
            var sources = targets.ToDictionary(name => name, name => listed[name].sharedMaterial);
            var mainSource = sources["faceline"];
            var before = mainSource.GetVector("_DarkColor");
            var existing = listed["faceline"].sharedMaterials;
            listed["faceline"].sharedMaterials = existing.Concat(new[] { mainSource }).ToArray();
            var unrelated = new GameObject("non_metadata_color_fixture").AddComponent<SkinnedMeshRenderer>();
            unrelated.transform.SetParent(head.transform, false);
            unrelated.sharedMaterial = mainSource;
            var id = typeof(CharacterLoader).GetField("_currentCharacterId", BindingFlags.Instance|BindingFlags.NonPublic);
            var fix = typeof(CharacterLoader).GetMethod("FixMaterials", BindingFlags.Instance|BindingFlags.NonPublic);
            foreach (var character in new[] {18, 14, 18})
            {
                id.SetValue(loader, character.ToString());
                fix.Invoke(loader, new object[] {head, false});
                if (!PrismCharacterSkinColors.TryGet(character, out var colors)) throw new Exception("Missing character master colors");
                var expectedDark = character == 18 ? new Vector4(104f/255,71f/255,69f/255,1) : (Vector4)colors.FaceDark;
                var expectedBright = character == 18 ? new Vector4(128f/255,128f/255,128f/255,1) : (Vector4)colors.FaceBright;
                foreach (var target in targets)
                {
                    var mat = listed[target].sharedMaterial;
                    if (mat.shader.name != "Anim2D3D/CharacterOutline" || mat == sources[target]) throw new Exception(target+" missed native clone path");
                    Check(Decode(mat,"_DarkColor"), expectedDark, target+" dark");
                    Check(Decode(mat,"_BrightColor"), expectedBright, target+" bright");
                    var originalMain = sources[target].GetTexture("_MainTex");
                    if (originalMain != null && originalMain != mat.GetTexture("_MainTex")) throw new Exception(target+" texture changed");
                }
                if (listed["eyesclera_L"].sharedMaterial.shader.name != "Prism/EyeBall") throw new Exception("Eye bridge was replaced");
                Check(unrelated.sharedMaterial.GetVector("_DarkColor"), before, "unlisted renderer");
                Check(listed["faceline"].sharedMaterials.Last().GetVector("_DarkColor"), before, "secondary slot");
                Check(mainSource.GetVector("_DarkColor"), before, "original bundle material");
                Debug.Log($"[NativeFaceColorRegression] char={character} tested={targets.Length} dark={expectedDark:F6} bright={expectedBright:F6}");
            }
            Debug.Log("[NativeFaceColorRegression] PASS FaceMeta bound parts, main-face capture values, no gaze/texture/secondary slot changes");
        }
        finally
        {
            if (head != null) UnityEngine.Object.DestroyImmediate(head);
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    static Vector4 Decode(Material m, string property)
    {
        var index = m.shader.FindPropertyIndex(property);
        var value = m.GetVector(property);
        var gamma = m.shader.GetPropertyType(index) == ShaderPropertyType.Color ||
            (m.shader.GetPropertyFlags(index) & ShaderPropertyFlags.Gamma) != 0;
        return gamma && QualitySettings.activeColorSpace == ColorSpace.Linear ? (Vector4)((Color)value).linear : value;
    }

    static void Check(Vector4 actual, Vector4 expected, string name)
    {
        if ((actual - expected).sqrMagnitude > 1e-10f) throw new Exception($"{name}: {actual} expected {expected}");
    }
}
