using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

[InitializeOnLoad]
public static class PrismToruLoadingFaceRegression
{
    const string Pending = "Prism.ToruLoadingFace.Pending";
    static PrismToruLoadingFaceRegression() => EditorApplication.playModeStateChanged += OnMode;
    public static void Run()
    {
        if(Environment.GetCommandLineArgs().Contains("-prismBuildMaterialCache"))CharacterLoader.ValidateMaterialCatalogCache();
        SessionState.SetBool(Pending, true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        MagicaClothRuntimeActivator.EnableGameActivation = true;
        Application.runInBackground = true; Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0;
        var host = new GameObject("__ToruLoadingFace");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>();
        host.AddComponent<AnimationPlayer>(); host.AddComponent<ViewerUI>(); host.AddComponent<PrismToruLoadingFaceObservation>();
    }
}

[DefaultExecutionOrder(27000)]
public sealed class PrismToruLoadingFaceObservation : MonoBehaviour
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    readonly float[] angles = { 0, -35, 35, -55, 55, -80, 80 };
    readonly string[] controls = { "full", "no-shadow", "no-lashes", "zero-bias", "no-outline", "no-lines", "native-bias", "no-hair", "no-body", "head-only", "no-face", "no-body-cheek", "zero-paint-bias", "paint-zero-position" };
    Camera cam;
    RenderTexture target;
    ViewerUI ui;
    Transform face;
    SkinnedMeshRenderer[] parts;
    bool[] active;
    Material[] lashes;
    float[] bias;
    Material[] paintMaterials;
    float[] paintBias;
    Transform paintGroup;
    Vector3 paintPosition;
    double previousFrame, maxFrame;
    double cameraStarted;
    int longFrames, phase;
    bool measuring, capturing;
    int motionFrames;
    float motionPositionError, motionAngleError;
    T Get<T>(string name) => (T)typeof(ViewerUI).GetField(name, Private).GetValue(ui);
    void Set(string name, object value) => typeof(ViewerUI).GetField(name, Private).SetValue(ui, value);
    IEnumerator Start()
    {
        ui = GetComponent<ViewerUI>();
        var cameraHost = new GameObject("OffscreenToruCamera"); cameraHost.tag = "MainCamera";
        cam = cameraHost.AddComponent<Camera>(); cam.fieldOfView = 30; cam.nearClipPlane = .05f; cam.farClipPlane = 20;
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.15f,.15f,.15f); cam.allowHDR = false;
        target = new RenderTexture(512,512,24,RenderTextureFormat.ARGB32); target.Create(); cam.targetTexture = target;
        cam.transform.position = new Vector3(0,1,3.5f); cam.transform.LookAt(new Vector3(0,.8f,0));
        var light = new GameObject("OffscreenToruLight").AddComponent<Light>();
        light.type = LightType.Directional; light.intensity = 1; light.transform.rotation = Quaternion.Euler(45,-30,0);
        RenderPipelineManager.beginCameraRendering+=BeginLoadCamera;
        RenderPipelineManager.endCameraRendering+=EndLoadCamera;
        if(Environment.GetCommandLineArgs().Contains("-prismLoadNoShadow"))PrismCharSelfShadow.Enabled=false;
        var deadline = Time.realtimeSinceStartupAsDouble + 180;
        while (!Get<bool>("_dbReady"))
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        int? toruSegments = null;
        var selectionSequence=Environment.GetCommandLineArgs().Contains("-prismColdToru")
            ? new[] { "20", "18", "20", "20" }
            : Environment.GetCommandLineArgs().Contains("-prismToruQuick") ? new[] { "20" } : new[] { "18", "20", "18", "20", "20" };
        foreach (var id in selectionSequence)
        {
            Set("_selectedChar", id); MagicaClothRuntimeActivator.CurrentCharacterId = id;
            measuring = true; previousFrame = Time.realtimeSinceStartupAsDouble; maxFrame = 0; longFrames = 0;
            var start = previousFrame;
            typeof(ViewerUI).GetMethod("RefreshParts",Private).Invoke(ui,null);
            Debug.Log($"[ToruLoad] char={id} refreshMs={(Time.realtimeSinceStartupAsDouble-start)*1000:F2}");
            do
            {
                yield return null;
                if (Time.realtimeSinceStartupAsDouble > deadline) { Debug.LogError("[ToruLoad] Timeout"); EditorApplication.Exit(1); yield break; }
            }
            while ((bool)typeof(ViewerUI).GetProperty("IsCharacterLoadPending",Private).GetValue(ui) || CharacterLoader.Instance.IsSpringPhysicsRefreshPending || CharacterLoader.Instance.CurrentModel.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
            for (var i=0;i<8;i++) yield return null;
            measuring = false;
            Debug.Log($"[ToruLoad] char={id} wallMs={(Time.realtimeSinceStartupAsDouble-start)*1000:F2} maxFrameMs={maxFrame:F2} framesOver100={longFrames} springSegments={CharacterLoader.Instance.CurrentModel.GetComponent<SimpleSpringBonePhysics>().SegmentCount} graphics=True");
            if (id == "20")
            {
                var count = CharacterLoader.Instance.CurrentModel.GetComponent<SimpleSpringBonePhysics>().SegmentCount;
                if (toruSegments.HasValue && toruSegments.Value != count)
                { Debug.LogError($"[ToruLoad] Residual bones: {toruSegments.Value} -> {count}"); EditorApplication.Exit(1); yield break; }
                toruSegments = count;
            }
        }
        if(Environment.GetCommandLineArgs().Contains("-prismToruLoadingOnly"))
        {Debug.Log($"[ToruLoad] COMPLETE selections={selectionSequence.Length} offscreenGraphics=True physics=True noDesktopControl=True");EditorApplication.Exit(0);yield break;}
        ui.enabled = false;
        var loader = CharacterLoader.Instance;
        face = loader.CurrentHead.GetComponentsInChildren<Transform>(true).First(t => t.name == "face_boneGp").GetComponentsInChildren<Transform>(true).First(t => t.name == "Head");
        parts = loader.CurrentHead.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        active = parts.Select(r => r.gameObject.activeSelf).ToArray();
        lashes = parts.Where(r => r.name.ToLowerInvariant().Contains("eyelash")).SelectMany(r => r.sharedMaterials).Where(m=>m!=null).Distinct().ToArray();
        bias = lashes.Select(m => m.HasProperty("_ZBias") ? m.GetFloat("_ZBias") : 0).ToArray();
        var paintRenderer = loader.CurrentModel.GetComponentsInChildren<Renderer>(true).First(r => r.sharedMaterials.Any(m => m != null && m.name.IndexOf("faceOp_02_penki",StringComparison.OrdinalIgnoreCase)>=0));
        paintMaterials = paintRenderer.sharedMaterials.Where(m=>m!=null).ToArray();
        paintBias = paintMaterials.Select(m=>m.HasProperty("_ZBias")?m.GetFloat("_ZBias"):0).ToArray();
        paintGroup=paintRenderer.transform.parent.parent;paintPosition=paintGroup.localPosition;
        for(var t=paintRenderer.transform;t!=null&&t!=loader.CurrentModel.transform;t=t.parent)
            Debug.Log($"[ToruPaintGeometry] transform={t.name} localPos={t.localPosition.ToString("F6")} localRot={t.localEulerAngles.ToString("F4")} scale={t.localScale.ToString("F6")} world={t.position.ToString("F6")} worldScale={t.lossyScale.ToString("F6")}");
        Debug.Log($"[ToruPaintGeometry] rendererType={paintRenderer.GetType().Name} bias={string.Join(",",paintBias)} bodyHead={loader.CurrentModel.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head).position.ToString("F6")} faceHead={face.position.ToString("F6")}");
        if(paintRenderer is SkinnedMeshRenderer ps) foreach(var bone in ps.bones) Debug.Log($"[ToruPaintGeometry] bone={bone?.name} world={bone?.position.ToString("F6")}");
        var faceSurface = parts.First(r=>(r.name=="face"||r.name=="face_close")&&r.gameObject.activeInHierarchy);
        var faceVertices = WorldVertices(faceSurface); var paintVertices = WorldVertices(paintRenderer);
        var distances=paintVertices.Select(v=>Mathf.Sqrt(faceVertices.Min(f=>(f-v).sqrMagnitude))).OrderBy(v=>v).ToArray();
        if(distances.Length>0) Debug.Log($"[ToruPaintGeometry] vertices={paintVertices.Length} nearestFaceVertexMin={distances.First():F6} median={distances[distances.Length/2]:F6} max={distances.Last():F6}");
        if(Environment.GetCommandLineArgs().Contains("-prismExpectPaintAlignment") && (distances.Length!=180 || distances.Last()>.003f))
        {Debug.LogError("[ToruPaintGeometry] Paint detached from the facial surface");EditorApplication.Exit(1);yield break;}
        paintGroup.localPosition=Vector3.zero;
        var aligned=WorldVertices(paintRenderer).Select(v=>Mathf.Sqrt(faceVertices.Min(f=>(f-v).sqrMagnitude))).OrderBy(v=>v).ToArray();
        Debug.Log($"[ToruPaintGeometry] zeroAttachmentPosition nearestFaceVertexMin={aligned.First():F6} median={aligned[aligned.Length/2]:F6} max={aligned.Last():F6}");
        paintGroup.localPosition=paintPosition;
        Debug.Log($"[ToruPaintGeometry] paintRotation={paintGroup.rotation.eulerAngles} faceRotation={face.rotation.eulerAngles}");
        var facial = loader.CurrentModel.GetComponent<PrismFacialController>();
        if (facial!=null) { facial.AutoBlink=false; facial.ResetExpression(); facial.ApplyNow(); }
        if(Environment.GetCommandLineArgs().Contains("-prismProbePaintAnimation"))
        {
            var player=AnimationPlayer.Instance;
            player.Play("5YB3JKGZD6YTDHELVWOGMJ3NXM","900_DressO_03_Cute_01_pose.anim",true);
            if(player.CurrentClip==null) {Debug.LogError("[ToruPaintMotion] Clip could not load");EditorApplication.Exit(1);yield break;}
            RenderPipelineManager.endCameraRendering+=ObservePaintMotion;
            while(motionFrames<120) {if(Time.realtimeSinceStartupAsDouble>deadline) {EditorApplication.Exit(1);yield break;} yield return null;}
            RenderPipelineManager.endCameraRendering-=ObservePaintMotion;
            Debug.Log($"[ToruPaintMotion] frames={motionFrames} maxPositionError={motionPositionError:F7} maxAngleError={motionAngleError:F5} nativePhysics=True");
            if(motionPositionError>.0001f||motionAngleError>.1f) {Debug.LogError("[ToruPaintMotion] Face option lagged behind the face");EditorApplication.Exit(1);yield break;}
            player.Stop();yield return null;yield return null;
        }
        foreach (var r in parts)
            foreach (var m in r.sharedMaterials.Where(m=>m!=null))
                Debug.Log($"[ToruFace] part={r.name} active={r.gameObject.activeSelf} enabled={r.enabled} shader={m.shader.name} material={m.name} bias={(m.HasProperty("_ZBias")?m.GetFloat("_ZBias"):0)} main={(m.HasProperty("_MainTex")?m.GetTexture("_MainTex")?.name:"")} shade={(m.HasProperty("_ShadeTex")?m.GetTexture("_ShadeTex")?.name:"")}");
        foreach(var r in loader.CurrentModel.GetComponentsInChildren<Renderer>(true))
            Debug.Log($"[ToruFace] renderer={AnimationUtility.CalculateTransformPath(r.transform,loader.CurrentModel.transform)} enabled={r.enabled} active={r.gameObject.activeInHierarchy}");
        capturing = true; RenderPipelineManager.endCameraRendering += Capture;
    }
    void ObservePaintMotion(ScriptableRenderContext context,Camera camera)
    {
        if(camera!=cam) return;
        motionFrames++;
        motionPositionError=Mathf.Max(motionPositionError,Vector3.Distance(paintGroup.position,face.position));
        motionAngleError=Mathf.Max(motionAngleError,Quaternion.Angle(paintGroup.rotation,face.rotation));
    }
    void Update()
    {
        if (!measuring) return;
        var now=Time.realtimeSinceStartupAsDouble; var ms=(now-previousFrame)*1000; previousFrame=now;
        maxFrame=Math.Max(maxFrame,ms); if(ms>100) {longFrames++;Debug.Log($"[ToruLoad] hitchMs={ms:F2}");}
    }
    void BeginLoadCamera(ScriptableRenderContext context,Camera camera)
    {if(camera==cam)cameraStarted=Time.realtimeSinceStartupAsDouble;}
    void EndLoadCamera(ScriptableRenderContext context,Camera camera)
    {
        if(camera!=cam||!measuring)return;
        var milliseconds=(Time.realtimeSinceStartupAsDouble-cameraStarted)*1000;
        if(milliseconds>15)Debug.Log($"[ToruLoad] renderSubmitMs={milliseconds:F2} shadows={PrismCharSelfShadow.Enabled}");
    }
    void OnDestroy()
    {
        RenderPipelineManager.beginCameraRendering-=BeginLoadCamera;
        RenderPipelineManager.endCameraRendering-=EndLoadCamera;
    }
    void LateUpdate()
    {
        if (!capturing) return;
        var control=controls[phase%controls.Length];
        RecoveredPrismRendererFeature.RejectFaceCardsForRegression=control=="no-lashes";
        RecoveredPrismRendererFeature.BypassFaceCardVisibilityForRegression=control=="native-bias";
        PrismCharSelfShadow.Enabled=control!="no-shadow";
        RecoveredPrismRendererFeature.ForceDrawOutline=control!="no-outline";
        CharacterLoader.Instance.CurrentHair.SetActive(control!="no-hair"&&control!="head-only");
        var body=CharacterLoader.Instance.CurrentModel.transform.Find("Body");
        if(body!=null) body.gameObject.SetActive(control!="no-body"&&control!="head-only");
        CharacterLoader.Instance.CostumeFacePaintVisible = control!="no-body-cheek";
        paintGroup.localPosition=control=="paint-zero-position"?Vector3.zero:paintPosition;
        for(var i=0;i<parts.Length;i++)
        {
            var name=parts[i].name.ToLowerInvariant();
            parts[i].gameObject.SetActive(active[i] && !(control=="no-lines" && (name.Contains("faceline")||name.Contains("mouthline"))) && !(control=="no-face"&&(name=="face"||name=="face_close")));
        }
        for(var i=0;i<lashes.Length;i++) if(lashes[i].HasProperty("_ZBias")) lashes[i].SetFloat("_ZBias",control=="zero-bias"?0:bias[i]);
        for(var i=0;i<paintMaterials.Length;i++) if(paintMaterials[i].HasProperty("_ZBias")) paintMaterials[i].SetFloat("_ZBias",control=="zero-paint-bias"?0:paintBias[i]);
        RecoveredPrismRendererFeature.InvalidateDrawList();
        var focus=face.position+face.up*.07f;
        cam.fieldOfView=20;
        cam.ResetProjectionMatrix();
        cam.transform.position=focus+face.rotation*Quaternion.Euler(0,angles[phase/controls.Length],0)*new Vector3(0,0,.95f);
        cam.transform.LookAt(focus,face.up);
    }
    static Vector3[] WorldVertices(Renderer renderer)
    {
        Mesh mesh;
        if(renderer is SkinnedMeshRenderer smr) {mesh=new Mesh();smr.BakeMesh(mesh,true);}
        else
        {
            mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
            if(!mesh.isReadable)
            {
                Debug.Log("[ToruPaintGeometry] GPU-only mesh="+mesh.name+" vertices="+mesh.vertexCount);
                var raw=@"C:\Users\Akuuus\Desktop\PrismViewer_logs\ToruLoadingFace20261119\paint_source_vertices.json";
                if(mesh.name=="cheek" && System.IO.File.Exists(raw))
                    return JsonUtility.FromJson<SourceVertices>(System.IO.File.ReadAllText(raw)).vertices.Select(v=>renderer.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();
                return Array.Empty<Vector3>();
            }
        }
        var vertices=mesh.vertices.Select(v=>renderer.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();
        if(renderer is SkinnedMeshRenderer) DestroyImmediate(mesh);
        return vertices;
    }
    [Serializable] sealed class SourceVertices { public Vector3[] vertices; }
    void Capture(ScriptableRenderContext context, Camera camera)
    {
        if(camera!=cam || !capturing) return;
        var old=RenderTexture.active; var tex=new Texture2D(512,512,TextureFormat.RGBA32,false);
        try
        {
            RenderTexture.active=target; tex.ReadPixels(new Rect(0,0,512,512),0,0); tex.Apply();
            // File orientation only: do not negate camera projection Y, which
            // changes front-face winding and invalidates one-sided eye/card tests.
            var pixels=tex.GetPixels32();
            for(var y=0;y<256;y++) for(var x=0;x<512;x++)
            {var a=y*512+x;var b=(511-y)*512+x;var p=pixels[a];pixels[a]=pixels[b];pixels[b]=p;}
            tex.SetPixels32(pixels); tex.Apply();
            var folder=@"C:\Users\Akuuus\Desktop\PrismViewer_logs\ToruLoadingFace20261119";
            System.IO.Directory.CreateDirectory(folder);
            var prefix=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("-prismToruOutput="))?.Split('=')[1]??"baseline";
            var name=$"{prefix}-yaw{angles[phase/controls.Length]}-{controls[phase%controls.Length]}";
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder,name+".png"),tex.EncodeToPNG());
            Debug.Log($"[ToruFace] output={name}");
        }
        finally {RenderTexture.active=old;DestroyImmediate(tex);}
        if(++phase<angles.Length*controls.Length) return;
        capturing=false; RenderPipelineManager.endCameraRendering-=Capture;
        Debug.Log("[ToruFace] COMPLETE offscreen=True noDesktopControl=True"); EditorApplication.Exit(0);
    }
}
