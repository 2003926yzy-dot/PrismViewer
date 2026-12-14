using System;
using System.Collections;
using System.Linq;
using UnityEngine;

// Opt-in batch regression: use the shipped catalog and keep the same installed
// head while equipping and removing an authored eye effect.
internal sealed class PrismCostumeEyeProbe : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        var arg = Environment.GetCommandLineArgs().FirstOrDefault(x => x.StartsWith("-prismCostumeEyeProbe=", StringComparison.Ordinal));
        if (!Application.isBatchMode || arg == null) return;
        var probe = new GameObject("__CostumeEyeProbe").AddComponent<PrismCostumeEyeProbe>();
        probe.fixture = arg.Substring("-prismCostumeEyeProbe=".Length);
    }

    string fixture;
    double deadline;

    IEnumerator Start()
    {
        deadline = Time.realtimeSinceStartupAsDouble +
            (fixture is "fuyuko-live-export" or "fuyuko-blender-material-export" or "fuyuko-tpose-export" ? 420 : 70);
        Application.runInBackground = true;
        if (fixture is "fuyuko-live-export" or "fuyuko-tpose-export")
        {
            // The live bake uses Unity's end-of-frame callback to capture the pose.
            yield return Run();
            Debug.Log("[CostumeEyeProbe] PASS " + fixture);
            Application.Quit();
            yield break;
        }
        using var jobs = new PrismCoroutineBatch(new[] { Run() }, concurrency: 1);
        yield return jobs.Run();
        if (jobs.Error != null)
        {
            Debug.LogError("[CostumeEyeProbe] FAIL " + jobs.Error);
            Application.Quit(1);
            yield break;
        }
        Debug.Log("[CostumeEyeProbe] PASS " + fixture);
        Application.Quit();
    }

    void Update()
    {
        if (deadline > 0 && Time.realtimeSinceStartupAsDouble > deadline)
        {
            Debug.LogError("[CostumeEyeProbe] FAIL timeout");
            Application.Quit(2);
        }
    }

    IEnumerator Run()
    {
        while (CharacterDatabase.Instance == null || !CharacterDatabase.Instance.IsLoaded || CharacterLoader.Instance == null)
            yield return null;
        if (fixture is "fuyuko-blender-material-export" or "fuyuko-tpose-export")
        {
            var ui = FindFirstObjectByType<ViewerUI>();
            yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
            var directory = System.IO.Path.Combine(Application.temporaryCachePath, "blender_materials_" + Guid.NewGuid().ToString("N"));
            var model = CharacterLoader.Instance.CurrentModel;
            yield return VerifyStaticBlend(model, directory);
            if (fixture == "fuyuko-tpose-export")
            {
                var player = AnimationPlayer.Instance;
                player.PlayAsync("QMBZICCZPBSFEOK47R2ASUXF64", "019_FuySOS");
                var timeout = Time.realtimeSinceStartupAsDouble + 30;
                while (!player.HasBodyPreview(model))
                {
                    Check(Time.realtimeSinceStartupAsDouble < timeout, "Could not start Fuyuko's live animation");
                    yield return null;
                }
                for (var frame = 0; frame < 12; frame++)
                    yield return null;
                var anchor = new GameObject("Offset preview test");
                anchor.transform.SetPositionAndRotation(new Vector3(2f, 0.4f, -1.5f), Quaternion.Euler(0f, 35f, 0f));
                model.transform.SetParent(anchor.transform, false);
                Check(model.transform.position.sqrMagnitude > 1f, "Expected a displaced preview");
                CharacterLoader.Instance.CurrentFacialController.SetGaze(1f, -1f);
                yield return VerifyStaticBlend(model, System.IO.Path.Combine(directory, "DuringAnimation"));
                Check(player.HasBodyPreview(model) && model.transform.parent == anchor.transform &&
                      model.transform.position.sqrMagnitude > 1f, "Static export changed the live preview");
                model.transform.SetParent(null, false);
                yield return FbxExporter.ExportCurrentModelRoutine(model, directory, exportAnimation: true);
                var animatedBlend = System.IO.Path.Combine(directory, "CharacterModel.blend");
                Check(System.IO.File.Exists(animatedBlend), FbxExporter.LastStatus);
                Debug.Log("[CostumeEyeProbe] animatedBlend=" + animatedBlend);
            }
            yield break;
        }
        if (fixture is "fuyuko-export" or "fuyuko-live-export")
        {
            yield return VerifyEyeExport(fixture == "fuyuko-live-export");
            yield break;
        }
        var loader = CharacterLoader.Instance;
        var db = CharacterDatabase.Instance;
        var (character, dress, bundle) = fixture switch
        {
            "glow" => ("8", "2394", "2LYYX4MPYWIKO34JKMDBDS4UQM"),
            "sprite" => ("14", "2241", "3BKL3VBXVGSKVWYFWH2GCGQT54"),
            _ => throw new ArgumentException("Unknown costume eye fixture " + fixture)
        };
        bool HasDress(CharacterDatabase.BundleEntry e) => e.containers != null &&
            e.containers.Any(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                System.IO.Path.GetFileName(p).StartsWith("m_dress_" + dress + "_", StringComparison.OrdinalIgnoreCase));
        var matched = db.GetDresses(character).First(HasDress);
        var plain = db.GetDresses(character).First(e => !HasDress(e) && e.containers != null &&
            e.containers.Any(p => p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)));
        var head = db.GetHeads(character).Single();
        CharacterLoader.EnableOriginalGameShadersDefault();
        yield return loader.PrefetchPartAsync(plain); loader.LoadBody(plain);
        yield return loader.PrefetchPartAsync(head); loader.LoadHead(head);
        var installedHead = loader.CurrentHead;
        Check(installedHead != null, "Head did not load");
        Material Eye() => installedHead.GetComponentsInChildren<Renderer>(true).First(r => r.name == "eyesclera_L").sharedMaterial;
        var rest = EyeState(Eye());
        Debug.Log("[CostumeEyeProbe] base " + rest);

        yield return loader.PrefetchPartAsync(matched);
        var exact = BundleManager.Instance.LoadWithDeps(bundle)?.LoadAllAssets<Material>().Single(m => m.name == ("M_eye_L_" + dress));
        Check(exact != null && exact.GetTexture("_IrisTex") != null, "Exact local costume source is missing");
        loader.LoadBody(matched);
        Check(loader.CurrentHead == installedHead, "Costume change replaced the head");
        var worn = Eye();
        var expected = EyeState(exact);
        var actual = EyeState(worn);
        Debug.Log("[CostumeEyeProbe] expected " + expected);
        Debug.Log("[CostumeEyeProbe] worn     " + actual);
        if (fixture == "glow")
            Check(exact.GetFloat("_GlowInDarkness") == 1 && exact.GetTexture("_EmissionMap") != null, "Game glow fixture is not authored");
        else
            Check(exact.GetFloat("_UseSpriteAnimation") == 1 && exact.GetFloat("_Columns") == 4, "Game sprite fixture is not authored");
        Check(actual == expected, "Costume eye did not receive its complete authored state");

        yield return loader.PrefetchPartAsync(plain); loader.LoadBody(plain);
        Check(loader.CurrentHead == installedHead && EyeState(Eye()) == rest, "Costume eye state leaked back to the default outfit");
        Debug.Log("[CostumeEyeProbe] restored " + EyeState(Eye()));
    }

    static IEnumerator VerifyStaticBlend(GameObject model, string directory)
    {
        yield return FbxExporter.ExportCurrentModelRoutine(model, directory);
        var blend = System.IO.Path.Combine(directory, "CharacterModel_TPose.blend");
        Check(System.IO.File.Exists(blend), FbxExporter.LastStatus);
        Debug.Log("[CostumeEyeProbe] blend=" + blend);
    }

    static IEnumerator VerifyEyeExport(bool animated)
    {
#if UNITY_EDITOR || FBXSDK_RUNTIME
        var ui = FindFirstObjectByType<ViewerUI>();
        yield return ui.EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        if (!animated && Environment.GetCommandLineArgs().Contains("-prismBrowProbe"))
            VerifyBrowSource();
        if (animated)
        {
            var player = AnimationPlayer.Instance;
            player.PlayAsync("QMBZICCZPBSFEOK47R2ASUXF64", "019_FuySOS");
            var timeout = Time.realtimeSinceStartupAsDouble + 30;
            while (player.CurrentClip == null || !player.IsPreviewActive)
            {
                Check(Time.realtimeSinceStartupAsDouble < timeout, "Could not start Fuyuko's live animation");
                yield return null;
            }
        }
        var directory = System.IO.Path.Combine(Application.temporaryCachePath, "eye_export_" + Guid.NewGuid().ToString("N"));
        var raw = System.IO.Path.Combine(directory, ".PrismBakeCache", "CharacterModel_raw.fbx");
        var textures = System.IO.Path.Combine(directory, "CharacterModel_Textures");
        var model = CharacterLoader.Instance.CurrentModel;
        if (!animated)
        {
            System.IO.Directory.CreateDirectory(directory);
            WriteMeshReference(model, System.IO.Path.Combine(directory, "PreviewVertices.bin"));
        }
        yield return FbxExporter.ExportAllRawTexturesRoutine(model, "CharacterModel", directory);
        if (animated && Environment.GetCommandLineArgs().Contains("-prismEyelidProbe"))
        {
            var face = CharacterLoader.Instance.CurrentFaceAnimator;
            var timeout = Time.realtimeSinceStartupAsDouble + 8;
            while (face.GetFloat("EyeLClose") < .99f)
            {
                Check(Time.realtimeSinceStartupAsDouble < timeout, "Could not reproduce export beginning with closed eyes");
                yield return null;
            }
            Debug.Log("[EyelidProbe] starting export from a fully closed pose");
        }
        bool exported = false;
        string summary = null;
        yield return RuntimeFbxSdkExporter.ExportRoutine(model, raw, textures, (ok, message) =>
        {
            exported = ok;
            summary = message;
        });
        Check(exported, summary);
        var images = System.IO.Directory.GetFiles(textures, "*__EyeSurface_18_eye_2219_col.png");
        Check(images.Length == 2, "Expected composited PNGs for both Fuyuko eyes");
        Debug.Log("[CostumeEyeProbe] raw=" + raw);
#else
        throw new NotSupportedException("The export fixture requires the FBX SDK");
#endif
    }

    internal static void WriteMeshReference(GameObject model, string path)
    {
        using var reference = new System.IO.BinaryWriter(System.IO.File.Create(path));
        var meshes = model.GetComponentsInChildren<SkinnedMeshRenderer>()
            .Where(r => r.enabled && r.name is "bodyskin" or "dress" or "BackHair01" or "headwear" or "face_close").ToArray();
        reference.Write(meshes.Length);
        foreach (var renderer in meshes)
        {
            var mesh = new Mesh();
            renderer.BakeMesh(mesh, true);
            reference.Write(renderer.name);
            reference.Write(mesh.vertexCount);
            foreach (var vertex in mesh.vertices)
            {
                var point = renderer.localToWorldMatrix.MultiplyPoint3x4(vertex);
                reference.Write(point.x);
                reference.Write(point.y);
                reference.Write(point.z);
            }
            Destroy(mesh);
        }
    }

    static void VerifyBrowSource()
    {
        var loader = CharacterLoader.Instance;
        var manager = BundleManager.Instance;
        var expressions = PrismSosExpressions.Read(manager.EffectiveBundleRoot, manager.gameInstallRoot);
        Check(expressions.BrowCount == 41 && Mathf.Abs(expressions.EvaluateBrows(407d / 60d).shape.y - .125f) < .00001f &&
              Mathf.Abs(expressions.EvaluateBrows(530d / 60d).shape.y - 1f) < .00001f,
            "The authored SOS brow transition did not evaluate at the expected times");
        var facial = loader.CurrentModel.GetComponentInChildren<PrismFacialController>();
        var brows = loader.CurrentHead.GetComponentsInChildren<SkinnedMeshRenderer>()
            .Where(r => r.name is "eyebrow_L" or "eyebrow_R").ToArray();
        Check(brows.Length == 2, "Expected two brow meshes");
        facial.ApplyDrivenEyesAndBrows(Vector4.zero, Vector3.zero, Vector2.zero);
        var neutral = brows.Select(r => Enumerable.Range(0, r.sharedMesh.blendShapeCount).Select(r.GetBlendShapeWeight).ToArray()).ToArray();
        var pose = expressions.EvaluateBrows(530d / 60d);
        facial.ApplyDrivenEyesAndBrows(Vector4.zero, pose.shape, pose.addition);
        for (var i = 0; i < brows.Length; i++)
        {
            var renderer = brows[i];
            var changed = Enumerable.Range(0, renderer.sharedMesh.blendShapeCount)
                .Where(index => Mathf.Abs(neutral[i][index] - renderer.GetBlendShapeWeight(index)) > 1f).ToArray();
            Debug.Log($"[BrowProbe] {renderer.name} changed={string.Join(",", changed.Select(index => renderer.sharedMesh.GetBlendShapeName(index) + "=" + renderer.GetBlendShapeWeight(index)))}");
            Check(changed.Length > 0, "The native brow event did not move " + renderer.name);
        }
        facial.ApplyDrivenEyesAndBrows(Vector4.zero, Vector3.zero, Vector2.zero);
    }

    static string EyeState(Material m)
    {
        string Tex(string name)
        {
            var tex = m.GetTexture(name);
            return tex == null || tex == Texture2D.blackTexture ? "(none)" : tex.name;
        }
        return $"iris={Tex("_IrisTex")} high={Tex("_HighLightTex")} emit={Tex("_EmissionMap")} " +
               $"color={m.GetColor("_EmissionColor"):F3} glow={m.GetFloat("_GlowInDarkness")} " +
               $"sprite={m.GetFloat("_UseSpriteAnimation")} grid={m.GetFloat("_Columns")}x{m.GetFloat("_Rows")} @{m.GetFloat("_Speed")}";
    }

    static void Check(bool okay, string message)
    {
        if (!okay) throw new InvalidOperationException(message);
    }
}
