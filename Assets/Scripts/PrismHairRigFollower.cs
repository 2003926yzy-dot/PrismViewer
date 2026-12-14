using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Hairstyles own their HAIR rig and its bind axes. A same-named HAIR in a
// costume is not necessarily compatible (09ANCS differs by ~120 degrees).
// Transfer only the driving Head motion, preserving the prefab's rest space.
[DefaultExecutionOrder(9200)]
public sealed class PrismHairRigFollower : MonoBehaviour
{
    Transform[] anchors;
    Matrix4x4[] authoredRestInPart,bodyToAnchor;
    Transform bodyHead;
    HashSet<Transform> bones;
    Dictionary<Transform, Matrix4x4> lightingRestInPart;
    Matrix4x4 partToHead;

    public ISet<Transform> LocalBones => bones;
    public void Capture(IEnumerable<Transform> localHairBones, IEnumerable<Transform> lightingReferences)
    {
        if(anchors!=null) return;
        bones=new HashSet<Transform>(localHairBones);
        anchors=bones.Where(t=>t!=null && !bones.Contains(t.parent)).ToArray();
        authoredRestInPart=anchors.Select(t=>transform.worldToLocalMatrix*t.localToWorldMatrix).ToArray();
        bodyToAnchor=new Matrix4x4[anchors.Length];
        // Lighting can reference the prefab's static bone-group parent while
        // the skinned branches below it follow a different Head transform.
        lightingRestInPart = lightingReferences.Where(t => t != null && t.IsChildOf(transform) && !bones.Contains(t))
            .Distinct().ToDictionary(t => t, t => transform.worldToLocalMatrix * t.localToWorldMatrix);
    }
    public void Configure(Transform head,Matrix4x4? restWorldToHead=null)
    {
        bodyHead=head;
        enabled=head!=null && anchors!=null && anchors.Length>0;
        if(!enabled) return;
        partToHead = (restWorldToHead ?? head.worldToLocalMatrix) * transform.localToWorldMatrix;
        for(int i=0;i<anchors.Length;++i)
            bodyToAnchor[i] = partToHead * authoredRestInPart[i];
        ApplyNow();
    }

    internal bool TryGetLightingFrame(Transform reference, out Matrix4x4 world)
    {
        if (enabled && bodyHead != null && lightingRestInPart.TryGetValue(reference, out var rest))
        {
            world = bodyHead.localToWorldMatrix * partToHead * rest;
            return true;
        }
        world = default;
        return false;
    }

    public void ApplyNow()
    {
        if(!enabled || bodyHead==null || anchors==null) return;
        for(int i=0;i<anchors.Length;++i)
        {
            var anchor=anchors[i]; if(anchor==null) continue;
            var world=bodyHead.localToWorldMatrix*bodyToAnchor[i];
            var local=anchor.parent!=null?anchor.parent.worldToLocalMatrix*world:world;
            anchor.SetLocalPositionAndRotation(local.GetColumn(3),local.rotation);
            anchor.localScale=local.lossyScale;
        }
    }

    internal void AttachExportAnchors(IReadOnlyDictionary<Transform, Transform> clones)
    {
        if (bodyHead == null || anchors == null)
            return;

        // The neutral export has already evaluated the mesh bind poses.
        // Keep those anchor matrices and make Head supply future motion.
        var head = clones[bodyHead];
        foreach (var anchor in anchors)
            if (anchor != null)
                clones[anchor].SetParent(head, worldPositionStays: true);
    }

    void LateUpdate() => ApplyNow();
}
