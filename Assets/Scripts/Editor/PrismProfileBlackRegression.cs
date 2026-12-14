using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismProfileBlackRegression
{
    public static void Validate()
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var type = typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass",System.Reflection.BindingFlags.NonPublic);
        RecoveredPrismOriginalShaders.Preload();
        if (!RecoveredPrismOriginalShaders.TryGetCompatibleShader("Anim2D3D/CharacterOutline",false,false,out var shader,out var reason))
            throw new Exception(reason);
        var host = new GameObject("eyelash_L"); var mesh = new Mesh();
        var source = new Material(shader) {name="M_eyelash"}; Material clone = null;
        using var cmd = new CommandBuffer();
        try
        {
            mesh.vertices = new[] {Vector3.zero,Vector3.right,Vector3.up}; mesh.triangles = new[] {0,1,2};
            host.AddComponent<MeshFilter>().sharedMesh=mesh; var r=host.AddComponent<MeshRenderer>(); r.sharedMaterial=source;
            source.SetFloat("_ZBias",.023f); source.SetFloat("_StencilComp",8); source.SetFloat("_OutlineStencilComp",8);
            var item = Activator.CreateInstance(type.GetNestedType("DrawItem",System.Reflection.BindingFlags.NonPublic));
            foreach (var pair in new[] { ("Renderer",(object)r),("Material",source),("Submesh",0),("Pass",0),("IsColorPass",true) })
                item.GetType().GetField(pair.Item1).SetValue(item,pair.Item2);
            var scaleField=type.GetField("_faceCardDepthBiasScale",flags);
            foreach (var scale in new[] {1f,.2f,0f})
            {
                scaleField.SetValue(null,scale);
                object[] args={item,null,null};
                if (!(bool)type.GetMethod("TryPrepareFaceCardDepthBias",flags).Invoke(null,args)) throw new Exception("Face depth projection unavailable");
                clone=(Material)args[2];
                if (clone==source || Mathf.Abs(clone.GetFloat("_ZBias")-.023f*scale)>1e-6f || source.GetFloat("_ZBias")!=.023f || source.GetFloat("_StencilComp")!=8 || clone.GetFloat("_StencilComp")!=8)
                    throw new Exception("View projection or source native material preservation failed");
            }
            scaleField.SetValue(null,1f);
            Debug.Log("[FaceRenderingContract] PASS frontalBiasPreserved=True sourceUnchanged=True viewProjected=True noGPUExecution=True");
        }
        finally
        {
            if (clone!=null) { ((System.Collections.IDictionary)type.GetField("FaceCardMaterials",flags).GetValue(null)).Remove(source.GetInstanceID()); UnityEngine.Object.DestroyImmediate(clone); }
            UnityEngine.Object.DestroyImmediate(source); UnityEngine.Object.DestroyImmediate(host); UnityEngine.Object.DestroyImmediate(mesh);
        }
    }
}

