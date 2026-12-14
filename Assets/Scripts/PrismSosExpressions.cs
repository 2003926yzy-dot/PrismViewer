using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

// The verified SOS track uses duration/strength for eyelids and
// strength/duration for the two independent brow channels.
internal sealed class PrismSosExpressions
{
    internal const string CacheId = "J5DIY2WRXL2PST6QC76ZBK4SJI";
    internal const string ResourceKey = "019_fuysos_exp.json";
    const string Sha256 = "2cea3a31edbaf85e65100c902b7963ce600a6c1070aef1b16a0884d793352aa0";

    readonly struct Change
    {
        internal readonly int Frame, Length;
        internal readonly bool Pulse;
        internal readonly Vector4 From, To;

        internal Change(int frame, int length, bool pulse, Vector4 from, Vector4 to)
        { Frame = frame; Length = length; Pulse = pulse; From = from; To = to; }

        internal Vector4 Sample(double frame)
        {
            var elapsed = (float)(frame - Frame);
            if (!Pulse)
                return Vector4.Lerp(From, To, Length == 0 ? 1f : elapsed / Length);
            if (elapsed >= Length) return Vector4.zero;
            var half = Length * .5f;
            // The native pulse caps a ramp at 0.25 seconds and has a
            // one-frame minimum divisor. Long winks hold across the middle.
            var ramp = Mathf.Max(1f, Mathf.Min(half, 15f));
            var value = From * (1f - Mathf.Clamp01(elapsed / Length)) +
                To * Mathf.Clamp01((half - Mathf.Abs(elapsed - half)) / ramp);
            return new Vector4(Mathf.Clamp01(value.x), Mathf.Clamp01(value.y),
                Mathf.Clamp01(value.z), Mathf.Clamp01(value.w));
        }
    }

    readonly Change[] _eyelids, _brows, _browAdditions;
    readonly PrismSosGaze.Key[] _gaze;
    internal int Count => _eyelids.Length;
    internal int BrowCount => _brows.Length + _browAdditions.Length;

    PrismSosExpressions(List<Change> eyelids, List<Change> brows, List<Change> additions, List<PrismSosGaze.Key> gaze)
    {
        _eyelids = eyelids.ToArray();
        _brows = brows.ToArray();
        _browAdditions = additions.ToArray();
        _gaze = gaze.ToArray();
    }

