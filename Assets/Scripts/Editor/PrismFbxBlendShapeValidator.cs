using System;
using System.IO;
using Autodesk.Fbx;
using UnityEditor;
using UnityEngine;

public static class PrismFbxBlendShapeValidator
{
    public static void ValidateBatch()
    {
        var args = Environment.GetCommandLineArgs();
        string path = null;
        for (var i = 0; i + 1 < args.Length; i++)
            if (args[i].Equals("-prismFbxValidate", StringComparison.OrdinalIgnoreCase))
                path = args[i + 1];

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Debug.LogError("[FbxValidate] Missing FBX: " + path);
            EditorApplication.Exit(2);
            return;
        }

        var channels = 0;
        var nonZero = 0;
        using (var manager = FbxManager.Create())
        {
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var importer = Autodesk.Fbx.FbxImporter.Create(manager, "PrismValidator");
            if (!importer.Initialize(path, -1, io))
            {
                Debug.LogError("[FbxValidate] Initialize failed: " +
                               importer.GetStatus().GetErrorString());
                importer.Destroy();
                EditorApplication.Exit(3);
                return;
            }

            var scene = FbxScene.Create(manager, "ValidationScene");
            if (!importer.Import(scene))
            {
                Debug.LogError("[FbxValidate] Import failed: " +
                               importer.GetStatus().GetErrorString());
                importer.Destroy();
                scene.Destroy();
                EditorApplication.Exit(4);
                return;
            }
            importer.Destroy();
            CountBlendShapes(scene.GetRootNode(), ref channels, ref nonZero);
            scene.Destroy();
        }

        Debug.Log($"[FbxValidate] path={path} blendShapeChannels={channels} nonZeroWeights={nonZero}");
        EditorApplication.Exit(channels > 0 && nonZero > 0 ? 0 : 5);
    }

    static void CountBlendShapes(FbxNode node, ref int channels, ref int nonZero)
    {
        if (node == null) return;
        var mesh = node.GetMesh();
        if (mesh != null)
        {
            var deformerCount = mesh.GetDeformerCount(FbxDeformer.EDeformerType.eBlendShape);
            for (var deformerIndex = 0; deformerIndex < deformerCount; deformerIndex++)
            {
                var blendShape = mesh.GetBlendShapeDeformer(deformerIndex);
                if (blendShape == null) continue;
                for (var channelIndex = 0;
                     channelIndex < blendShape.GetBlendShapeChannelCount();
                     channelIndex++)
                {
                    var channel = blendShape.GetBlendShapeChannel(channelIndex);
                    if (channel == null) continue;
                    channels++;
                    if (Math.Abs(channel.DeformPercent.Get()) > 0.001)
                        nonZero++;
                }
            }
        }
        for (var child = 0; child < node.GetChildCount(); child++)
            CountBlendShapes(node.GetChild(child), ref channels, ref nonZero);
    }
}
