using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using UnityEditor;
using UnityEngine;

// Editor-only structural evidence, not a claim that matching fields prove
// matching algorithms. Does not start a Player, load a character, or simulate.
public static class PrismPhysicsSolverSchema
{
    [Serializable] public class FieldRow { public string name,type; public bool @static; }
    [Serializable] public class Schema { public string type="solver-schema",name; public FieldRow[] fields; }
    [Serializable] public class Header { public string type="viewer-solver-version",version,unity; }
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly;

    static string Name(Type t) => t.IsGenericType
        ? t.GetGenericTypeDefinition().FullName.Split('`')[0].Replace('+','.')+"<"+string.Join(",",t.GetGenericArguments().Select(Name))+">"
        : t.FullName.Replace('+','.');

    public static void Run()
    {
        try
        {
            var path=Path.GetFullPath(Path.Combine(Application.dataPath,"../reverse_out/physics_solver_viewer_schema_20261121.jsonl"));
            if(File.Exists(path)) throw new IOException("Refusing to overwrite existing solver schema: "+path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var rows=new List<string>{JsonUtility.ToJson(new Header{version=AboutMenu.MagicaClothVersion,unity=Application.unityVersion})};
            var seen=new HashSet<string>();
            void Add(Type t,int depth=0)
            {
                var n=Name(t);
                if(!seen.Add(n)) return;
                if(seen.Count>192) throw new InvalidOperationException("Solver schema exceeded 192 types");
                var fs=t.GetFields(Flags);
                rows.Add(JsonUtility.ToJson(new Schema{name=n,fields=fs.Select(f=>new FieldRow{name=f.Name,type=Name(f.FieldType),@static=f.IsStatic}).ToArray()}));
                if(depth>=4 || t==typeof(ClothProcess)) return;
                foreach(var f in fs.Where(f=>!f.IsStatic))
                {
                    var ft=f.FieldType; var fn=Name(ft);
                    if(fn.StartsWith("MagicaCloth2.ExNativeArray<",StringComparison.Ordinal) ||
                        fn.StartsWith("Unity.Collections.NativeArray<",StringComparison.Ordinal) ||
                        (t.IsValueType && ft.IsValueType && !ft.IsEnum && !fn.StartsWith("System.",StringComparison.Ordinal))) Add(ft,depth+1);
                }
                if(t.IsGenericType && (n.StartsWith("MagicaCloth2.ExNativeArray<",StringComparison.Ordinal) || n.StartsWith("Unity.Collections.NativeArray<",StringComparison.Ordinal)))
                    foreach(var g in t.GetGenericArguments()) Add(g,depth+1);
                foreach(var nested in t.GetNestedTypes(Flags))
                    if(nested.Name=="TeamData" || nested.Name=="CenterData") Add(nested,depth+1);
            }
            foreach(var t in new[]{typeof(MagicaManager),typeof(TimeManager),typeof(TeamManager),typeof(SimulationManager),
                typeof(ColliderManager),typeof(VirtualMeshManager),typeof(ClothProcess),typeof(DataChunk),typeof(InertiaConstraint)}) Add(t);
            File.WriteAllLines(path,rows);
            Debug.Log($"[PhysicsSolverSchema] COMPLETE types={seen.Count} viewerVersion={AboutMenu.MagicaClothVersion} noPlayer=True file={path}");
            EditorApplication.Exit(0);
        }
        catch(Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
    }
}
