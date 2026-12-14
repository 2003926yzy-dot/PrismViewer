using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;

public static class PrismOutfitLoadingRegression
{
    static int live, peak, finished;
    static IEnumerator Nested() { yield return null; yield return null; }
    static IEnumerator Job(bool fail = false)
    {
        live++; peak = Math.Max(peak, live);
        try
        {
            yield return Nested();
            if (fail) throw new InvalidOperationException("expected regression failure");
            finished++;
        }
        finally { live--; }
    }

    public static void Validate()
    {
        ValidateBoneSnapshot();
        live = peak = finished = 0;
        using (var batch = new PrismCoroutineBatch(Enumerable.Range(0, 6).Select(_ => Job())))
        {
            var run = batch.Run(); var steps = 0;
            while (run.MoveNext()) if (++steps > 30) throw new Exception("Part batch stalled.");
            if (peak > 2 || peak < 2 || live != 0 || finished != 6 || batch.Completed != 6 || batch.Error != null)
                throw new Exception("Part batch lost work or exceeded its concurrency bound.");
        }
        live = peak = finished = 0;
        using (var batch = new PrismCoroutineBatch(new[] { Job(), Job(), Job() }))
        {
            var run = batch.Run(); run.MoveNext(); batch.Dispose();
            if (live != 0 || run.MoveNext() || finished != 0) throw new Exception("Cancelled prefetch continued work.");
        }
        live = peak = finished = 0;
        using (var batch = new PrismCoroutineBatch(new[] { Job(true), Job(), Job() }))
        {
            var run = batch.Run(); while (run.MoveNext()) { }
            if (batch.Error == null || live != 0) throw new Exception("Failed batch did not release its workers.");
        }

        var model = new GameObject("__FrameBudgetRegression");
        try
        {
            for (var i = 0; i < 3000; i++) new GameObject("Rigid_" + i).transform.SetParent(model.transform, false);
            var reconstructYields = DriveWithFrameGaps(PrismRuntimeReconstructor.ReconstructAsync(model, false));
            var spring = model.AddComponent<SimpleSpringBonePhysics>();
            var springYields = DriveWithFrameGaps(spring.RebuildAsync());
            if (spring.SegmentCount != 0) throw new Exception("Frame budget test invented dynamic bones.");
            var host = new GameObject("__LoadingSuspendRegression");
            try
            {
                var loader = host.AddComponent<CharacterLoader>();
                typeof(CharacterLoader).GetField("_modelRoot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(loader, model);
                var wasEnabled = spring.enabled;
                loader.SuspendSpringPhysicsRefresh(); loader.SuspendSpringPhysicsRefresh();
                if (!spring.PartLoadingSuspended) throw new Exception("Loading did not pause old fallback work.");
                loader.ResumeSpringPhysicsRefresh();
                if (!spring.PartLoadingSuspended) throw new Exception("Nested load resumed physics too early.");
                loader.ResumeSpringPhysicsRefresh();
                if (spring.PartLoadingSuspended || spring.enabled != wasEnabled)
                    throw new Exception("Physics did not resume after the last part load.");
                foreach (var name in new[] { "Body", "Head", "Hair" })
                {
                    var part = new GameObject(name); part.transform.SetParent(model.transform, false);
                    typeof(CharacterLoader).GetField("_" + name.ToLowerInvariant() + "Instance", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(loader, part);
                    if (name == "Body") new GameObject("OldDetachedHairChain").transform.SetParent(part.transform, false);
                }
                loader.PrepareCharacterReplacement();
                if (loader.CurrentHead != null || loader.CurrentHair != null || model.transform.Find("Body") != null || model.transform.childCount != 3000)
                    throw new Exception("Character replacement retained outgoing parts or detached bones.");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
            Debug.Log($"[OutfitLoadingValidation] transforms=3001 frameGapMs=12 reconstructYields={reconstructYields} springYields={springYields} waitExcluded=True");
        }
        finally { UnityEngine.Object.DestroyImmediate(model); }
        Debug.Log("[OutfitLoadingValidation] PASS boundedParallel=True cancel=True failureGuard=True waitExcluded=True physicsResume=True outgoingPartsCleared=True noPlayerLaunched=True");
    }

    static void ValidateBoneSnapshot()
    {
        var host=new GameObject("__LinearBoneSnapshot");
        try
        {
            var skin=host.AddComponent<SkinnedMeshRenderer>();
            var bones=Enumerable.Range(0,512).Select(i=>i%3==0 ? null : host.transform).ToArray();
            skin.bones=bones;
            var method=typeof(CharacterLoader).GetMethod("SnapshotSkinBoneNames",BindingFlags.Static|BindingFlags.NonPublic);
            method.Invoke(null,new object[]{skin}); // Exclude JIT/reflection warmup.
            var before=GC.GetAllocatedBytesForCurrentThread();
            var names=(string[])method.Invoke(null,new object[]{skin});
            var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
            if(names.Length!=bones.Length||names.Where((name,i)=>name!=(bones[i]!=null ? bones[i].name : null)).Any())
                throw new Exception("Linear bone snapshot changed order or null slots");
            if(allocated>256*1024)throw new Exception("Bone snapshot allocated repeated full arrays: "+allocated);
            Debug.Log($"[OutfitLoadingValidation] boneSnapshot PASS bones={bones.Length} allocatedBytes={allocated} linear=True exactNames=True nullSlotsPreserved=True");
        }
        finally {UnityEngine.Object.DestroyImmediate(host);}
    }

    static int DriveWithFrameGaps(IEnumerator routine)
    {
        var yields = 0;
        while (routine.MoveNext())
        {
            if (++yields > 50) throw new Exception("Frame waiting consumed the next frame's work budget.");
            Thread.Sleep(12); // Simulate time spent rendering / waiting, not task work.
        }
        (routine as IDisposable)?.Dispose();
        return yields;
    }
}
