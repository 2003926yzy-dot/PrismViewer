using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

public static class PrismSpringCacheRegression
{
    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    sealed class State
    {
        public readonly List<(object owner,FieldInfo field,object value)> fields=new();
        public readonly List<(Transform t,Vector3 position,Quaternion rotation,Vector3 scale)> transforms=new();
        public State(SimpleSpringBonePhysics spring)
        {
            foreach(var name in new[]{"segments","collisionProxies"})
                foreach(var item in (IEnumerable)typeof(SimpleSpringBonePhysics).GetField(name,Fields).GetValue(spring))
                    Add(item,field=>field.IsNotSerialized&&!field.Name.StartsWith("step")&&field.Name!="collisionDecisions");
            foreach(var sway in spring.GetComponentsInChildren<PRISM.SwayString>(true))
                if(sway.RestoredPoints!=null)foreach(var point in sway.RestoredPoints)Add(point,field=>true);
            foreach(var t in spring.GetComponentsInChildren<Transform>(true))transforms.Add((t,t.localPosition,t.localRotation,t.localScale));
        }
        void Add(object item,Func<FieldInfo,bool> accept)
        {
            if(item==null)return;
            foreach(var field in item.GetType().GetFields(Fields))
                if(!field.IsInitOnly&&!field.IsLiteral&&accept(field))fields.Add((item,field,field.GetValue(item)));
        }
        public void Restore()
        {
            foreach(var pair in fields)pair.field.SetValue(pair.owner,pair.value);
            foreach(var pose in transforms){pose.t.localPosition=pose.position;pose.t.localRotation=pose.rotation;pose.t.localScale=pose.scale;}
        }
        public void Compare(State actual,ref float positionError,ref float rotationError)
        {
            if(fields.Count!=actual.fields.Count)throw new Exception("Spring cache state count changed");
            for(var i=0;i<fields.Count;i++)
            {
                var a=fields[i];var b=actual.fields[i];
                if(a.value is Vector3 va&&b.value is Vector3 vb)positionError=Mathf.Max(positionError,Vector3.Distance(va,vb));
                else if(a.value is Quaternion qa&&b.value is Quaternion qb)rotationError=Mathf.Max(rotationError,QuaternionError(qa,qb));
                else if(a.value is float fa&&b.value is float fb)
                {if(Mathf.Abs(fa-fb)>1e-6f)throw new Exception("Spring cache changed "+a.field.Name);}
                else if(!Equals(a.value,b.value))throw new Exception("Spring cache changed "+a.field.Name);
            }
            for(var i=0;i<transforms.Count;i++)
            {
                var a=transforms[i];var b=actual.transforms[i];
                positionError=Mathf.Max(positionError,Vector3.Distance(a.position,b.position),Vector3.Distance(a.scale,b.scale));
                rotationError=Mathf.Max(rotationError,QuaternionError(a.rotation,b.rotation));
            }
            if(positionError>1e-6f||rotationError>1e-6f)throw new Exception($"Spring cache changed trajectory: {positionError}/{rotationError}");
        }
        static float QuaternionError(Quaternion a,Quaternion b)
        {
            var av=new Vector4(a.x,a.y,a.z,a.w);var bv=new Vector4(b.x,b.y,b.z,b.w);
            return Mathf.Min((av-bv).magnitude,(av+bv).magnitude);
        }
    }
    public static void Validate(SimpleSpringBonePhysics spring)
    {
        var original=new State(spring);float positionError=0,rotationError=0;double uncachedMs=0,cachedMs=0;
        var hips=spring.GetComponentsInChildren<Transform>(true).First(t=>t.name=="Hips");
        var hipsPosition=hips.localPosition;var hipsRotation=hips.localRotation;
        var scale=spring.transform.localScale;
        try
        {
            for(var i=0;i<64;i++)
            {
                hips.localPosition=hipsPosition+new Vector3(Mathf.Sin(i*.2f)*.01f,0,Mathf.Cos(i*.2f)*.01f);
                hips.localRotation=hipsRotation*Quaternion.Euler(Mathf.Sin(i*.15f)*10,Mathf.Sin(i*.21f)*15,0);
                spring.transform.localScale=Vector3.Scale(scale,new Vector3(1+Mathf.Sin(i*.1f)*.02f,1,1+Mathf.Cos(i*.1f)*.02f));
                var before=new State(spring);var dt=new[]{1f/120,1f/60,.04f,.05f}[i%4];
                // Restore both branches, not only B: native Transform setters
                // normalize quaternions, so otherwise A and B start with
                // slightly different rounded input matrices.
                before.Restore();
                spring.DisableCollisionCacheForRegression=true;
                var watch=System.Diagnostics.Stopwatch.StartNew();spring.SimulateStep(dt);uncachedMs+=watch.Elapsed.TotalMilliseconds;
                var reference=new State(spring);before.Restore();
                spring.DisableCollisionCacheForRegression=false;
                watch.Restart();spring.SimulateStep(dt);cachedMs+=watch.Elapsed.TotalMilliseconds;
                reference.Compare(new State(spring),ref positionError,ref rotationError);
            }
            Debug.Log($"[SpringCacheRegression] PASS steps=64 segments={spring.SegmentCount} dt=120/60/25/20Hz animatedPose=True scale=True stateAndPoints=True positionError={positionError:F9} rotationError={rotationError:F9} uncachedMs={uncachedMs:F3} cachedMs={cachedMs:F3}");
        }
        finally {original.Restore();spring.DisableCollisionCacheForRegression=false;}
    }
}
