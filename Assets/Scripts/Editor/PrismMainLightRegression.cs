using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismMainLightRegression
{
    public static void VerifyAndBuild()
    {
        try
        {
            var type = typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass", BindingFlags.NonPublic);
            var bind = type.GetMethod("BindMainLight", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(CommandBuffer) }, null);
            var savedAmbient = RenderSettings.ambientSkyColor;
            try
            {
                RenderSettings.ambientSkyColor = Color.black;
                foreach (var color in new[] { new Vector4(.01f,.02f,.03f,1), new Vector4(2f,.1f,0f,1), new Vector4(0,0,0,1) })
                {
                    var direction = new Vector4(.3f,.8f,-.2f,0);
                    RecoveredPrismShaderGlobals.UpdateMainLight(direction,color);
                    using (var cmd = new CommandBuffer())
                    {
                        bind.Invoke(null,new object[] {cmd});
                        RecoveredPrismShaderGlobals.Bind(cmd);
                        Graphics.ExecuteCommandBuffer(cmd);
                    }
                    Check(Shader.GetGlobalVector("_MainLightColor"),color,"main color");
                    Check(Shader.GetGlobalVector("_MainLightPosition"),direction,"main direction");
                    Check(Shader.GetGlobalVector("_SaturateLightColorAmbientSky"),new Vector4(Mathf.Clamp01(color.x),Mathf.Clamp01(color.y),Mathf.Clamp01(color.z),1),"ambient sum");
                }
                Debug.Log("[MainLightRegression] PASS dim/color-HDR/no-light through production CommandBuffer binding");
            }
            finally { RenderSettings.ambientSkyColor = savedAmbient; }
            PrismDepthRegression.Run();
            PrismNativeLightingRegression.Run();
            PrismViewerPlayerBuilder.BuildWindowsPlayerBatch();
        }
        catch (Exception ex) { Debug.LogError("[MainLightRegression] FAIL " + ex); EditorApplication.Exit(1); }
    }

    private static void Check(Vector4 actual, Vector4 expected, string label)
    {
        if ((actual-expected).sqrMagnitude > 1e-9f) throw new Exception(label+" expected="+expected+" actual="+actual);
    }
}