[DefaultExecutionOrder(26000)]
public sealed class PrismProfileBlackObservation : MonoBehaviour
{
    AnimationPlayer player;
    Transform face;
    SkinnedMeshRenderer[] headParts;
    bool[] active;
    Material[] lashMaterials;
    float[] lashBias;
    Camera cam;
    RenderTexture target;
    int phase;
    readonly float[] angles = { 0, -35, 35, -80, 80, -100, 100, 180 };
    readonly string[] controls = { "full", "mask-bypass", "mask-never" };
    public void Configure(AnimationPlayer animation, Transform faceHead)
    {
        player = animation; face = faceHead;
        CharacterLoader.Instance.CurrentModel.GetComponent<PrismFacialController>()?.BeginClipDrivenExpression();
        headParts = CharacterLoader.Instance.CurrentHead.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        active = headParts.Select(r => r.gameObject.activeSelf).ToArray();
        lashMaterials = headParts.Where(r => r.name.ToLowerInvariant().Contains("eyelash")).SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToArray();
        lashBias = lashMaterials.Select(m => m.HasProperty("_ZBias") ? m.GetFloat("_ZBias") : 0).ToArray();
        for (var i = 0; i < headParts.Length; i++)
        {
            var r = headParts[i];
            foreach (var m in r.sharedMaterials.Where(m => m != null))
                Debug.Log($"[ProfileBlack] part={r.name} enabled={r.enabled} active={r.gameObject.activeSelf} shader={m.shader.name} mat={m.name} bias={Value(m,"_ZBias")} cull={Value(m,"_Cull")} zwrite={Value(m,"_ZWrite")} ztest={Value(m,"_ZTest")} stencil={Value(m,"_StencilComp")} main={(m.HasProperty("_MainTex") ? m.GetTexture("_MainTex")?.name : "-")}");
        }
        var go = new GameObject("OffscreenProfileCamera"); go.tag = "MainCamera";
        cam = go.AddComponent<Camera>(); cam.fieldOfView = 20; cam.nearClipPlane = .05f; cam.farClipPlane = 20;
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.15f,.15f,.15f); cam.allowHDR = false;
        target = new RenderTexture(512,512,24,RenderTextureFormat.ARGB32); target.Create(); cam.targetTexture = target;
        var light = new GameObject("OffscreenProfileLight").AddComponent<Light>();
        light.type = LightType.Directional; light.intensity = 1; light.color = Color.white;
        light.transform.rotation = Quaternion.Euler(45,-30,0);
        RenderPipelineManager.endCameraRendering += Capture;
    }
    static string Value(Material m, string property) => m.HasProperty(property) ? m.GetFloat(property).ToString() : "-";
    void LateUpdate()
    {
        if (cam == null) return;
        var control = phase % controls.Length;
        RecoveredPrismRendererFeature.RejectFaceCardsForRegression = control == 2;
        RecoveredPrismRendererFeature.BypassFaceCardVisibilityForRegression = control == 1;
        foreach (var r in headParts)
        {
            var name = r.name.ToLowerInvariant();
            r.gameObject.SetActive(active[Array.IndexOf(headParts,r)]);
        }
        for (var i = 0; i < lashMaterials.Length; i++)
            if (lashMaterials[i].HasProperty("_ZBias")) lashMaterials[i].SetFloat("_ZBias",lashBias[i]);
        RecoveredPrismRendererFeature.InvalidateDrawList();
        PrismCharSelfShadow.Enabled = true;
        RecoveredPrismRendererFeature.ForceDrawOutline = true;
        player.EvaluateExternalBakeSample(10.1f);
        var focus = face.position + face.up * .08f;
        cam.transform.position = focus + face.rotation * Quaternion.Euler(0,angles[phase / controls.Length],0) * new Vector3(0,0,1.05f);
        cam.transform.LookAt(focus,face.up);
    }
    void Capture(ScriptableRenderContext context, Camera camera)
    {
        if (camera != cam) return;
        var previous = RenderTexture.active;
        var tex = new Texture2D(512,512,TextureFormat.RGBA32,false);
        try
        {
            RenderTexture.active = target; tex.ReadPixels(new Rect(0,0,512,512),0,0); tex.Apply();
            // Correct PNG orientation without reversing camera winding/culling.
            var pixels = tex.GetPixels32();
            for (var y = 0; y < 256; y++) for (var x = 0; x < 512; x++)
            { var a=y*512+x; var b=(511-y)*512+x; var p=pixels[a]; pixels[a]=pixels[b]; pixels[b]=p; }
            tex.SetPixels32(pixels); tex.Apply();
            var folder = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\ProfileBlack20261119";
            System.IO.Directory.CreateDirectory(folder);
            var name = $"yaw{angles[phase / controls.Length]}-{controls[phase % controls.Length]}";
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder,name + ".png"),tex.EncodeToPNG());
            Debug.Log($"[ProfileBlack] phase={phase} output={name} shadow={PrismCharSelfShadow.MapValidThisFrame}");
        }
        finally { RenderTexture.active = previous; DestroyImmediate(tex); }
        if (++phase < angles.Length * controls.Length) return;
        RenderPipelineManager.endCameraRendering -= Capture;
        Debug.Log("[ProfileBlack] COMPLETE offscreen=True noDesktopControl=True");
        EditorApplication.Exit(0);
    }
}
