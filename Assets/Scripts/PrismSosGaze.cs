using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

internal sealed class PrismSosGaze
{
    // Original EyeController.Target values and its fixed-target angle and distance tables.
    internal enum Target
    {
        Camera = 0,
        CenterMiddle = 7, CenterUp, CenterDown,
        LeftMiddle, LeftUp, LeftDown,
        RightMiddle, RightUp, RightDown,
        BackMiddle, BackUp, BackDown,
        HalfLeftMiddle, HalfLeftUp, HalfLeftDown,
        HalfRightMiddle, HalfRightUp, HalfRightDown,
        Target4 = 36, Target9 = 41
    }

    static readonly float[] Yaw = { 0, -90, 90, 180, -45, 45 };
    static readonly float[] Pitch = { 0, -30, 30 };
    static readonly float[] Distance = { 50, 50, 5 };
    static readonly Vector3 Luminance = new(.299f, .587f, .114f);
    static readonly int IrisUv = Shader.PropertyToID("_IrisUV");

    internal readonly struct Key
    {
        internal readonly int Frame, Duration;
        internal readonly Target LookAt;

        internal Key(PRISM.ExpressionEventIO item)
        {
            if (!Enum.TryParse(item.arg1, out LookAt) || !Enum.IsDefined(typeof(Target), LookAt) ||
                !int.TryParse(item.arg2, NumberStyles.None, CultureInfo.InvariantCulture, out Duration) || Duration <= 0)
                throw new InvalidDataException("《SOS》视线指令无效");
            Frame = item.startFrame;
        }
    }

    sealed class Lookup
    {
        readonly Color[] _pixels;
        readonly int _width, _height;

        internal Lookup(Texture2D texture)
        {
            if (texture == null || !texture.isReadable || texture.width < 2 || texture.height < 2)
                throw new InvalidDataException("原版眼球控制贴图不可读");
            _width = texture.width;
            _height = texture.height;
            _pixels = texture.GetPixels();
        }

        internal Color Sample(Vector2 uv)
        {
            // The game's FastTexture2D interpolates between texel centers
            // at 0 and 1, independently of the texture's GPU filter mode.
            var x = Mathf.Clamp01(uv.x) * (_width - 1);
            var y = Mathf.Clamp01(uv.y) * (_height - 1);
            var ix = Mathf.Min((int)x, _width - 2);
            var iy = Mathf.Min((int)y, _height - 2);
            var row = iy * _width + ix;
            return Color.LerpUnclamped(
                Color.LerpUnclamped(_pixels[row], _pixels[row + 1], x - ix),
                Color.LerpUnclamped(_pixels[row + _width], _pixels[row + _width + 1], x - ix), y - iy);
        }
    }

    sealed class Eye
    {
        readonly Transform _center, _head;
        readonly Material _material;
        readonly Vector4 _rest;
        readonly Lookup _effect, _area;
        readonly float _side, _highlight;

        internal Eye(PRISM.EyeController source, Dictionary<Texture2D, Lookup> lookups)
        {
            _center = source.Eye;
            _head = source.Head;
            _material = source.GetComponent<Renderer>().material;
            if (_center == null || _head == null || _material == null ||
                _material.shader.name != "Prism/EyeBall" || source.paramTex == null ||
                source.paramTex.Length == 0 || source.paramTex[0] == null || source.Area == null)
                throw new InvalidDataException("眼球网格缺少原版视线绑定：" + source.name);
            _rest = _material.GetVector(IrisUv);
            _side = source.left ? 1f : -1f;
            _highlight = source.hightLightTraceRate;
            _effect = GetLookup(source.paramTex[0], lookups);
            _area = GetLookup(source.Area, lookups);
        }

        static Lookup GetLookup(Texture2D texture, Dictionary<Texture2D, Lookup> lookups)
        {
            if (!lookups.TryGetValue(texture, out var lookup))
                lookups.Add(texture, lookup = new Lookup(texture));
            return lookup;
        }

        internal void Apply(Vector3 from, Vector3 to, float amount)
        {
            if (_material == null || _center == null || _head == null) return;
            var direction = Vector3.Lerp((from - _center.position).normalized, (to - _center.position).normalized, amount);
            var local = _head.InverseTransformDirection(direction.normalized);
            var sample = new Vector2(.5f + .5f * _side * local.x, .5f + .5f * local.y);
            var effect = _effect.Sample(sample);
            var area = _area.Sample(sample);
            var limit = Vector3.Dot(new Vector3(area.r, area.g, area.b), Luminance);
            var offset = Vector2.ClampMagnitude(new Vector2(local.x * effect.r, -local.y * effect.g), limit);
            offset.y = Mathf.Min(0f, offset.y);
            _material.SetVector(IrisUv, _rest + new Vector4(offset.x, offset.y, offset.x, offset.y * _highlight));
        }

        internal void Restore()
        {
            if (_material != null) _material.SetVector(IrisUv, _rest);
        }
    }

    readonly Eye[] _eyes;
    readonly Transform _model;
    readonly Vector3 _target4, _target9;

    internal static PrismSosGaze Bind(GameObject head, Transform model, PrismMvStageCamera stage)
    {
        var bindings = head.GetComponentsInChildren<PRISM.EyeController>(true);
        if (bindings.Length == 0)
        {
            // Some native heads (for example Producer) have no separate
            // eyeball mesh or gaze controller in the source prefab.
            foreach (var renderer in head.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                    if (material != null && material.shader.name == "Prism/EyeBall")
                        throw new InvalidDataException("眼球材质缺少原版视线绑定：" + renderer.name);
            return null;
        }
        if (bindings.Length != 2)
            throw new InvalidDataException("找不到一对完整的原版眼球控制器");
        return new PrismSosGaze(bindings, model, stage);
    }

    PrismSosGaze(PRISM.EyeController[] bindings, Transform model, PrismMvStageCamera stage)
    {
        var lookups = new Dictionary<Texture2D, Lookup>();
        _eyes = new[] { new Eye(bindings[0], lookups), new Eye(bindings[1], lookups) };
        _model = model;
        (_target4, _target9) = stage.SosGazeTargets;
    }

    Vector3 Resolve(Target target, Vector3 camera)
    {
        if (target == Target.Camera) return camera;
        if (target == Target.Target4) return _target4;
        if (target == Target.Target9) return _target9;
        var i = (int)target - (int)Target.CenterMiddle;
        var direction = Quaternion.Euler(Pitch[i % 3], Yaw[i / 3], 0f) * Vector3.forward;
        return _model.position + direction * Distance[i % 3];
    }

    internal void Apply((Target from, Target to, float amount) gaze, Vector3 camera)
    {
        var from = Resolve(gaze.from, camera);
        var to = Resolve(gaze.to, camera);
        foreach (var eye in _eyes) eye.Apply(from, to, gaze.amount);
    }

    internal void Restore()
    {
        foreach (var eye in _eyes) eye.Restore();
    }
}
