using System;
using UnityEditor;
using UnityEngine;

public static class PrismAngelRingRegression
{
    public static void VerifyAndBuild()
    {
        try
        {
            Run();
            PrismMainLightRegression.VerifyAndBuild();
        }
        catch (Exception ex) { Debug.LogError("[AngelRingRegression] FAIL " + ex); EditorApplication.Exit(1); }
    }

    public static void Run()
    {
        // Match player startup: registry owns original shader bundles before
        // character dependencies are loaded (duplicate CABs cannot be reloaded).
        RecoveredPrismOriginalShaders.Preload();
        var managerObject = new GameObject("AngelRingBundleTest");
        var basisObject = new GameObject("AngelRingMathTest");
        try
        {
            var manager = managerObject.AddComponent<BundleManager>();
            var bundle = manager.LoadWithDeps("22H5Z4F6ZRBQTGSDR7DI5NBXLY");
            if (bundle == null) throw new Exception("Authored hair bundle unavailable");
            PRISM.AngelRingController controller = null;
            foreach (var prefab in bundle.LoadAllAssets<GameObject>())
            {
                var candidate = prefab.GetComponentInChildren<PRISM.AngelRingController>(true);
                if (candidate != null) { controller = candidate; break; }
            }
            if (controller == null || controller.baseObject == null) throw new Exception("Serialized ring controller/baseObject was not restored");
            if (controller.baseObject.name != "hair_boneGp" ||
                !Mathf.Approximately(controller.SphereRadius,.14f) ||
                !Mathf.Approximately(controller.TiltTopRate,.3f) || controller.Left ||
                Vector3.Distance(controller.Offset,new Vector3(-.125f,-.01f,0)) > 1e-6f)
                throw new Exception("Authored fields differ from binary source evidence");
            var basis = basisObject.transform;
            // Identity base: baseLeft maps onto up. For camera-to-head forward,
            // left=false yaw=-90deg and alignment rotates left to up.
            var m = RecoveredPrismAngelRing.CalculateMatrix(Vector3.forward,basis,.3f,false);
            Check(m.MultiplyVector(Vector3.left), Vector3.up, "alignment");
            Check(m.MultiplyVector(Vector3.forward), Vector3.left, "yaw sign");
            var opposite = RecoveredPrismAngelRing.CalculateMatrix(Vector3.back,basis,.3f,false);
            Check(opposite.MultiplyVector(Vector3.forward),Vector3.right,"camera orbit");
            basis.position = new Vector3(1,2,3);
            basis.rotation = Quaternion.Euler(0,0,90);
            basis.localScale = new Vector3(2,3,4);
            Check(RecoveredPrismAngelRing.CalculateCenter(basis,new Vector3(.1f,.2f,.3f)),new Vector3(.4f,2.2f,4.2f),"world center");
            if (Mathf.Abs(RecoveredPrismAngelRing.CalculateRadius(.14f,basis)-.28f)>1e-6f) throw new Exception("Radius did not use lossy X scale");
            var tilted = RecoveredPrismAngelRing.CalculateMatrix(Vector3.forward,basis,.3f,false);
            var untilted = RecoveredPrismAngelRing.CalculateMatrix(Vector3.forward,basis,0,false);
            if ((tilted.MultiplyVector(Vector3.up)-untilted.MultiplyVector(Vector3.up)).sqrMagnitude < .01f)
                throw new Exception("Tilt did not respond to head rotation");
            Debug.Log("[AngelRingRegression] PASS actual prefab fields/base reference; center/radius/camera yaw/head tilt");
        }
        finally { UnityEngine.Object.DestroyImmediate(basisObject); UnityEngine.Object.DestroyImmediate(managerObject); }
    }

    private static void Check(Vector3 actual,Vector3 expected,string name)
    {
        if(Vector3.Distance(actual,expected) > 1e-5f) throw new Exception(name+" actual="+actual+" expected="+expected);
    }
}
