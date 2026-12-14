using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MagicaCloth2;
using PRISM.Module.CustomMagicaCloth;
using UnityEditor;
using UnityEngine;

// Offline fixtures for the confirmed native controller writes, not an assertion
// that the complete Magica/Sway simulation is identical to the game.
public static class PrismGamePhysicsParameterRegression
{
    sealed class Receiver : IAffectedByBodyParam
    {
        public MagicaClothEnums.BodyParamType BodyParamType { get; set; }
        public float MinBodyParamValue { get; set; }
        public float MaxBodyParamValue { get; set; }
        public int Calls;
        public float Result;
        public void ApplyBodyParam(float t) { Calls++; Result = t; }
    }

    static void Equal(float actual, float expected, string name)
    {
        if (float.IsNaN(actual) || Mathf.Abs(actual - expected) > .000002f)
            throw new InvalidOperationException($"{name}: {actual:R} != {expected:R}");
    }

    static void Set(object target, string name, object value) => target.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(target, value);

    public static void Validate()
    {
        var cases = 0;
        foreach (var axis in new[] { MagicaClothEnums.BodyParamType.Height, MagicaClothEnums.BodyParamType.Bust, MagicaClothEnums.BodyParamType.Head })
        foreach (var range in new[] { (.8f, 1.2f), (1.2f, .8f), (1f, 1f) })
        foreach (var value in new[] { .5f, .8f, .9f, 1f, 1.1f, 1.2f, 1.5f })
        {
            var target = new Receiver { BodyParamType = axis, MinBodyParamValue = range.Item1, MaxBodyParamValue = range.Item2 };
            // Deliberately different other axes detect dispatch to the wrong one.
            AffectedByBodyParamExtensions.ApplyBodyParam(target,
                axis == MagicaClothEnums.BodyParamType.Height ? value : .37f,
                axis == MagicaClothEnums.BodyParamType.Bust ? value : .43f,
                axis == MagicaClothEnums.BodyParamType.Head ? value : .53f);
            var expected = range.Item1 == range.Item2 ? 0f
                : Math.Max(0f, Math.Min(1f, (value - range.Item1) / (range.Item2 - range.Item1)));
            Equal(target.Result, expected, "native range normalization");
            if (target.Calls != 1) throw new InvalidOperationException("Expected one normalized receiver call.");
            cases++;
        }
        var none = new Receiver { BodyParamType = MagicaClothEnums.BodyParamType.None };
        AffectedByBodyParamExtensions.ApplyBodyParam(none, 1f, 1f, 1f);
        if (none.Calls != 0) throw new InvalidOperationException("None receiver must not be applied.");
        Equal(new BodyParamFloatProperty { IsEnable = false, MinValue = .2f, MaxValue = .8f }.GetValue(.9f), .2f, "disabled property minimum");
        Equal(new BodyParamFloatProperty { IsEnable = true, MinValue = .2f, MaxValue = .8f }.GetValue(2f), .8f, "enabled property clamp");
        var raw = PrismCharacterBodyParams.ForMagica(new PrismCharacterBodyParams.BodyParams(1.1f, .6f, .95f, true));
        Equal(raw.Height, 1.1f, "unclamped master height");

        var host = new GameObject("__GamePhysicsParameterRegression");
        host.SetActive(false); // Never schedule a Magica build from synthetic data.
        try
        {
            var cloth = host.AddComponent<MagicaCloth>();
            cloth.DisableAutoBuild();
            var controller = host.AddComponent<MagicaClothController>();
            Set(controller, "magicaCloth", cloth);
            controller.BodyParamType = MagicaClothEnums.BodyParamType.Bust;
            controller.MinBodyParamValue = .2f;
            controller.MaxBodyParamValue = 1f;
            Set(controller, "springPower", new BodyParamFloatProperty { IsEnable = true, MinValue = .02f, MaxValue = .18f });
            Set(controller, "limitDistance", new BodyParamFloatProperty { IsEnable = true, MinValue = .04f, MaxValue = .2f });
            Set(controller, "inertia", new BodyParamFloatProperty { IsEnable = true, MinValue = .1f, MaxValue = .9f });
            Set(controller, "radius", new BodyParamFloatProperty { IsEnable = true, MinValue = .005f, MaxValue = .025f });
            var data = cloth.SerializeData;
            data.animationPoseRatio = .73f;
            cloth.animationPoseRatioProperty = .73f;
            data.radius.useCurve = true;
            var curve = data.radius.curve;
            var curveKeys = curve.keys;
            data.springConstraint.useSpring = false;
            MagicaClothRuntimeActivator.ApplyControllerBodyParam(controller,
                new PrismCharacterBodyParams.BodyParams(1.1f, .4f, .95f, true));
            CheckController(controller, .25f);
            Equal(data.animationPoseRatio, .73f, "spring must not write animationPoseRatio");
            Equal(cloth.animationPoseRatioProperty, .73f, "spring must not write animation wrapper");
            if (data.springConstraint.useSpring || !data.radius.useCurve || data.radius.curve != curve || !curve.keys.SequenceEqual(curveKeys))
                throw new InvalidOperationException("Controller overwrote authored enable flags/curve data.");

            var group = host.AddComponent<MagicaClothGroup>();
            Set(group, "clothControllers", new List<MagicaClothController> { controller });
            group.ApplyBodyParam(1.1f, .8f, .95f);
            CheckController(controller, .75f);
            var colliderObject = new GameObject("BodyRangeCollider");
            colliderObject.transform.SetParent(host.transform, false);
            var sphere = colliderObject.AddComponent<MagicaBodyParamSphereColliderController>();
            sphere.BodyParamType = MagicaClothEnums.BodyParamType.Height;
            sphere.MinBodyParamValue = .8f;
            sphere.MaxBodyParamValue = 1.2f;
            // Sphere's inherited protected center is applied through the public property.
            typeof(AMagicaBodyParamColliderController).GetField("center", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(sphere, new BodyParamVector3Property { IsEnable = true, MinValue = Vector3.zero, MaxValue = Vector3.one });
            Set(sphere, "radius", new BodyParamFloatProperty { IsEnable = true, MinValue = .1f, MaxValue = .3f });
            sphere.Category = "Head";
            group.AddCollider(sphere);
            group.ApplyBodyParam(1.1f, .8f, .95f);
            Equal(sphere.Collider.center.x, .75f, "collider receiver normalization");
            Equal(sphere.GetSphereCollider().GetSize().x, .25f, "collider radius normalization");

            foreach (var property in new[] { controller.SpringPower, controller.LimitDistance, controller.Inertia, controller.Radius })
                property.IsEnable = false;
            controller.ApplyBodyParam(0f);
            Equal(data.springConstraint.springPower, .14f, "disabled spring preserves authored data");
            Equal(data.springConstraint.limitDistance, .16f, "disabled distance preserves authored data");
            Equal(data.inertiaConstraint.worldInertia, .7f, "disabled inertia preserves authored data");
            Equal(data.radius.value, .02f, "disabled radius preserves authored data");

            cloth.enabled = true;
            controller.IsSupportedAdditiveAnimation = false;
            controller.OnSetAdditiveAnimation(true);
            if (!cloth.enabled) throw new InvalidOperationException("Unsupported additive transition disabled cloth.");
            controller.IsSupportedAdditiveAnimation = true;
            controller.OnSetAdditiveAnimation(true);
            if (cloth.enabled) throw new InvalidOperationException("Supported additive transition left cloth enabled.");
            controller.OnSetAdditiveAnimation(false);
            if (!cloth.enabled) throw new InvalidOperationException("Leaving additive animation did not restore cloth.");

            var scene = new GameObject("AuthoredSceneWind"); scene.transform.SetParent(host.transform,false);
            var wind = scene.AddComponent<MagicaWindZone>(); wind.enabled=true;
            var animator=scene.AddComponent<Animator>(); animator.enabled=true;
            var offObject=new GameObject("DisabledAuthoredWind"); offObject.transform.SetParent(scene.transform,false);
            var offWind=offObject.AddComponent<MagicaWindZone>(); offWind.enabled=false;
            var loader=host.AddComponent<CharacterLoader>();
            typeof(CharacterLoader).GetMethod("DisableSceneRuntimeControllers",BindingFlags.NonPublic|BindingFlags.Instance)
                .Invoke(loader, new object[] { scene, false });
            if(!wind.enabled || offWind.enabled || animator.enabled)
                throw new InvalidOperationException("Scene cleanup changed authored wind state or enabled a foreign controller.");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
        Debug.Log($"[GamePhysicsParameters] PASS nativeNormalizationCases={cases} controllerWrites=True colliderRanges=True disabledPreserved=True rawHeight=True additiveTransitions=True sceneWindPreserved=True");
    }

    static void CheckController(MagicaClothController controller, float t)
    {
        var data = controller.SerializeData;
        Equal(data.springConstraint.springPower, controller.SpringPower.GetValue(t), "native springPower destination");
        Equal(data.springConstraint.limitDistance, controller.LimitDistance.GetValue(t), "native limitDistance destination");
        Equal(data.inertiaConstraint.worldInertia, controller.Inertia.GetValue(t), "native worldInertia destination");
        Equal(data.inertiaConstraint.localInertia, controller.Inertia.GetValue(t), "native localInertia destination");
        Equal(data.radius.value, controller.Radius.GetValue(t), "native radius destination");
    }

    public static void ValidateModel(GameObject model)
    {
        var body = MagicaClothRuntimeActivator.ResolveBodyParams();
        var checkedControllers = 0;
        var activeProperties = 0;
        foreach (var controller in model.GetComponentsInChildren<MagicaClothController>(true))
        {
            if (!controller.TryGetInterpolation(body.Height, body.Bust, body.Head, out var t) || controller.SerializeData == null)
                continue;
            var data = controller.SerializeData;
            if (controller.SpringPower is { IsEnable: true })
            { Equal(data.springConstraint.springPower, controller.SpringPower.GetValue(t), controller.name + " spring"); activeProperties++; }
            if (controller.LimitDistance is { IsEnable: true })
            { Equal(data.springConstraint.limitDistance, controller.LimitDistance.GetValue(t), controller.name + " distance"); activeProperties++; }
            if (controller.Inertia is { IsEnable: true })
            {
                Equal(data.inertiaConstraint.worldInertia, controller.Inertia.GetValue(t), controller.name + " world inertia");
                Equal(data.inertiaConstraint.localInertia, controller.Inertia.GetValue(t), controller.name + " local inertia");
                activeProperties++;
            }
            if (controller.Radius is { IsEnable: true })
            { Equal(data.radius.value, controller.Radius.GetValue(t), controller.name + " radius"); activeProperties++; }
            checkedControllers++;
            Debug.Log($"[GamePhysicsParameters] controller={controller.name} type={controller.BodyParamType} range={controller.MinBodyParamValue:R}..{controller.MaxBodyParamValue:R} t={t:R} spring={data.springConstraint.springPower:R} limit={data.springConstraint.limitDistance:R} radius={data.radius.value:R}");
        }
        if (checkedControllers == 0) throw new InvalidOperationException("No authored body-parameter receivers checked.");
        Debug.Log($"[GamePhysicsParameters] MODEL PASS receivers={checkedControllers} activeProperties={activeProperties} master={body}");
    }
}
