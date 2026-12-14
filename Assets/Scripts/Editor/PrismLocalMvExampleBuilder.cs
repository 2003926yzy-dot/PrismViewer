using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

public static class PrismLocalMvExampleBuilder
{
    const float Length = 3f;

    public static void BuildWindowsBatch()
    {
        var args = Environment.GetCommandLineArgs();
        var outputArg = Array.IndexOf(args, "-prismMvExampleOut");
        if (outputArg < 0 || outputArg + 1 == args.Length) throw new ArgumentException("Supply -prismMvExampleOut.");
        var destination = Path.GetFullPath(args[outputArg + 1]);
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        var name = "__PrismLocalMvExample_" + Guid.NewGuid().ToString("N");
        var folder = "Assets/" + name;
        AssetDatabase.CreateFolder("Assets", name);
        var root = new GameObject("OriginalPair");
        try
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            AssetDatabase.CreateAsset(timeline, folder + "/Pair.playable");
            var director = root.AddComponent<PlayableDirector>();
            director.playOnAwake = false;
            director.playableAsset = timeline;
            var source = root.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.clip = MakeAudio(folder + "/Duet.wav");

            var mouthMaterial = MakeMaterial(folder, "Mouth", new Color(.08f, .04f, .08f));
            var mouthMesh = MakeMouth(folder);
            var copper = MakePerformer(root.transform, "Copper", -1.15f,
                MakeMaterial(folder, "Copper", new Color(.92f, .39f, .15f)), mouthMaterial, mouthMesh);
            var teal = MakePerformer(root.transform, "Teal", 1.15f,
                MakeMaterial(folder, "Teal", new Color(.11f, .74f, .70f)), mouthMaterial, mouthMesh);
            Bind(folder, timeline, director, copper, ActorClip("Copper motion", .8f, 0f, 80f));
            Bind(folder, timeline, director, teal, ActorClip("Teal motion", -.55f, 75f, 5f));

            var cameraRig = new GameObject("Camera Rig");
            cameraRig.transform.SetParent(root.transform, false);
            cameraRig.transform.localPosition = new Vector3(0, 1.3f, -6f);
            var camera = new GameObject("Shot");
            camera.transform.SetParent(cameraRig.transform, false);
            var view = camera.AddComponent<Camera>();
            view.enabled = false;
            view.fieldOfView = 38f;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(.10f, .13f, .18f);
            var cameraClip = new AnimationClip { name = "Camera motion" };
            cameraClip.SetCurve("Shot", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0f, -.65f, Length, .65f));
            Bind(folder, timeline, director, cameraRig.AddComponent<Animator>(), cameraClip);

