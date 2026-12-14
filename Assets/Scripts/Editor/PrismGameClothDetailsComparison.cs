using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using UnityEngine;

// Diagnostic comparisons of captured values; does not retune the fixture.
public static class PrismGameClothDetailsComparison
{
    [Serializable] public class Parameter { public string key; public float value; public bool isBoolean; }
    [Serializable] public class ColliderParameters { public int direction,symmetryMode; public bool reverseDirection,radiusSeparation,alignedOnCenter; }
    [Serializable] public class Collider { public string name,path,type; public Vector3 center,size,scale; public ColliderParameters @params; }
    [Serializable] public class Detail { public string type,name,path; public Parameter[] parameters; public Collider[] colliders; }
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;

    static double Value(object data,string key)
    {
        object current=data;
        foreach(var part in key.Split('.'))
        {
            if(part.StartsWith("$curve",StringComparison.Ordinal))
            {
                var c=(CurveSerializeData)current;
                current=c.curve.Evaluate(int.Parse(part.Substring(6),CultureInfo.InvariantCulture)/15f);
                continue;
            }
            var field=current?.GetType().GetField(part,Fields);
            if(field==null) throw new MissingFieldException(current?.GetType().FullName,key);
            current=field.GetValue(current);
        }
        return current is bool b ? b ? 1 : 0 : Convert.ToDouble(current,CultureInfo.InvariantCulture);
    }
    public static void Log(GameObject root,string file)
    {
        var details=File.ReadLines(file).Select(JsonUtility.FromJson<Detail>).Where(d=>d.type=="cloth-details").ToArray();
        var cloths=root.GetComponentsInChildren<MagicaCloth>(true).Where(c=>c.IsValid()).ToArray();
        var total=0; var unequal=0; var missing=0; var colliderLinks=0; var colliderShapes=0; var colliderScales=0;
        foreach(var d in details)
        {
            var c=cloths.Single(x=>x.name==d.name);
            foreach(var p in d.parameters)
            {
                double value;
                try { value=Value(c.SerializeData,p.key); }
                catch(MissingFieldException) { missing++; Debug.Log($"[GameClothDetails] MISSING cloth={d.name} key={p.key}"); continue; }
                total++;
                if(Math.Abs(value-p.value)>.00001)
                { unequal++; Debug.Log($"[GameClothDetails] PARAM cloth={d.name} key={p.key} viewer={value:R} game={p.value:R}"); }
            }
            var local=c.SerializeData.colliderCollisionConstraint.colliderList.Where(x=>x!=null).ToArray();
            if(local.Length!=d.colliders.Length) Debug.Log($"[GameClothDetails] COLLIDER COUNT cloth={d.name} viewer={local.Length} game={d.colliders.Length}");
            foreach(var e in d.colliders)
            {
                var candidates=local.Where(x=>x.name==e.name).ToArray();
                if(candidates.Length!=1) { Debug.Log($"[GameClothDetails] COLLIDER BINDING cloth={d.name} name={e.name} matches={candidates.Length}"); continue; }
                var v=candidates[0]; colliderLinks++;
                var size=(Vector3)typeof(ColliderComponent).GetField("size",Fields).GetValue(v);
                var centerError=Vector3.Distance(v.center,e.center); var sizeError=Vector3.Distance(size,e.size);
                var scaleError=Vector3.Distance(v.transform.lossyScale,e.scale);
                if(centerError>.00001 || sizeError>.00001)
                {
                    colliderShapes++;
                    Debug.Log($"[GameClothDetails] COLLIDER SHAPE cloth={d.name} name={e.name} centerError={centerError:R} sizeError={sizeError:R} viewerSize={size:R} gameSize={e.size:R}");
                }
                if(scaleError>.00001)
                {
                    colliderScales++;
                    Debug.Log($"[GameClothDetails] COLLIDER SCALE cloth={d.name} name={e.name} viewer={v.transform.lossyScale:R} game={e.scale:R}");
                    if(d.name=="HAIR_Side" && (e.name=="Head_Collider" || e.name=="LeftHand_Collider"))
                    {
                        var chain="";
                        for(var t=v.transform;t!=null && t!=root.transform;t=t.parent)
                            chain=t.name+"["+t.localScale.ToString("R")+"]/"+chain;
                        Debug.Log($"[GameClothDetails] COLLIDER PATH name={e.name} viewer={chain} game={e.path}");
                    }
                }
                if(v is MagicaCapsuleCollider cap && (cap.direction!=(MagicaCapsuleCollider.Direction)e.@params.direction ||
                    cap.reverseDirection!=e.@params.reverseDirection || cap.radiusSeparation!=e.@params.radiusSeparation || cap.alignedOnCenter!=e.@params.alignedOnCenter))
                    Debug.Log($"[GameClothDetails] COLLIDER FLAGS cloth={d.name} name={e.name}");
            }
        }
        Debug.Log($"[GameClothDetails] SUMMARY teams={details.Length} parameters={total} unequal={unequal} missing={missing} colliderLinks={colliderLinks} shapeMismatches={colliderShapes} scaleMismatches={colliderScales} noRetuning=True");
    }
}
