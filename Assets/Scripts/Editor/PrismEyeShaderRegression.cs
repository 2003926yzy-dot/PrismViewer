using System;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismEyeShaderRegression
{
    public static void Run()
    {
        const int size = 16;
        const int slot = 3;
        const int count = RecoveredPrismShaderGlobals.CharacterCountMax;
        var shader = Shader.Find("Prism/EyeBall");
        if (shader == null || !shader.isSupported)
            throw new Exception("Prism/EyeBall needs a graphics device");

        var mat = new Material(shader);
        var mesh = new Mesh();
        var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        var read = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
        var clear = CreateTex(Color.clear);
        var mask = CreateTex(new Color(.5f, 0f, 0f, 1f));
        var oldActive = RenderTexture.active;
        using var cmd = new CommandBuffer();
        using var personal = new ComputeBuffer(count, 16);
        using var eye = new ComputeBuffer(count, 12);
        using var shake = new ComputeBuffer(count, 4);
        using var dither = new ComputeBuffer(count, 4);

        try
        {
            var pass = mat.FindPass("ForwardUnlit");
            if (pass < 0) throw new Exception("Eye forward pass missing");
            var baseColor = new Color(.8f, .2f, .1f, .5f);
            var emissionColor = new Color(0, .4f, .2f, 1);
            mat.SetColor("_Color", baseColor);
            mat.SetTexture("_BaseTex", Texture2D.whiteTexture);
            mat.SetTexture("_IrisTex", clear);
            mat.SetTexture("_HighLightTex", clear);
            mat.SetTexture("_EmissionMap", mask);
            mat.SetColor("_EmissionColor", emissionColor);
            mat.SetFloat("_Cull", (float)CullMode.Off);
            mat.SetFloat("_ZTest", (float)CompareFunction.Always);
            mat.SetFloat("_CharacterIndex", slot);
            mesh.vertices = new[] { new Vector3(-1,-1,.5f), new Vector3(-1,1,.5f), new Vector3(1,1,.5f), new Vector3(1,-1,.5f) };
            mesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            var lights = new Vector4[count];
            lights[slot] = Vector4.one * .5f;
            personal.SetData(lights);
            eye.SetData(new Vector3[count]);
            shake.SetData(new float[count]);
            if (!rt.Create()) throw new Exception("Eye test render target could not be allocated");

            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
            {
                baseColor = baseColor.linear;
                emissionColor = emissionColor.linear;
            }
            var rgb = new Vector3(baseColor.r, baseColor.g, baseColor.b)
                + .5f * new Vector3(emissionColor.r, emissionColor.g, emissionColor.b);
            var gray = Vector3.one * Vector3.Dot(rgb, new Vector3(.299f, .587f, .114f));
            var thresholds = new[] { 1,9,3,11, 13,5,15,7, 4,12,2,10, 16,8,14,6 };
            var strengths = new float[count];
            strengths[0] = 1f; // Choosing slot zero instead of the authored slot must fail.
            foreach (var (mono, fade) in new (float, float)[] { (0f, 0f), (.375f, 0f), (1f, .5f), (0f, 1f) })
            {
                strengths[slot] = fade;
                dither.SetData(strengths);
                cmd.Clear();
                cmd.SetGlobalFloat("_GlobalMonochrome", mono);
                cmd.SetGlobalFloat("_CameraClipBias", 0f);
                cmd.SetGlobalVector("_SaturateLightColorAmbientSky", Vector4.one);
                cmd.SetGlobalBuffer("_PersonalLightBuffer", personal);
                cmd.SetGlobalBuffer("_EyeParameterBuffer", eye);
                cmd.SetGlobalBuffer("_HighlightShakingBuffer", shake);
                cmd.SetGlobalBuffer("_DitherStrengthBuffer", dither);
                cmd.SetRenderTarget(rt);
                cmd.ClearRenderTarget(true, true, Color.clear);
                cmd.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.identity);
                cmd.DrawMesh(mesh, Matrix4x4.identity, mat, 0, pass);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                var expected = Vector3.Lerp(rgb, gray, mono);
                int drawn = 0;
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // Identity projection into this offscreen target: the readback
                    // rows follow the same order as SV_Position for this draw.
                    bool keep = thresholds[(x & 3) * 4 + (y & 3)] / 17f >= fade;
                    var actual = read.GetPixel(x, y);
                    var want = keep ? new Vector4(expected.x, expected.y, expected.z, 1) : Vector4.zero;
                    if (((Vector4)actual - want).sqrMagnitude > 1e-5f)
                        throw new Exception($"Eye equation/pattern mismatch at {x},{y}: mono={mono} fade={fade} expected={want} actual={actual}");
                    if (keep) drawn++;
                }
                Debug.Log($"[EyeShaderRegression] PASS mono={mono} fade={fade} pixels={drawn}/{size * size}");
            }
        }
        finally
        {
            RenderTexture.active = oldActive;
            RecoveredPrismShaderGlobals.BindGlobal();
            rt.Release();
            foreach (var obj in new UnityEngine.Object[] { mat, mesh, rt, read, clear, mask })
                UnityEngine.Object.DestroyImmediate(obj);
        }
    }

    private static Texture2D CreateTex(Color color)
    {
        var tex = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
        tex.SetPixel(0, 0, color);
        tex.Apply();
        return tex;
    }
}
