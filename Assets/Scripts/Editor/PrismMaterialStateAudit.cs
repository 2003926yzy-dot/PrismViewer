using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismMaterialStateAudit
{
    public static void RunBatch()
    {
        var owner=new GameObject("MaterialStateAudit");
        try
        {
            var manager=owner.AddComponent<BundleManager>();
            var pass=typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass",BindingFlags.NonPublic);
            foreach(var bundleName in new[]{"4PBQ6N2OQQQSFAQSHWHIMHKRL4","6RSREOSPEZX7TUOQCQ3LDESBTU","22H5Z4F6ZRBQTGSDR7DI5NBXLY"})
            {
                var bundle=manager.LoadWithDeps(bundleName);
                foreach(var src in bundle.LoadAllAssets<GameObject>().SelectMany(g=>g.GetComponentsInChildren<Renderer>(true)).SelectMany(r=>r.sharedMaterials).Where(m=>RecoveredPrismMaterialLighting.Preserve(m)).Distinct())
                {
                    var dst=new Material(src);
                    try
                    {
                        RecoveredPrismOriginalShaders.PrepareMaterial(dst);
                        foreach(var method in new[]{"SanitizeMaterialForViewer","LiftNativeAnim2D3DBodyMaterial"})
                            pass.GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{dst});
                        Debug.Log($"[MaterialStateAudit] {src.name} keywords source={string.Join(",",src.shaderKeywords)} prepared={string.Join(",",dst.shaderKeywords)}");
                        var shader=src.shader;
                        for(var i=0;i<shader.GetPropertyCount();i++)
                        {
                            var p=shader.GetPropertyName(i);
                            string before,after;
                            switch(shader.GetPropertyType(i))
                            {
                                case ShaderPropertyType.Color: before=src.GetColor(p).ToString("F6"); after=dst.GetColor(p).ToString("F6"); break;
                                case ShaderPropertyType.Vector: before=src.GetVector(p).ToString("F6"); after=dst.GetVector(p).ToString("F6"); break;
                                case ShaderPropertyType.Texture: before=src.GetTexture(p)?.name; after=dst.GetTexture(p)?.name; break;
                                default: before=src.GetFloat(p).ToString("R"); after=dst.GetFloat(p).ToString("R"); break;
                            }
                            if(before!=after) Debug.Log($"[MaterialStateAudit] CHANGE {src.name} {p}: {before} -> {after}");
                        }
                    }
                    finally { UnityEngine.Object.DestroyImmediate(dst); }
                }
            }
            Debug.Log("[MaterialStateAudit] COMPLETE");
            EditorApplication.Exit(0);
        }
        catch(Exception ex) { Debug.LogError("[MaterialStateAudit] FAIL "+ex); EditorApplication.Exit(1); }
        finally { UnityEngine.Object.DestroyImmediate(owner); }
    }
}
