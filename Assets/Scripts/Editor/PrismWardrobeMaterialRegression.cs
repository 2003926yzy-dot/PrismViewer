using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

// Headless Editor checks: no Player, window, camera, character physics or render.
public static class PrismWardrobeMaterialRegression
{
    public static void Validate()
    {
        var go = new GameObject("__WardrobeMaterialRegression");
        try
        {
            var bundles = go.AddComponent<BundleManager>();
            const string reportedBody="222AKDI4KDQE6KBIOU226GR4YI";
            if(!bundles.TryGetDependencies(reportedBody,out var bodyDeps) || !bodyDeps.Contains("7GODVZYPJ7DAILIJX57PX32DYE"))
                throw new Exception("Current-game dress 475 mesh dependency missing on cache path.");
            var body=bundles.LoadWithDeps(reportedBody)?.LoadAsset<GameObject>("m_dress_0475_06cpwl_00.prefab");
            var dress=body!=null?body.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(r=>r.name=="dress"):null;
            if(dress==null || dress.sharedMesh==null || dress.sharedMesh.vertexCount!=24983)
                throw new Exception("Dress 475 main geometry PPtr did not resolve to the verified 24983-vertex mesh.");
            Debug.Log("[WardrobeMaterialValidation] body475 PASS exactMeshPPtr=True vertices=24983 nativeDependencyResolved=True");
            const string parent = "ZDPCT3J2H4RHTTJZ55AWWRBRPA";
            if (!bundles.TryGetDependencies(parent, out var deps) || !deps.Contains("HBA3WFOIMWHJCQDSAQDSE5VY7Y"))
                throw new Exception("Current-game material texture dependency missing (including binary cache path).");
            var bundle = bundles.LoadWithDeps(parent);
            var source = bundle != null ? bundle.LoadAllAssets<Material>().FirstOrDefault(m => m.name == "M_2333_11PRSD_dress_00_02") : null;
            if (source == null || source.GetTexture("_MainTex")?.name != "Dress_2305_11PRSD_00_col_02")
                throw new Exception("Unity could not resolve the authored clothing _MainTex PPtr.");
            Debug.Log("[WardrobeMaterialValidation] raw Unity material M_2333_11PRSD_dress_00_02 -> Dress_2305_11PRSD_00_col_02 PASS");

            var sanitize = typeof(RecoveredPrismRendererFeature).GetNestedTypes(BindingFlags.NonPublic)
                .Select(t => t.GetMethod("SanitizeMaterialForViewer", BindingFlags.Static | BindingFlags.NonPublic))
                .FirstOrDefault(m => m != null);
            if (sanitize == null) throw new Exception("Renderer sanitize validation target missing.");
            var bridgeDefaults = sanitize.DeclaringType.GetMethod("ApplyPrismBridgeDefaults", BindingFlags.Static | BindingFlags.NonPublic);
            // These are the raw game values of the reported dress slots 01/03/05.
            foreach (var sample in new[] { ("01", 0f, 1f, 0f, 2000), ("03", 1f, 5f, 10f, 3000), ("05", 1f, 5f, 10f, 2450) })
            {
                // Use the real game shader/keyword space, not Prism/Toon (whose
                // dynamic alpha clip has no _ALPHATEST_ON shader keyword).
                var material = new Material(source) { name = "M_2333_11PRSD_dress_00_" + sample.Item1, renderQueue = sample.Item5 };
                try
                {
                    material.SetFloat("_UseAlphaClip", sample.Item2); material.SetFloat("_Cutoff", .5f);
                    material.SetFloat("_BlendSrcFactor", sample.Item3); material.SetFloat("_BlendDstFactor", sample.Item4);
                    if (sample.Item2 > .5f) material.EnableKeyword("_ALPHATEST_ON");
                    RecoveredPrismOriginalShaders.PrepareMaterial(material);
                    sanitize.Invoke(null, new object[] { material });
                    if (material.GetFloat("_UseAlphaClip") != sample.Item2 || material.GetFloat("_Cutoff") != .5f ||
                        material.GetFloat("_BlendSrcFactor") != sample.Item3 || material.GetFloat("_BlendDstFactor") != sample.Item4 ||
                        material.renderQueue != sample.Item5 || material.IsKeywordEnabled("_ALPHATEST_ON") != (sample.Item2 > .5f))
                        throw new Exception($"Clothing render state overwritten: {material.name} clip={material.GetFloat("_UseAlphaClip")} cutoff={material.GetFloat("_Cutoff")} blend={material.GetFloat("_BlendSrcFactor")}/{material.GetFloat("_BlendDstFactor")} queue={material.renderQueue} keyword={material.IsKeywordEnabled("_ALPHATEST_ON")}");
                    Debug.Log($"[WardrobeMaterialValidation] slot={sample.Item1} clip={sample.Item2} blend={sample.Item3}/{sample.Item4} queue={sample.Item5} preserved=True");
                    var bridge = new Material(Shader.Find("Prism/Toon")) { name = "PrismBridge_" + material.name };
                    try
                    {
                        bridgeDefaults.Invoke(null, new object[] { material, bridge });
                        sanitize.Invoke(null, new object[] { bridge });
                        if (bridge.GetFloat("_UseAlphaClip") != sample.Item2 || bridge.GetFloat("_AlphaCutoff") != .5f ||
                            bridge.GetFloat("_BlendSrcFactor") != sample.Item3 || bridge.GetFloat("_BlendDstFactor") != sample.Item4 || bridge.renderQueue != sample.Item5)
                            throw new Exception("Clothing bridge lost authored alpha settings: " + material.name);
                        Debug.Log($"[WardrobeMaterialValidation] bridge slot={sample.Item1} cutoffAlias=True preserved=True");
                    }
                    finally { UnityEngine.Object.DestroyImmediate(bridge); }
                }
                finally { UnityEngine.Object.DestroyImmediate(material); }
            }
            Debug.Log("[WardrobeMaterialValidation] PASS noPlayerLaunched=True noVisualRender=True");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(go);
            AssetBundle.UnloadAllAssetBundles(true);
        }
    }
}
