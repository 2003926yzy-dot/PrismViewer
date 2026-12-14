using System;
using UnityEditor;
using UnityEngine;

public static class PrismBakeSpaceRegression
{
    public static void ProbeBatch()
    {
        try { Run(false); EditorApplication.Exit(0); }
        catch (Exception e) { Debug.LogError(e); EditorApplication.Exit(1); }
    }

    public static void Run(bool verifyProduction)
    {
        foreach (var scale in new[] { Vector3.one, new Vector3(-1,1,1), new Vector3(1,1,-1), new Vector3(-1,1,-1), new Vector3(2,3,4) })
        {
            var root = new GameObject("BakeSpaceRegression");
            var mesh = new Mesh();
            var baked = new Mesh();
            try
            {
                root.transform.position = new Vector3(2, 3, 4);
                root.transform.rotation = Quaternion.Euler(0, 27, 0);
                root.transform.localScale = scale;
                var bone = new GameObject("bone").transform;
                bone.SetParent(root.transform, false);
                var smr = root.AddComponent<SkinnedMeshRenderer>();
                mesh.vertices = new[] { new Vector3(.3f,.2f,.7f), new Vector3(-.4f,.5f,.1f), new Vector3(.1f,.8f,-.6f) };
                mesh.triangles = new[] { 0,1,2 };
                mesh.bindposes = new[] { bone.worldToLocalMatrix * root.transform.localToWorldMatrix };
                mesh.boneWeights = new[] { new BoneWeight { boneIndex0=0,weight0=1 }, new BoneWeight { boneIndex0=0,weight0=1 }, new BoneWeight { boneIndex0=0,weight0=1 } };
                mesh.RecalculateNormals();
                smr.sharedMesh = mesh;
                smr.bones = new[] { bone };
                smr.rootBone = bone;
                bone.localRotation = Quaternion.Euler(0, 180, 0);
                foreach (var useScale in new[] { false, true })
                {
                    smr.BakeMesh(baked, useScale);
                    var error = 0f;
                    var transformError = 0f;
                    for (var i=0;i<mesh.vertexCount;i++)
                    {
                        var expected = bone.localToWorldMatrix.MultiplyPoint3x4(mesh.bindposes[0].MultiplyPoint3x4(mesh.vertices[i]));
                        var actual = smr.localToWorldMatrix.MultiplyPoint3x4(baked.vertices[i]);
                        error = Mathf.Max(error, Vector3.Distance(expected, actual));
                        transformError = Mathf.Max(transformError, Vector3.Distance(expected, smr.transform.localToWorldMatrix.MultiplyPoint3x4(baked.vertices[i])));
                    }
                    Debug.Log($"[BakeSpaceRegression] scale={scale} useScale={useScale} rendererMatrixError={error:F7} transformMatrixError={transformError:F7}");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(mesh); UnityEngine.Object.DestroyImmediate(baked); }
        }
    }
}
