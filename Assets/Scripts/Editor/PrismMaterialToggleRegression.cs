using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public static class PrismMaterialToggleRegression
{
    public static void ProbeBatch()
    {
        try { Run(); EditorApplication.Exit(0); }
        catch (Exception ex) { Debug.LogError("[MaterialToggleRegression] FAIL "+ex); EditorApplication.Exit(1); }
    }
    public static void VerifyAndBuild()
    {
        try { Run(); PrismAngelRingRegression.VerifyAndBuild(); }
        catch (Exception ex) { Debug.LogError("[MaterialToggleRegression] FAIL "+ex); EditorApplication.Exit(1); }
    }
    public static void Run()
    {
        CharacterLoader.EnableOriginalGameShadersDefault();
        var owner = new GameObject("MaterialToggleRegression");
        var root = new GameObject("Body");
        var manager = owner.AddComponent<BundleManager>();
        var loader = owner.AddComponent<CharacterLoader>();
        var fix = typeof(CharacterLoader).GetMethod("FixMaterials",BindingFlags.Instance|BindingFlags.NonPublic);
        var flag = typeof(CharacterLoader).GetProperty("UseOriginalGameShaders").GetSetMethod(true);
        try
        {
            var bundle = manager.LoadWithDeps("AZSC2G363KDAYLCTSBJEO5VAZ4");
            var prefab = bundle.LoadAllAssets<GameObject>().First();
            var originals = prefab.GetComponentsInChildren<Renderer>(true)
                .SelectMany(r=>r.sharedMaterials).Where(m=>m!=null && m.shader.name=="Anim2D3D/CharacterOutline").Distinct().ToArray();
            if (originals.Length<2) throw new Exception("Missing real skin/dress materials");
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = originals.Select(m=>new Material(m){name=m.name}).ToArray();
            for (var cycle=0;cycle<3;cycle++)
            {
                flag.Invoke(null,new object[]{false}); fix.Invoke(loader,new object[]{root,false});
                if (renderer.sharedMaterials.Any(m=>m.shader.name=="Anim2D3D/CharacterOutline"))
                    throw new Exception("Preview migration was not exercised");
                flag.Invoke(null,new object[]{true}); fix.Invoke(loader,new object[]{root,false});
                for (var i=0;i<originals.Length;i++)
                {
                    var src=originals[i]; var dst=renderer.sharedMaterials[i];
                    if(dst.shader!=src.shader) throw new Exception("Lost exact source shader: "+src.name);
                    var mismatch="";
                    foreach(var p in new[]{"_Color","_BrightColor","_DarkColor"})
                    {
                        Debug.Log($"[MaterialToggleRegression] cycle={cycle} {src.name} {p}: authored={src.GetColor(p)} restored={dst.GetColor(p)}");
                        if(((Vector4)src.GetColor(p)-(Vector4)dst.GetColor(p)).sqrMagnitude>1e-8f) mismatch+=p+" ";
                    }
                    foreach(var p in new[]{"_ShadeOn","_ShadeEffect","_LightInfluence"})
                    {
                        Debug.Log($"[MaterialToggleRegression] cycle={cycle} {src.name} {p}: authored={src.GetFloat(p)} restored={dst.GetFloat(p)}");
                        if(!Mathf.Approximately(src.GetFloat(p),dst.GetFloat(p))) mismatch+=p+" ";
                    }
                    foreach(var p in new[]{"_MainTex","_ShadeTex"})
                    {
                        Debug.Log($"[MaterialToggleRegression] cycle={cycle} {src.name} {p}: authored={src.GetTexture(p)?.name} restored={dst.GetTexture(p)?.name}");
                        if(src.GetTexture(p)!=null && dst.GetTexture(p)!=src.GetTexture(p)) mismatch+=p+" ";
                    }
                    if(mismatch.Length>0) throw new Exception(src.name+" lost authored data after toggle: "+mismatch);
                }
            }
            Debug.Log("[MaterialToggleRegression] PASS actual skin/dress, default-to-original, 3 cycles, colors/shade/textures");
        }
        finally { flag.Invoke(null,new object[]{true}); UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(owner); }
    }
}
