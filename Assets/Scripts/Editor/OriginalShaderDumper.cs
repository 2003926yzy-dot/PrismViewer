using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Recovers as much information as Unity still keeps in the game's compiled
/// shader AssetBundles. A player build normally strips the original comments,
/// includes and HLSL layout, but it retains the parsed properties, subshaders,
/// passes, tags, keywords and platform programs required by the player.
/// </summary>
public static class OriginalShaderDumper
{
    private const string BundleRoot = @"F:\1bundle_sorted\01_unity_bundle_fixed";
    private const string OutputRoot = "Assets/RecoveredShaders";
    private static readonly string DesktopMirrorRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "PrismViewer_logs", "original_shaders");

    private sealed class ShaderBundleEntry
    {
        public string Hash;
        public string AssetPath;
        public string FileStem;

        public ShaderBundleEntry(string hash, string assetPath, string fileStem)
        {
            Hash = hash;
            AssetPath = assetPath;
            FileStem = fileStem;
        }
    }

    private static readonly ShaderBundleEntry[] ShaderBundles =
    {
        new ShaderBundleEntry("IRA6TCNCUAJ6GAMCOGUMYUDYDI", "yi6ytna/characterunlit.shader", "CharacterUnlit"),
        new ShaderBundleEntry("MY5QKDTQY2BNB37JGWXXDL55MM", "yi6ytna/characterunlitbloom.shader", "CharacterUnlitBloom"),
        new ShaderBundleEntry("YHLWNEXLE6JFFFJEBUMB37JTZU", "klxfacy/characteroutline.shader", "CharacterOutline"),
        new ShaderBundleEntry("Z5HBBCOX4V6WPPPLFMKW6HPJ4Q", "apgcqbq/hair.shader", "Hair"),
        new ShaderBundleEntry("EV4K2JBAKY2TKT54GRF4EIFU7A", "apgcqbq/hairbloom.shader", "HairBloom"),
        new ShaderBundleEntry("DXLHM7MQ7Z4FVLNLLEL4RQIW24", "vqfs3ua/eyeball.shader", "Eyeball"),
        new ShaderBundleEntry("BUYCL5TCUXLZONQH6D3YDQCQCI", "bccy5zi/masktexture.shader", "MaskTexture"),
        new ShaderBundleEntry("RXNDSXTH72ETDQ7MB2N6SOOZIE", "x3gfpsa/maskedrigid.shader", "MaskedRigid"),
        new ShaderBundleEntry("ABDEJTIR5DYG7U34H4SNWZN334", "q2qdrny/normaltexturemaskblend.shader", "NormalTextureMaskBlend"),
        new ShaderBundleEntry("DB2K6E6UFDYHWRYSMDPKAN3IKA", "l6ymxvq/normaltexture.shader", "NormalTexture"),
        new ShaderBundleEntry("77RTL7OYMM2NHKH3ZG5DYRFNWY", "apgcqbq/fakeshadow.shader", "FakeShadow"),
    };

    [MenuItem("Tools/Prism/Recover Original Shaders")]
    public static void RecoverOriginalShaders()
    {
        Directory.CreateDirectory(OutputRoot);
        Directory.CreateDirectory(Path.Combine(OutputRoot, "Bundles"));
        Directory.CreateDirectory(Path.Combine(OutputRoot, "Sources"));

        var report = new StringBuilder(64 * 1024);
        report.AppendLine("Prism original shader recovery");
        report.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        report.AppendLine("Unity: " + Application.unityVersion);
        report.AppendLine("Graphics API: " + SystemInfo.graphicsDeviceType);
        report.AppendLine();
        report.AppendLine("说明：Sources 中出现 .shader 才代表找回了 ShaderLab 文本；");
        report.AppendLine("否则 Bundles 是原始编译数据，报告用于等效重建，不能伪装成逐字源码。");
        report.AppendLine();

        var recovered = 0;
        var textRecovered = 0;
        var reportPath = Path.Combine(OutputRoot, "prism_original_shader_report.txt");
        Directory.CreateDirectory(DesktopMirrorRoot);
        var desktopReportPath = Path.Combine(DesktopMirrorRoot, "prism_original_shader_report.txt");

        // Flush after each entry so a late ShaderData crash cannot truncate the last shaders.
        void FlushReport()
        {
            var text = report.ToString();
            File.WriteAllText(reportPath, text, new UTF8Encoding(true));
            try
            {
                File.WriteAllText(desktopReportPath, text, new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OriginalShaderDumper] Desktop mirror write failed: " + ex.Message);
            }
        }

        foreach (var entry in ShaderBundles)
        {
            try
            {
                if (RecoverShaderBundle(entry, report, out var gotText))
                    recovered++;
                if (gotText)
                    textRecovered++;
            }
            catch (Exception ex)
            {
                report.AppendLine("FATAL per-entry: " + ex);
                Debug.LogError("[OriginalShaderDumper] " + entry.FileStem + ": " + ex);
            }
            report.AppendLine();
            FlushReport();
        }

        report.AppendLine("===== SUMMARY =====");
        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "recovered_bundles={0}/{1} shaderlab_text={2}",
            recovered, ShaderBundles.Length, textRecovered));
        report.AppendLine("desktop_mirror: " + desktopReportPath);
        report.AppendLine("NOTE: ShaderLab .shader source is player-stripped; bundles + this report are evidence, not full source.");
        FlushReport();
        AssetDatabase.Refresh();

        var message = string.Format(
            "原始 Shader 恢复完成：{0}/{1} 个包已读取，{2} 个取回 ShaderLab 文本。\n报告：{3}\n桌面镜像：{4}",
            recovered, ShaderBundles.Length, textRecovered, reportPath, desktopReportPath);
        Debug.Log("[OriginalShaderDumper] " + message);
        if (!Application.isBatchMode)
        {
            EditorUtility.DisplayDialog("Prism Shader 恢复", message, "确定");
            EditorUtility.RevealInFinder(reportPath);
        }
    }

    // Entry point for: Unity.exe -batchmode -executeMethod OriginalShaderDumper.RecoverOriginalShadersBatch
    public static void RecoverOriginalShadersBatch()
    {
        RecoverOriginalShaders();
    }

    // Keep the old menu path working for existing instructions.
    [MenuItem("Tools/Prism/Dump Original Shaders")]
    public static void DumpOriginalShaders()
    {
        RecoverOriginalShaders();
    }

    private static bool RecoverShaderBundle(ShaderBundleEntry entry, StringBuilder report, out bool gotShaderText)
    {
        gotShaderText = false;
        var sourceBundlePath = Path.Combine(BundleRoot, entry.Hash);
        var archiveBundlePath = Path.Combine(OutputRoot, "Bundles", entry.FileStem + ".bundle");

        report.AppendLine("===== " + entry.FileStem + " =====");
        report.AppendLine("expected asset: " + entry.AssetPath);
        report.AppendLine("hash: " + entry.Hash);
        report.AppendLine("source bundle: " + sourceBundlePath);

        if (!File.Exists(sourceBundlePath))
        {
            report.AppendLine("ERROR: missing bundle file");
            return false;
        }

        try
        {
            File.Copy(sourceBundlePath, archiveBundlePath, true);
            report.AppendLine("bundle backup: " + archiveBundlePath);
        }
        catch (Exception ex)
        {
            report.AppendLine("bundle backup failed: " + ex.Message);
        }

        AssetBundle bundle = null;
        try
        {
            bundle = AssetBundle.LoadFromFile(sourceBundlePath);
            if (bundle == null)
            {
                report.AppendLine("ERROR: AssetBundle.LoadFromFile returned null");
                return false;
            }

            var assetNames = bundle.GetAllAssetNames();
            report.AppendLine("assets (" + assetNames.Length + "):");
            foreach (var assetName in assetNames)
                report.AppendLine("  " + assetName);

            var shaderAssetName = assetNames.FirstOrDefault(x => x.Equals(entry.AssetPath, StringComparison.OrdinalIgnoreCase))
                                  ?? assetNames.FirstOrDefault(x => x.EndsWith(".shader", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(shaderAssetName))
            {
                report.AppendLine("ERROR: no Shader asset in bundle");
                return false;
            }

            var shader = bundle.LoadAsset<Shader>(shaderAssetName);
            if (shader == null)
            {
                report.AppendLine("ERROR: failed to load Shader asset: " + shaderAssetName);
                return false;
            }

            DumpShaderSummary(shader, report);
            DumpShaderData(shader, report);
            var shaderText = TryGetShaderText(shader, report);
            if (!string.IsNullOrWhiteSpace(shaderText) &&
                shaderText.IndexOf("Shader", StringComparison.OrdinalIgnoreCase) >= 0 &&
                shaderText.IndexOf('{') >= 0)
            {
                var textPath = Path.Combine(OutputRoot, "Sources", entry.FileStem + ".shader");
                File.WriteAllText(textPath, shaderText, new UTF8Encoding(true));
                report.AppendLine("ShaderLab source recovered: " + textPath);
                gotShaderText = true;
            }
            else
            {
                report.AppendLine("ShaderLab source: stripped/not exposed by this Unity build");
            }

            return true;
        }
        catch (Exception ex)
        {
            report.AppendLine("ERROR: " + ex);
            return false;
        }
        finally
        {
            if (bundle != null)
                bundle.Unload(true);
        }
    }

    private static void DumpShaderSummary(Shader shader, StringBuilder report)
    {
        report.AppendLine("shader.name: " + shader.name);
        report.AppendLine("isSupported: " + shader.isSupported);
        report.AppendLine("renderQueue: " + shader.renderQueue);
        report.AppendLine("maximumLOD: " + shader.maximumLOD);
        report.AppendLine("passCount: " + shader.passCount);

        for (var i = 0; i < shader.passCount; i++)
            report.AppendLine(string.Format("  pass[{0}]: '{1}'", i, SafeGetPassName(shader, i)));

        using (var materialScope = new TemporaryMaterial(shader))
        {
            var material = materialScope.Material;
            report.AppendLine("tags:");
            foreach (var tag in new[] { "RenderType", "Queue", "RenderPipeline", "DisableBatching", "IgnoreProjector", "ForceNoShadowCasting", "PreviewType" })
            {
                var value = material.GetTag(tag, false, "");
                if (!string.IsNullOrEmpty(value))
                    report.AppendLine("  " + tag + " = " + value);
            }
        }

        DumpKeywords(shader, report);
        report.AppendLine("properties (" + shader.GetPropertyCount() + "):");
        for (var i = 0; i < shader.GetPropertyCount(); i++)
        {
            var name = shader.GetPropertyName(i);
            var description = shader.GetPropertyDescription(i);
            var type = shader.GetPropertyType(i);
            var flags = shader.GetPropertyFlags(i);
            var attributes = SafeGetPropertyAttributes(shader, i);
            report.AppendLine(string.Format("  [{0}] {1} {2} \"{3}\" flags={4} attributes=[{5}]",
                i, type, name, description, flags, string.Join(", ", attributes)));
            DumpDefaultValue(shader, i, type, report);
        }
    }

    private static string[] SafeGetPropertyAttributes(Shader shader, int index)
    {
        try
        {
            return shader.GetPropertyAttributes(index) ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string SafeGetPassName(Shader shader, int passIndex)
    {
        try
        {
            var method = typeof(ShaderUtil).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(x =>
                {
                    if (x.Name != "GetShaderPassName" && x.Name != "GetPassName") return false;
                    var parameters = x.GetParameters();
                    return parameters.Length == 2 && parameters[0].ParameterType == typeof(Shader) &&
                           parameters[1].ParameterType == typeof(int) && x.ReturnType == typeof(string);
                });
            return method != null
                ? Convert.ToString(method.Invoke(null, new object[] { shader, passIndex }))
                : "pass_" + passIndex;
        }
        catch
        {
            return "pass_" + passIndex;
        }
    }

    private static void DumpKeywords(Shader shader, StringBuilder report)
    {
        try
        {
            var keywordSpaceProperty = typeof(Shader).GetProperty("keywordSpace", BindingFlags.Instance | BindingFlags.Public);
            var keywordSpace = keywordSpaceProperty != null ? keywordSpaceProperty.GetValue(shader, null) : null;
            var keywordsProperty = keywordSpace != null
                ? keywordSpace.GetType().GetProperty("keywords", BindingFlags.Instance | BindingFlags.Public)
                : null;
            var keywords = keywordsProperty != null ? keywordsProperty.GetValue(keywordSpace, null) as IEnumerable : null;
            var names = new List<string>();
            if (keywords != null)
            {
                foreach (var keyword in keywords)
                {
                    var nameProperty = keyword.GetType().GetProperty("name", BindingFlags.Instance | BindingFlags.Public);
                    names.Add(nameProperty != null ? Convert.ToString(nameProperty.GetValue(keyword, null)) : keyword.ToString());
                }
            }
            report.AppendLine("localKeywords (" + names.Count + "): " + string.Join(", ", names));
        }
        catch (Exception ex)
        {
            report.AppendLine("localKeywords read failed: " + ex.Message);
        }
    }

    private static void DumpShaderData(Shader shader, StringBuilder report)
    {
        report.AppendLine("ShaderData:");
        try
        {
            var method = typeof(ShaderUtil).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(x => x.Name == "GetShaderData" &&
                                     x.GetParameters().Length == 1 &&
                                     x.GetParameters()[0].ParameterType == typeof(Shader));
            if (method == null)
            {
                report.AppendLine("  ShaderUtil.GetShaderData is unavailable");
                return;
            }

            var data = method.Invoke(null, new object[] { shader });
            if (data == null)
            {
                report.AppendLine("  GetShaderData returned null");
                return;
            }

            DumpSimpleProperties(data, report, "  ");
            DumpIndexedChildren(data, new[] { "SubshaderCount", "SubShaderCount" }, new[] { "GetSubshader", "GetSubShader" }, "subshader", report, "  ");
        }
        catch (TargetInvocationException ex)
        {
            report.AppendLine("  ShaderData read failed: " + (ex.InnerException != null ? ex.InnerException.ToString() : ex.ToString()));
        }
        catch (Exception ex)
        {
            report.AppendLine("  ShaderData read failed: " + ex);
        }
    }

    private static void DumpIndexedChildren(object owner, string[] countNames, string[] getterNames,
        string childLabel, StringBuilder report, string indent)
    {
        var type = owner.GetType();
        var countProperty = countNames.Select(name => type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .FirstOrDefault(x => x != null);
        var getter = getterNames.Select(name => type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(int) }, null))
            .FirstOrDefault(x => x != null);
        if (countProperty == null || getter == null)
            return;

        var count = Convert.ToInt32(countProperty.GetValue(owner, null), CultureInfo.InvariantCulture);
        report.AppendLine(indent + childLabel + "Count: " + count);
        for (var i = 0; i < count; i++)
        {
            object child;
            try
            {
                child = getter.Invoke(owner, new object[] { i });
            }
            catch (Exception ex)
            {
                report.AppendLine(indent + "  " + childLabel + "[" + i + "] failed: " + ex.Message);
                continue;
            }

            report.AppendLine(indent + "  " + childLabel + "[" + i + "] " + (child != null ? child.GetType().FullName : "null"));
            if (child == null) continue;
            DumpSimpleProperties(child, report, indent + "    ");
            DumpIndexedChildren(child, new[] { "PassCount" }, new[] { "GetPass" }, "pass", report, indent + "    ");
        }
    }

    private static void DumpSimpleProperties(object value, StringBuilder report, string indent)
    {
        foreach (var property in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0)
                continue;
            // Compiled AssetBundles do not contain the editor's source snippets.
            // Asking Unity 6 for this property emits a native error for every pass.
            // Also skip heavy/unsupported reflection surfaces that previously aborted
            // the dump after MaskedRigid (NormalTexture* / FakeShadow missing from report).
            if (property.Name == "SourceCode" ||
                property.Name == "SourceShader" ||
                property.Name == "ActiveSubshader" ||
                property.Name == "SerializedSubshader" ||
                property.Name == "SerializedSubshaders")
            {
                if (property.Name == "SourceCode")
                    report.AppendLine(indent + "SourceCode: <stripped from player bundle>");
                else
                    report.AppendLine(indent + property.Name + ": <skipped reflection>");
                continue;
            }
            try
            {
                var propertyValue = property.GetValue(value, null);
                if (propertyValue == null)
                {
                    report.AppendLine(indent + property.Name + ": null");
                }
                else if (IsSimple(property.PropertyType))
                {
                    report.AppendLine(indent + property.Name + ": " + Convert.ToString(propertyValue, CultureInfo.InvariantCulture));
                }
                else if (propertyValue is IEnumerable enumerable && !(propertyValue is string))
                {
                    var items = new List<string>();
                    foreach (var item in enumerable)
                    {
                        if (items.Count >= 128)
                        {
                            items.Add("...");
                            break;
                        }
                        items.Add(item != null ? item.ToString() : "null");
                    }
                    report.AppendLine(indent + property.Name + ": [" + string.Join(", ", items) + "]");
                }
                else
                {
                    report.AppendLine(indent + property.Name + ": " + propertyValue);
                }
            }
            catch (Exception ex)
            {
                report.AppendLine(indent + property.Name + ": <read failed: " + ex.Message + ">");
            }
        }
    }

    private static bool IsSimple(Type type)
    {
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) ||
               type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4) ||
               type == typeof(Color) || type == typeof(Rect) || type == typeof(Bounds);
    }

    private static string TryGetShaderText(Shader shader, StringBuilder report)
    {
        var candidates = typeof(ShaderUtil).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.ReturnType == typeof(string))
            .Where(method => method.Name.IndexOf("ShaderText", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             method.Name.IndexOf("ShaderSource", StringComparison.OrdinalIgnoreCase) >= 0)
            .Where(method =>
            {
                var parameters = method.GetParameters();
                return parameters.Length == 1 && parameters[0].ParameterType == typeof(Shader);
            })
            .ToArray();

        foreach (var method in candidates)
        {
            try
            {
                var text = method.Invoke(null, new object[] { shader }) as string;
                report.AppendLine("source API: ShaderUtil." + method.Name + " -> " + (text != null ? text.Length : 0) + " chars");
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            catch (Exception ex)
            {
                report.AppendLine("source API " + method.Name + " failed: " + ex.Message);
            }
        }
        return null;
    }

    private static void DumpDefaultValue(Shader shader, int index, ShaderPropertyType type, StringBuilder report)
    {
        try
        {
            switch (type)
            {
                case ShaderPropertyType.Color:
                case ShaderPropertyType.Vector:
                    report.AppendLine("      default=" + shader.GetPropertyDefaultVectorValue(index));
                    break;
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range:
                    report.AppendLine("      default=" + shader.GetPropertyDefaultFloatValue(index).ToString("R", CultureInfo.InvariantCulture));
                    if (type == ShaderPropertyType.Range)
                        report.AppendLine("      range=" + shader.GetPropertyRangeLimits(index));
                    break;
                case ShaderPropertyType.Texture:
                    report.AppendLine("      textureDimension=" + shader.GetPropertyTextureDimension(index) +
                                      " default='" + shader.GetPropertyTextureDefaultName(index) + "'");
                    break;
            }
        }
        catch (Exception ex)
        {
            report.AppendLine("      default read failed: " + ex.Message);
        }
    }

    private sealed class TemporaryMaterial : IDisposable
    {
        public readonly Material Material;

        public TemporaryMaterial(Shader shader)
        {
            Material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        public void Dispose()
        {
            if (Material != null)
                UnityEngine.Object.DestroyImmediate(Material);
        }
    }
}
