using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismNativeShadowRegression
{
    public static void ProbeBatch()
    {
        try { Run(); EditorApplication.Exit(0); }
        catch(Exception ex) { Debug.LogError("[NativeShadowRegression] FAIL "+ex); EditorApplication.Exit(1); }
    }
    public static void VerifyAndBuild()
    {
        try { Run(); PrismMaterialToggleRegression.VerifyAndBuild(); }
        catch(Exception ex) { Debug.LogError("[NativeShadowRegression] FAIL "+ex); EditorApplication.Exit(1); }
    }
    public static void Run()
    {
        // Use the renderer feature's effective initialization, not just Settings::.ctor.
        var capturedWorldTexel=2.6f/4095f;
        if(Mathf.Abs(PrismCharSelfShadow.ReceiverNormalBias-1.85f)>1e-6f ||
           Mathf.Abs(PrismCharSelfShadow.ReceiverNormalBias*capturedWorldTexel-.0011746031f)>1e-9f)
            throw new Exception("PrismRenderFeature::.cctor / frame1158 receiver bias mismatch");
        if(PrismCharSelfShadow.ResolveMapSize(4096,16384)!=4095 || PrismCharSelfShadow.ResolveMapSize(1024,16384)!=1023)
            throw new Exception("Native map-size contract mismatch");
        var p=PrismCharSelfShadow.MapParameters(4095);
        if(Mathf.Abs(p.x-.0002442002587f)>1e-10 || p.z!=4095) throw new Exception("frame1158 map parameters mismatch");
        var soft=PrismCharSelfShadow.SoftParameters();
        if((soft-new Vector4(2,0,.275f,0)).sqrMagnitude>1e-10) throw new Exception("frame1158 soft parameters mismatch");
        RecoveredPrismOriginalShaders.Preload();
        if(!RecoveredPrismOriginalShaders.TryGetCompatibleShader("Anim2D3D/CharacterOutline",false,false,out var shader,out var reason))
            throw new Exception(reason);
        var mat=new Material(shader);
        var go=new GameObject("ShadowProbe");
        var mesh=new Mesh();
        var rt=new RenderTexture(128,128,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
        var tex=new Texture2D(128,128,TextureFormat.RGBA32,false,true);
        var savedActive=RenderTexture.active;
        var savedAngle=PrismCharSelfShadow.VerticalShadowAngle;
        try
        {
            PrismCharSelfShadow.VerticalShadowAngle=0;
            var cam=go.AddComponent<Camera>(); cam.enabled=false; cam.nearClipPlane=.1f; cam.farClipPlane=10;
            RecoveredPrismOriginalShaders.PrepareMaterial(mat);
            mat.SetTexture("_MainTex",Texture2D.whiteTexture); mat.SetTexture("_ShadeTex",Texture2D.whiteTexture);
            mat.SetColor("_Color",Color.white); mat.SetColor("_BrightColor",new Color(.5f,.5f,.5f,1));
            mat.SetColor("_DarkColor",Color.black); mat.SetFloat("_ShadeOn",1); mat.SetFloat("_ShadeEffect",1);
            mat.SetFloat("_LightInfluence",0); mat.SetFloat("_Cull",0); mat.SetFloat("_ZWrite",1);
            mat.SetFloat("_SpecularIntensity",0); mat.SetFloat("_RimIntensity",0);
            var caster=mat.FindPass("PRISMSELFSHADOWCASTER"); var forward=mat.FindPass("FORWARD");
            if(caster<0 || forward<0) throw new Exception("Missing native passes");
            mesh.vertices=new[]{new Vector3(-1,-1,0),new Vector3(-1,1,0),new Vector3(1,1,0),new Vector3(1,-1,0)};
            mesh.normals=new[]{Vector3.back,Vector3.back,Vector3.back,Vector3.back};
            mesh.uv=new[]{Vector2.zero,Vector2.up,Vector2.one,Vector2.right}; mesh.triangles=new[]{0,1,2,0,2,3};
            rt.Create(); RecoveredPrismShaderGlobals.Initialize();
            RecoveredPrismShaderGlobals.SetDitherStrength(0,0);
            var colors=new Color[4];
            using var cmd=new CommandBuffer();
            for(var phase=0;phase<4;phase++)
            {
                cmd.Clear(); RecoveredPrismShaderGlobals.Bind(cmd);
                PrismCharSelfShadow.RenderAndBind(cmd,cam,new Bounds(new Vector3(0,0,3),new Vector3(3,3,3)),(c,unused)=>
                {
                    if(phase!=0) c.DrawMesh(mesh,Matrix4x4.Translate(new Vector3(phase==3 ? 3 : 0,0,2)),mat,0,caster);
                });
                PrismCharSelfShadow.ConfigureReceiver(mat);
                if(phase==2) mat.DisableKeyword("_PRISM_RECEIVE_SELF_SHADOW");
                cmd.SetRenderTarget(rt); cmd.ClearRenderTarget(true,true,Color.magenta);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix,cam.projectionMatrix);
                cmd.SetGlobalVector("_MainLightPosition",new Vector4(0,0,-1,0));
                cmd.SetGlobalVector("_MainLightColor",Vector4.one);
                cmd.SetGlobalVector("_WorldSpaceCameraPos",Vector4.zero);
                cmd.SetGlobalVector("_ZBufferParams",new Vector4(-99,100,-9.9f,10));
                cmd.SetGlobalVector("_ProjectionParams",new Vector4(1,.1f,10,.1f));
                cmd.DrawMesh(mesh,Matrix4x4.Translate(new Vector3(0,0,3)),mat,0,forward);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active=rt; tex.ReadPixels(new Rect(0,0,128,128),0,0); tex.Apply();
                colors[phase]=tex.GetPixel(64,64);
                Debug.Log($"[NativeShadowRegression] phase={phase} nativeCaster={caster} receiver={mat.IsKeywordEnabled("_PRISM_RECEIVE_SELF_SHADOW")} color={colors[phase]}");
            }
            if(colors[0].g<.2f || colors[1].g>colors[0].g-.1f || Mathf.Abs(colors[2].g-colors[0].g)>.05f || Mathf.Abs(colors[3].g-colors[0].g)>.05f)
                throw new Exception("Native caster/receiver occlusion did not match lit/occluded/keyword-off controls");
            Debug.Log("[NativeShadowRegression] PASS native GPU occlusion and frame1158 scalar contracts");
        }
        finally
        {
            PrismCharSelfShadow.VerticalShadowAngle=savedAngle; PrismCharSelfShadow.Release(); RenderTexture.active=savedActive;
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
            UnityEngine.Object.DestroyImmediate(mesh); UnityEngine.Object.DestroyImmediate(mat); UnityEngine.Object.DestroyImmediate(go);
        }
    }
}
