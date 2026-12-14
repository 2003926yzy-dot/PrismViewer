using System;
using System.Reflection;
using UnityEngine;

public static class PrismCostumeFacePaintRegression
{
    public static void Validate()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var host = new GameObject("__CostumePaintContract");
        try
        {
            var loader = host.AddComponent<CharacterLoader>();
            var body = new GameObject("Body"); body.transform.SetParent(host.transform, false);
            typeof(CharacterLoader).GetField("_bodyInstance", flags).SetValue(loader, body);
            var paint = new GameObject("M_FaceOp_02_penki_20"); paint.transform.SetParent(body.transform, false);
            var visible = NewRenderer(paint, "cheek", true);
            var disabled = NewRenderer(paint, "authoredDisabled", false);
            var blush = NewRenderer(body, "cheek", true);
            var eye = NewRenderer(body, "eyesclera_L", true);
            var capture = typeof(CharacterLoader).GetMethod("CaptureCostumeFacePaintVisibility", flags);
            capture.Invoke(loader, new object[] { body });
            if (!loader.HasCostumeFacePaint) throw new Exception("Verified costume paint not recognized.");
            loader.CostumeFacePaintVisible = false;
            if (visible.enabled || disabled.enabled || !loader.IsCostumeFacePaintSuppressed(visible) ||
                loader.IsCostumeFacePaintSuppressed(blush) || !blush.enabled || !eye.enabled)
                throw new Exception("Paint suppression affected unrelated face surfaces or force draw.");
            loader.BodyVisible = true;
            if (visible.enabled || disabled.enabled) throw new Exception("Body visibility reset paint override.");
            loader.CostumeFacePaintVisible = true;
            if (!visible.enabled || disabled.enabled || loader.IsCostumeFacePaintSuppressed(visible) ||
                !loader.IsCostumeFacePaintSuppressed(disabled))
                throw new Exception("Restoring paint lost its authored renderer state.");
            capture.Invoke(loader, new object[] { null });
            if (loader.HasCostumeFacePaint || loader.IsCostumeFacePaintSuppressed(visible))
                throw new Exception("Outgoing costume paint references survived replacement.");
            var head = new GameObject("FacialHead").transform; head.SetParent(host.transform, false);
            var follower = paint.GetComponent<PrismFaceOptionFollower>(); follower.Configure(head);
            for (var i=0;i<8;i++)
            {
                body.transform.SetPositionAndRotation(new Vector3(i*.1f,i*.2f,-i*.1f),Quaternion.Euler(i*7,i*13,i*3));
                head.SetPositionAndRotation(new Vector3(-i*.2f,i*.3f,i*.1f),Quaternion.Euler(i*17,i*11,i*5));
                head.localScale=Vector3.one*(1+i*.01f); follower.ApplyNow();
                if(Vector3.Distance(paint.transform.position,head.position)>1e-5f || Quaternion.Angle(paint.transform.rotation,head.rotation)>.1f || Vector3.Distance(paint.transform.lossyScale,head.lossyScale)>1e-5f || paint.transform.parent!=body.transform)
                    throw new Exception("Paint failed to follow facial pose/scale or lost body ownership.");
            }
            follower.Configure(null);
            if(follower.enabled) throw new Exception("Paint kept following a destroyed/replaced head.");
            Debug.Log("[CostumeFacePaintValidation] PASS exactGroup=True optional=True authoredState=True blushUntouched=True forceDrawRespected=True reset=True");
            Debug.Log("[CostumeFacePaintValidation] PASS faceLocalCoordinates=True animatedHead=True scale=True retainedBodyOwnership=True headReplacement=True");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
    }

    static Renderer NewRenderer(GameObject parent, string name, bool enabled)
    {
        var go = new GameObject(name); go.transform.SetParent(parent.transform, false);
        var renderer = go.AddComponent<MeshRenderer>(); renderer.enabled = enabled; return renderer;
    }
}