            var lightNode = new GameObject("Key Light");
            lightNode.transform.SetParent(root.transform, false);
            lightNode.transform.rotation = Quaternion.Euler(26f, -26f, 0);
            var lamp = lightNode.AddComponent<Light>();
            lamp.type = LightType.Directional;
            lamp.intensity = 1.4f;
            var prefab = folder + "/OriginalPair.prefab";
            EditorUtility.SetDirty(timeline);
            PrefabUtility.SaveAsPrefabAsset(root, prefab);
            AssetDatabase.SaveAssets();
            PrismLocalMvBundleBuilder.Build(prefab, destination);
        }
        finally
        {
            Object.DestroyImmediate(root);
            AssetDatabase.DeleteAsset(folder);
        }
    }

    static void Bind(string folder, TimelineAsset timeline, PlayableDirector director, Animator animator, AnimationClip motion)
    {
        AssetDatabase.CreateAsset(motion, folder + "/" + motion.name + ".anim");
        var track = timeline.CreateTrack<AnimationTrack>(null, animator.name);
        var clip = track.CreateClip<AnimationPlayableAsset>();
        ((AnimationPlayableAsset)clip.asset).clip = motion;
        clip.duration = Length;
        director.SetGenericBinding(track, animator);
    }

    static AnimationClip ActorClip(string name, float raise, float firstMouth, float secondMouth)
    {
        var clip = new AnimationClip { name = name };
        clip.SetCurve("Head", typeof(Transform), "localPosition.y",
            new AnimationCurve(new Keyframe(0f, 1.7f), new Keyframe(1.5f, 1.7f + raise), new Keyframe(Length, 1.7f)));
        clip.SetCurve("Head/Mouth", typeof(SkinnedMeshRenderer), "blendShape.Open",
            AnimationCurve.Linear(0f, firstMouth, Length, secondMouth));
        return clip;
    }

    static Animator MakePerformer(Transform parent, string name, float x, Material shell, Material mouth, Mesh mesh)
    {
        var actor = new GameObject(name);
        actor.transform.SetParent(parent, false);
        actor.transform.localPosition = new Vector3(x, 0, 0);
        Part(PrimitiveType.Cube, "Body", actor.transform, new Vector3(0, .63f, 0),
            new Vector3(.84f, 1.24f, .64f), shell);
        var head = Part(PrimitiveType.Cube, "Head", actor.transform, new Vector3(0, 1.7f, 0),
            new Vector3(.8f, .61f, .69f), shell);
        foreach (var side in new[] { -.24f, .24f })
            Part(PrimitiveType.Sphere, "Eye", head, new Vector3(side, .18f, -.515f), Vector3.one * .14f, mouth);
        var jaw = new GameObject("Mouth");
        jaw.transform.SetParent(head, false);
        jaw.transform.localPosition = new Vector3(0, -.18f, -.52f);
        var face = jaw.AddComponent<SkinnedMeshRenderer>();
        face.sharedMesh = mesh;
        face.sharedMaterial = mouth;
        face.updateWhenOffscreen = true;
        return actor.AddComponent<Animator>();
    }

    static Transform Part(PrimitiveType type, string name, Transform parent, Vector3 position, Vector3 scale, Material material)
    {
        var part = GameObject.CreatePrimitive(type);
        part.name = name;
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localScale = scale;
        Object.DestroyImmediate(part.GetComponent<Collider>());
        part.GetComponent<Renderer>().sharedMaterial = material;
        return part.transform;
    }

    static Mesh MakeMouth(string folder)
    {
        var mesh = new Mesh { name = "Mouth" };
        mesh.vertices = new[] { new Vector3(-.25f, 0, 0), new Vector3(.25f, 0, 0),
            new Vector3(.19f, .06f, 0), new Vector3(-.19f, .06f, 0) };
        mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        mesh.RecalculateNormals();
        var open = new[] { Vector3.down * .22f, Vector3.down * .22f, Vector3.zero, Vector3.zero };
        mesh.AddBlendShapeFrame("Open", 100f, open, new Vector3[4], new Vector3[4]);
        AssetDatabase.CreateAsset(mesh, folder + "/Mouth.asset");
        return mesh;
    }

    static Material MakeMaterial(string folder, string name, Color color)
    {
        var material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name, color = color };
        AssetDatabase.CreateAsset(material, folder + "/" + name + ".mat");
        return material;
    }

    static AudioClip MakeAudio(string asset)
    {
        const int frequency = 48000;
        const int bytes = (int)Length * frequency * sizeof(short);
        using (var writer = new BinaryWriter(File.Create(asset)))
        {
            writer.Write(0x46464952); writer.Write(bytes + 36); writer.Write(0x45564157);
            writer.Write(0x20746d66); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(frequency); writer.Write(frequency * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(0x61746164); writer.Write(bytes);
            var notes = new[] { 261.63d, 329.63d, 392d, 523.25d, 392d, 329.63d };
            for (var i = 0; i < bytes / 2; i++)
            {
                var time = i / (double)frequency;
                var note = time * 2d;
                var phase = note - (int)note;
                var envelope = Math.Sin(Math.PI * phase);
                writer.Write((short)(5500 * envelope * Math.Sin(2d * Math.PI * notes[(int)note] * time)));
            }
        }
        AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
        var importer = (AudioImporter)AssetImporter.GetAtPath(asset);
        var settings = importer.defaultSampleSettings;
        settings.loadType = AudioClipLoadType.DecompressOnLoad;
        settings.compressionFormat = AudioCompressionFormat.PCM;
        importer.defaultSampleSettings = settings;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<AudioClip>(asset);
    }
}