    internal static PrismSosExpressions Read(string cacheRoot, string gameRoot)
    {
        var raw = PrismSosOpeningMotion.ReadVerifiedSource(cacheRoot, gameRoot, CacheId, Sha256, 2877, 20619, "《SOS》表情");
        var data = JsonUtility.FromJson<PRISM.ExpressionEventData>(raw);
        if (data?.defaultCharacterID != 18 || data.events?.Length != 289)
            throw new InvalidDataException("《SOS》表情列表与原始资源不一致");
        var eyelids = new List<Change>();
        var brows = new List<Change>();
        var additions = new List<Change>();
        var gaze = new List<PrismSosGaze.Key>();
        foreach (var item in data.events)
        {
            if (!Enum.TryParse(item.eventName, out PRISM.ExpressionMoveType kind)) continue;
            if (kind == PRISM.ExpressionMoveType.ChangeTarget)
            {
                var key = new PrismSosGaze.Key(item);
                if (gaze.Count > 0 && gaze[^1].Frame >= key.Frame)
                    throw new InvalidDataException("《SOS》视线指令时间无效");
                gaze.Add(key);
                continue;
            }
            var isEyelid = kind <= PRISM.ExpressionMoveType.EyelidEnd;
            var isBrow = kind >= PRISM.ExpressionMoveType.EyebrowNormal && kind <= PRISM.ExpressionMoveType.EyebrowEnd;
            var isAddition = kind >= PRISM.ExpressionMoveType.EyebrowAddNone && kind <= PRISM.ExpressionMoveType.EyebrowAddEnd;
            if (!isEyelid && !isBrow && !isAddition) continue;

            var changes = isEyelid ? eyelids : isBrow ? brows : additions;
            if ((changes.Count > 0 && changes[^1].Frame >= item.startFrame) ||
                !int.TryParse(isEyelid ? item.arg1 : item.arg2, NumberStyles.None, CultureInfo.InvariantCulture, out var frames) ||
                !int.TryParse(isEyelid ? item.arg2 : item.arg1, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) || percent > 100)
                throw new InvalidDataException("《SOS》表情事件时间或幅度无效");
            var strength = percent == 0 && !isAddition ? 1f : percent * .01f;
            var from = changes.Count > 0 ? changes[^1].Sample(item.startFrame) : Vector4.zero;
            var to = kind switch
            {
                PRISM.ExpressionMoveType.CloseEye or PRISM.ExpressionMoveType.Blink => new Vector4(strength, strength, 0, 0),
                PRISM.ExpressionMoveType.CloseEyeSmile or PRISM.ExpressionMoveType.BlinkSmile => new Vector4(0, 0, strength, strength),
                PRISM.ExpressionMoveType.WinkL => new Vector4(1, 0, 0, 0),
                PRISM.ExpressionMoveType.WinkR => new Vector4(0, 1, 0, 0),
                PRISM.ExpressionMoveType.WinkLSmile => new Vector4(0, 0, 1, 0),
                PRISM.ExpressionMoveType.WinkRSmile => new Vector4(0, 0, 0, 1),
                PRISM.ExpressionMoveType.EyebrowSerious => new Vector4(strength, 0, 0, 0),
                PRISM.ExpressionMoveType.EyebrowSad => new Vector4(0, strength, 0, 0),
                PRISM.ExpressionMoveType.EyebrowUnique => new Vector4(0, 0, strength, 0),
                PRISM.ExpressionMoveType.EyebrowAddUp => new Vector4(strength, 0, 0, 0),
                PRISM.ExpressionMoveType.EyebrowAddDown => new Vector4(0, strength, 0, 0),
                PRISM.ExpressionMoveType.EyebrowUp or PRISM.ExpressionMoveType.EyebrowDown =>
                    throw new InvalidDataException("《SOS》含未验证的基础眉形指令"),
                _ => Vector4.zero,
            };
            var pulse = kind is PRISM.ExpressionMoveType.Blink or PRISM.ExpressionMoveType.BlinkSmile or
                PRISM.ExpressionMoveType.WinkL or PRISM.ExpressionMoveType.WinkR or PRISM.ExpressionMoveType.WinkLSmile or PRISM.ExpressionMoveType.WinkRSmile;
            changes.Add(new Change(item.startFrame, frames, pulse, from, to));
        }
        if (eyelids.Count == 0 || eyelids[0].Frame != 0 || brows.Count == 0 ||
            brows.Count + additions.Count != 41 || brows[0].Frame != 0)
            throw new InvalidDataException("《SOS》眼皮或眉毛事件不完整");
        if (gaze.Count != 71 || gaze[0].Frame != 0)
            throw new InvalidDataException("《SOS》视线指令不完整");
        return new PrismSosExpressions(eyelids, brows, additions, gaze);
    }

    internal Vector4 Evaluate(double seconds) => Evaluate(_eyelids, seconds * 60d);

    internal (Vector3 shape, Vector2 addition) EvaluateBrows(double seconds)
    {
        var frame = seconds * 60d;
        var shape = Evaluate(_brows, frame);
        var addition = Evaluate(_browAdditions, frame);
        return (new Vector3(shape.x, shape.y, shape.z), new Vector2(addition.x, addition.y));
    }

    internal (PrismSosGaze.Target from, PrismSosGaze.Target to, float amount) EvaluateGaze(double seconds)
    {
        var frame = seconds * 60d;
        int lo = 1, hi = _gaze.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_gaze[mid].Frame <= frame) lo = mid + 1;
            else hi = mid;
        }
        var index = lo - 1;
        // Reissued commands for the same target do not jump to the end of
        // an in-progress turn (for example Camera at frames 1521 and 1523).
        while (index > 0 && _gaze[index - 1].LookAt == _gaze[index].LookAt) index--;
        var key = _gaze[index];
        var from = index > 0 ? _gaze[index - 1].LookAt : key.LookAt;
        return (from, key.LookAt, Mathf.Clamp01((float)((frame - key.Frame) / key.Duration)));
    }

    static Vector4 Evaluate(Change[] changes, double frame)
    {
        int lo = 0, hi = changes.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (changes[mid].Frame <= frame) lo = mid + 1;
            else hi = mid;
        }
        return lo == 0 ? Vector4.zero : changes[lo - 1].Sample(frame);
    }
}
