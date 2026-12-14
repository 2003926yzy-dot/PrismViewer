using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

// Ordinary (not zoom variant) SOS camera track from the game's local cache.
internal sealed class PrismSosOpeningMotion
{
    internal const string Clip = "019_FuySOS";
    internal const string ClipBundle = "QMBZICCZPBSFEOK47R2ASUXF64";
    internal const string CacheId = "6RJV3HWJ5BJVNWF5IJK3BLKN5U";
    const string Sha256 = "7ed5a5d14a12c320ecb0bb754de9442152ef603edfefa6f8bc527a65335fd324";
    internal const int FrameRate = 60;
    const int NextCut = 280;
    internal const double LastTime = (NextCut - 1) / (double)FrameRate;
    internal const double CutTime = NextCut / (double)FrameRate;
    internal const double PreviewEndTime = 7905d / FrameRate;

    [Serializable] sealed class CameraFile { public Cut[] cameraWorkData; public Move[] customCameraMoveData; }
    [Serializable] sealed class Cut
    {
        public int frameRate, startFrame, stopFrame;
        public int[] objectList, clippingList;
        public string cameraType, shootingType, moveID;
        public float moveSpeed, moveTrace, moveTransition;
        public bool flip, useStartTargetData;
        public Vector3 offsetRotate, targetBasePoint, targetNormalized;
        public Ease easing;
    }
    [Serializable] sealed class Ease { public EaseKey[] m_Curve; public int m_PostInfinity; }
    [Serializable] sealed class EaseKey { public float time, value, inSlope, outSlope; public int weightedMode; }
    [Serializable] sealed class Move { public string moveID; public Vector3[] cameraPos, tiltPanRoll; public float[] zoom; }

    internal readonly struct Sample
    {
        internal readonly Vector3 Position;
        internal readonly Quaternion Rotation;
        internal readonly float FieldOfView;
        internal Sample(Vector3 position, Quaternion rotation, float fieldOfView)
        { Position = position; Rotation = rotation; FieldOfView = fieldOfView; }
    }

    readonly Move _move;
    readonly AnimationCurve _easing;
    readonly float _moveSpeed;
    readonly Vector3[] _forward, _up;
    static readonly Quaternion DroneBasis = Quaternion.AngleAxis(180f, Vector3.up);

    PrismSosOpeningMotion(Move move, AnimationCurve easing, float moveSpeed)
    {
        _move = move;
        _easing = easing;
        _moveSpeed = moveSpeed;
        var count = move.tiltPanRoll.Length;
        _forward = new Vector3[count];
        _up = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var rotation = Quaternion.Euler(move.tiltPanRoll[i]);
            _forward[i] = rotation * Vector3.forward;
            _up[i] = rotation * Vector3.up;
        }
    }

    internal static PrismSosOpeningMotion Read(string cacheRoot, string gameRoot)
    {
        var json = ReadCameraFile(cacheRoot, gameRoot);
        return ReadOpening(json);
    }

    static CameraFile ReadCameraFile(string cacheRoot, string gameRoot)
    {
        return JsonUtility.FromJson<CameraFile>(ReadVerifiedSource(cacheRoot, gameRoot, CacheId,
            Sha256, 103726, 487955, "《SOS》普通运镜"));
    }

    internal static Sample ReadHomeShot(string cacheRoot, string gameRoot, PrismHomeMvCatalog.Scene scene)
    {
        var label = scene.Key + " 运镜";
        var file = JsonUtility.FromJson<CameraFile>(ReadVerifiedSource(cacheRoot, gameRoot, scene.CameraFile,
            scene.Camera.Sha256, scene.Camera.PackedBytes, scene.Camera.DecodedBytes, label));
        var cuts = file?.cameraWorkData;
        if (cuts?.Length != 2 || cuts[0] is not { cameraType: "Drone", startFrame: 0, frameRate: FrameRate,
                objectList: { Length: 0 }, flip: false, useStartTargetData: false } cut ||
            cut.offsetRotate != Vector3.zero || cuts[1] == null || cuts[1].startFrame < scene.EndFrame)
            throw new InvalidDataException(label + "的镜头类型与场景不符");

        // The menu's exit camera starts at or after the animation ends.
        // Read the clip named by the in-scene cut, even when it isn't first in the array.
        Move move = null;
        foreach (var item in file.customCameraMoveData ?? Array.Empty<Move>())
            if (item != null && item.moveID == cut.moveID)
            {
                if (move != null) throw new InvalidDataException(label + "有重复的待机机位");
                move = item;
            }
        if (move?.cameraPos is not { Length: > 0 } points || move.tiltPanRoll?.Length != points.Length ||
            move.zoom?.Length != points.Length || !(move.zoom[0] > 0f && move.zoom[0] < 180f))
            throw new InvalidDataException(label + "缺少待机机位");
        for (var i = 1; i < points.Length; ++i)
            if ((points[i] - points[0]).sqrMagnitude > 1e-10f ||
                (move.tiltPanRoll[i] - move.tiltPanRoll[0]).sqrMagnitude > 1e-8f || move.zoom[i] != move.zoom[0])
                throw new InvalidDataException(label + "的待机机位包含未接入的运动");
        return new Sample(DroneBasis * move.cameraPos[0], DroneBasis * Quaternion.Euler(move.tiltPanRoll[0]), move.zoom[0]);
    }

    internal static string ReadVerifiedSource(string cacheRoot, string gameRoot, string id,
        string hash, int inputLength, int outputLength, string label)
    {
        var path = Path.Combine(cacheRoot, id.Substring(0, 2), id);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length != inputLength)
            throw new InvalidDataException("缺少已核实的" + label + "文件（" + id + "）");
        var raw = File.ReadAllBytes(path);
        using (var sha = SHA256.Create())
            if (!string.Equals(BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(label + "文件校验失败");
        return Decode(raw, gameRoot, outputLength);
    }

    static PrismSosOpeningMotion ReadOpening(CameraFile json)
    {
        var cuts = json?.cameraWorkData;
        if (cuts == null || cuts.Length < 2 || cuts[0] == null || cuts[1] == null)
            throw new InvalidDataException("《SOS》开场切镜数据不完整");
        var first = cuts[0];
        if (first.frameRate != FrameRate || first.startFrame != 0 || first.stopFrame != 0 ||
            cuts[1].frameRate != FrameRate || cuts[1].startFrame != NextCut ||
            first.objectList == null || first.objectList.Length != 0 || first.cameraType != "Drone" ||
            first.shootingType != "Stage" || first.moveID != "cam00001" ||
            first.moveSpeed != 1f || first.moveTrace != 0f || first.moveTransition != 0f ||
            first.flip || first.useStartTargetData || first.offsetRotate != Vector3.zero)
            throw new InvalidDataException("《SOS》开场镜头不符合已验证的独立舞台机位类型");
        Move move = null;
        foreach (var item in json.customCameraMoveData ?? Array.Empty<Move>())
            if (item != null && item.moveID == first.moveID)
            {
                if (move != null) throw new InvalidDataException("《SOS》开场轨迹重复");
                move = item;
            }
        if (move?.cameraPos?.Length != 36 || move.tiltPanRoll?.Length != 36 || move.zoom?.Length != 36)
            throw new InvalidDataException("《SOS》开场轨迹不完整");
        var points = first.easing?.m_Curve;
        if (points == null || points.Length != 36 || points[0]?.time != 0 || points[points.Length - 1]?.time != 1)
            throw new InvalidDataException("《SOS》开场缓动曲线不完整");
        var keys = new Keyframe[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (p == null || p.weightedMode != 0 || (i > 0 && p.time <= keys[i - 1].time))
                throw new InvalidDataException("《SOS》开场缓动曲线类型不匹配");
            keys[i] = new Keyframe(p.time, p.value, p.inSlope, p.outSlope);
        }
        return new PrismSosOpeningMotion(move, new AnimationCurve(keys), first.moveSpeed);
    }

    internal sealed class Sequence
    {
        static readonly HumanBodyBones[] TargetBones =
            { HumanBodyBones.Head, HumanBodyBones.Neck, HumanBodyBones.Hips, HumanBodyBones.LeftHand, HumanBodyBones.RightHand };

        readonly Shot[] _shots;
        readonly Transform _model;
        readonly Transform[] _bones = new Transform[TargetBones.Length];
        readonly Vector3[] _previousPositions = new Vector3[TargetBones.Length];
        readonly double _duration;
        Vector3 _anchor;
        double _previousTime = -1;
        int _index = -1;

        sealed class Shot
        {
            internal Cut Data;
            internal PrismSosOpeningMotion Motion;
            internal Vector3 PivotOffset;
            internal int BoneIndex;
            internal double End;
            internal Vector3[] FollowSamples;
        }

        internal Sequence(string cacheRoot, string gameRoot, Animator animator)
            : this(ReadCameraFile(cacheRoot, gameRoot), animator, PreviewEndTime, 57, true) { }

        internal Sequence(string cacheRoot, string gameRoot, Animator animator, PrismLiveCatalog.Row live)
            : this(JsonUtility.FromJson<CameraFile>(ReadVerifiedSource(cacheRoot, gameRoot, live.cameraFile,
                live.cameraSha256, live.cameraSize, live.cameraDecodedSize, live.Label + " 普通运镜")),
                animator, live.Duration, live.cuts, false) { }

        Sequence(CameraFile file, Animator animator, double duration, int cutCount, bool sos)
        {
            if (animator == null || !animator.isHuman)
                throw new InvalidDataException("Live 运镜需要人形角色骨架");
            _model = animator.transform;
            _duration = duration;
            var opening = sos ? ReadOpening(file) : null;
            if (file?.cameraWorkData?.Length != cutCount || cutCount < 1 || file.cameraWorkData[0]?.startFrame != 0 ||
                file.customCameraMoveData == null || sos && file.customCameraMoveData.Length != 57)
                throw new InvalidDataException("Live 普通运镜切点或轨迹不完整");
            var moves = new Dictionary<string, Move>(StringComparer.Ordinal);
            foreach (var move in file.customCameraMoveData)
                if (move == null || string.IsNullOrEmpty(move.moveID) || !moves.TryAdd(move.moveID, move))
                    throw new InvalidDataException("Live 运镜轨迹缺失或重名");
            var retained = file.cameraWorkData.Length;
            if (!sos)
                while (retained > 1 && file.cameraWorkData[retained - 1]?.startFrame / (double)FrameRate >= duration) --retained;
            _shots = new Shot[retained];
            for (var i = 0; i < _shots.Length; i++)
            {
                var cut = file.cameraWorkData[i];
                if (cut == null || cut.frameRate != FrameRate && (sos || cut.frameRate != 0) ||
                    cut.stopFrame != 0 || cut.cameraType != "Drone" ||
                    !float.IsFinite(cut.moveSpeed) || cut.moveSpeed <= 0 || sos && cut.moveSpeed != 1 ||
                    cut.flip || cut.moveTransition != 0 ||
                    (cut.useStartTargetData ? sos : cut.targetBasePoint != Vector3.zero || cut.targetNormalized != Vector3.zero) ||
                    (i != 0 && cut.startFrame <= _shots[i - 1].Data.startFrame) || cut.startFrame / (double)FrameRate >= duration ||
                    cut.objectList == null || !moves.TryGetValue(cut.moveID, out var move) ||
                    move.cameraPos == null || move.cameraPos.Length < 1 || move.tiltPanRoll?.Length != move.cameraPos.Length ||
                    move.zoom?.Length != move.cameraPos.Length)
                    throw new InvalidDataException("Live 镜头包含未支持的源数据：" + cut?.moveID);

                var hasPerformer = cut.objectList.Length == 1 && cut.objectList[0] == 1 && cut.shootingType != "Stage";
                if (cut.objectList.Length > 1 || cut.objectList.Length == 1 && cut.objectList[0] != 1 ||
                    cut.clippingList == null || cut.clippingList.Length > 1 ||
                    cut.clippingList.Length == 1 && cut.clippingList[0] != 1 ||
                    cut.clippingList.Length == 0 && (hasPerformer || sos) ||
                    cut.useStartTargetData && (!hasPerformer || cut.moveTrace != -1) ||
                    (hasPerformer ? cut.moveTrace is not (-1f or 0f or 2f) : cut.moveTrace is not (-1f or 0f)))
                    throw new InvalidDataException("Live 镜头的目标或跟拍模式无效：" + cut.moveID);
                // Native shooting table (0x4841D90) and MV range / 2 (0x4840D80).
                (HumanBodyBones? Bone, Vector3 Offset) target = cut.shootingType switch
                {
                    "Stage" => (null, Vector3.zero),
                    "FaceUp" => (HumanBodyBones.Head, new Vector3(0, .1f, .05f)),
                    "BustUp" => (HumanBodyBones.Neck, new Vector3(0, .1f, .075f)),
                    "UpperUp" => (HumanBodyBones.Neck, new Vector3(0, 0, .15f)),
                    "LowerUp" => (HumanBodyBones.Hips, new Vector3(0, -.3f, .2f)),
                    "FullBody" => (HumanBodyBones.Hips, new Vector3(0, 0, .4f)),
                    "LeftHand" => (HumanBodyBones.LeftHand, Vector3.zero),
                    "RightHand" => (HumanBodyBones.RightHand, Vector3.zero),
                    _ => throw new InvalidDataException("Live 不支持的镜头目标：" + cut.shootingType)
                };
                var boneIndex = hasPerformer ? Array.IndexOf(TargetBones, target.Bone.Value) : -1;
                if (boneIndex >= 0 && _bones[boneIndex] == null &&
                    (_bones[boneIndex] = animator.GetBoneTransform(TargetBones[boneIndex])) == null)
                    throw new InvalidDataException("Live 运镜缺少角色骨骼：" + target.Bone);
                var points = cut.easing?.m_Curve;
                var lastPoint = points?.Length > 0 ? points[^1] : null;
                if (points == null || points.Length < 2 || points[0]?.time != 0 || lastPoint == null ||
                    !float.IsFinite(lastPoint.time) || lastPoint.time <= 0 || lastPoint.time > 1 ||
                    lastPoint.time < 1 && (sos || cut.easing.m_PostInfinity != 2))
                    throw new InvalidDataException("Live 镜头缓动范围无效：" + cut.moveID);
                var keys = new Keyframe[points.Length];
                for (var k = 0; k < keys.Length; k++)
                {
                    var key = points[k];
                    if (key == null || key.weightedMode != 0 || k > 0 && key.time <= keys[k - 1].time)
                        throw new InvalidDataException("Live 镜头缓动键无效：" + cut.moveID);
                    keys[k] = new Keyframe(key.time, key.value, key.inSlope, key.outSlope);
                }
                var easing = new AnimationCurve(keys) { postWrapMode = WrapMode.ClampForever };
                var end = i + 1 < cutCount ? file.cameraWorkData[i + 1].startFrame / (double)FrameRate : _duration;
                if (end <= cut.startFrame / (double)FrameRate)
                    throw new InvalidDataException("Live 运镜切点顺序无效：" + cut.moveID);
                _shots[i] = new Shot { BoneIndex = boneIndex, End = end, Data = cut, PivotOffset = target.Offset,
                    Motion = i == 0 && sos ? opening : new PrismSosOpeningMotion(move, easing, cut.moveSpeed) };
            }
        }

        internal int Index => _index;
        internal Sequence ForkForExport() => new(this);

        Sequence(Sequence source)
        {
            _shots = source._shots;
            _model = source._model;
            _duration = source._duration;
            Array.Copy(source._bones, _bones, _bones.Length);
        }

        internal int Count => _shots.Length;
        internal double CutStart(int index) => _shots[index].Data.startFrame / (double)FrameRate;
        internal bool PerformerVisible(double time) => _shots[FindCut(time)].Data.clippingList.Length != 0;

        internal IEnumerator PrepareFollowSamples(AnimationPlayer player, int owner)
        {
            const int batchSize = 32;
            const float frameDelta = 1f / FrameRate;
            foreach (var shot in _shots)
            {
                if (shot.BoneIndex < 0 || shot.Data.moveTrace != 0f) continue;
                var startFrame = shot.Data.startFrame;
                var lastFrame = (int)Math.Round(Math.Min(_duration, shot.End) * FrameRate);
                var samples = new Vector3[lastFrame - startFrame + 1];
                var velocity = Vector3.zero;
                var position = Vector3.zero;
                void Capture(int frame)
                {
                    var center = _bones[shot.BoneIndex].position + shot.PivotOffset;
                    if (frame == startFrame) position = center;
                    else
                    {
                        // The authored trace-zero integrator, sampled at the
                        // source frame rate so scrubbing gives the same pose.
                        velocity += (center - position) / frameDelta * .025f;
                        position += velocity * frameDelta;
                        velocity *= .5f;
                    }
                    samples[frame - startFrame] = position;
                }
                for (var first = startFrame; first <= lastFrame; first += batchSize)
                {
                    player.SampleBoundedPreviewFrames(owner, first, Math.Min(batchSize, lastFrame - first + 1), Capture);
                    if (first + batchSize <= lastFrame) yield return null;
                }
                shot.FollowSamples = samples;
            }
        }

        internal int FindCut(double time)
        {
            var lo = 0;
            var hi = _shots.Length;
            while (hi - lo > 1)
            {
                var mid = (lo + hi) / 2;
                if (CutStart(mid) <= time) lo = mid;
                else hi = mid;
            }
            return lo;
        }

        // Called with the body sampled at this shot's start, even on a jump
        // into the middle of the shot. Do not anchor to the scrub destination.
        internal void CaptureSeekAnchor(int index)
        {
            var shot = _shots[index];
            _anchor = Anchor(shot, 1f);
            _index = index;
            _previousTime = -1d;
        }

        internal Sample Evaluate(double time)
        {
            if (_model == null || time < 0 || time < _previousTime || time > _duration)
                throw new InvalidOperationException("Live 角色运镜时钟或骨骼已失效");
            var index = Math.Max(_index, 0);
            while (index + 1 < _shots.Length && time >= _shots[index + 1].Data.startFrame / (double)FrameRate) index++;
            var shot = _shots[index];
            var start = shot.Data.startFrame / (double)FrameRate;
            if (index != _index)
            {
                // Interpolate the live pose across the authored cut time instead
                // of letting window frame rate shift the selected target pose.
                var weight = _previousTime >= 0 && time > _previousTime ?
                    Mathf.Clamp01((float)((start - _previousTime) / (time - _previousTime))) : 1f;
                _anchor = Anchor(shot, weight);
                _index = index;
            }
            _previousTime = time;
            for (var i = 0; i < _bones.Length; i++)
                if (_bones[i] != null) _previousPositions[i] = _bones[i].position;
            var offset = time - start;
            var anchor = _anchor;
            if (shot.BoneIndex >= 0)
            {
                if (shot.Data.moveTrace == 2f) anchor = Anchor(shot, 1f);
                else if (shot.FollowSamples is { } samples)
                {
                    var frame = Math.Clamp(offset * FrameRate, 0d, samples.Length - 1);
                    var first = (int)frame;
                    anchor = Vector3.Lerp(samples[first], samples[Math.Min(first + 1, samples.Length - 1)], (float)(frame - first));
                }
            }
            return shot.Motion.EvaluatePhase((float)(offset / (shot.End - start)), anchor, shot.Data.offsetRotate);
        }

        Vector3 Anchor(Shot shot, float weight)
        {
            if (shot.BoneIndex < 0) return Vector3.zero;
            // Authored start targets store the base in stage coordinates and
            // the displacement in units of the performer's height scale.
            if (shot.Data.useStartTargetData)
                return shot.Data.targetBasePoint + _model.localScale.x * shot.Data.targetNormalized + shot.PivotOffset;
            return Vector3.Lerp(_previousPositions[shot.BoneIndex], _bones[shot.BoneIndex].position, weight) + shot.PivotOffset;
        }
    }

    internal Sample Evaluate(double time)
    {
        if (time < 0 || time >= CutTime)
            throw new ArgumentOutOfRangeException(nameof(time), "人物跟拍尚未接入");
        return EvaluatePhase((float)(time / CutTime), Vector3.zero, Vector3.zero);
    }

    Sample EvaluatePhase(float timeRate, Vector3 anchor, Vector3 offsetRotate)
    {
        var progress = Mathf.Clamp01(timeRate);
        if (_moveSpeed != 1f)
            progress = Mathf.Pow(progress, _moveSpeed);
        var phase = Mathf.Clamp01(_easing.Evaluate(progress));
        var basis = DroneBasis * Quaternion.Euler(offsetRotate);
        var position = anchor + basis * SampleVector(_move.cameraPos, phase);
        var rotation = basis * Quaternion.LookRotation(SampleVector(_forward, phase), SampleVector(_up, phase));
        return new Sample(position, rotation, SampleScalar(_move.zoom, phase));
    }

    static float Cubic(float u, float p0, float p1, float p2, float p3)
    {
        var v = 1f - u;
        return p0 * (v * v * v) + p1 * (3f * v * v * u) + p2 * (3f * v * u * u) + p3 * (u * u * u);
    }

    // Game BurstDirectCall._bezierInterpolate: scalar tangents use the mean
    // adjacent slope; vector tangents use normalized adjacent directions
    // and re-time the segment by adjacent lengths before evaluating it.
    static float SampleScalar(float[] values, float phase)
    {
        if (values.Length == 1) return values[0];
        var p = phase * (values.Length - 1);
        var i = Mathf.Min((int)p, values.Length - 2);
        var a = values[i];
        var b = values[i + 1];
        var delta = b - a;
        var previous = i == 0 ? delta : a - values[i - 1];
        var next = i + 2 == values.Length ? delta : values[i + 2] - b;
        return Cubic(p - i, a, a + (previous + delta) / 6f, b - (next + delta) / 6f, b);
    }

    static Vector3 SampleVector(Vector3[] values, float phase)
    {
        if (values.Length == 1) return values[0];
        var p = phase * (values.Length - 1);
        var i = Mathf.Min((int)p, values.Length - 2);
        var a = values[i];
        var b = values[i + 1];
        var delta = b - a;
        var previous = i == 0 ? delta : a - values[i - 1];
        var next = i + 2 == values.Length ? delta : values[i + 2] - b;
        var length = delta.magnitude;
        var before = previous.magnitude;
        var after = next.magnitude;
        var left = length + before > 0 ? 2f * before / (length + before) : 1f;
        var right = length + after > 0 ? 2f * after / (length + after) : 1f;
        var u = Cubic(p - i, 0f, left / 3f, 1f - right / 3f, 1f);
        var tangent = delta.normalized;
        var p1 = a + (previous.normalized + tangent).normalized * (length / 3f);
        var p2 = b - (next.normalized + tangent).normalized * (length / 3f);
        return new Vector3(
            Cubic(u, a.x, p1.x, p2.x, b.x), Cubic(u, a.y, p1.y, p2.y, b.y), Cubic(u, a.z, p1.z, p2.z, b.z));
    }

    // Reuse the game's shipped LZ4 frame decoder. It reads our owned input
    // and output buffers only; no game process, hooks or cache writes.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Create();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetInput(IntPtr context, IntPtr input, ulong size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate ulong GetSize(IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate ulong Decompress(IntPtr context, IntPtr target, ulong size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Destroy(IntPtr context);

    static T Entry<T>(IntPtr module, string suffix) where T : Delegate
    {
        var pointer = GetProcAddress(module, "lz4frameutil_decompressor_" + suffix);
        if (pointer == IntPtr.Zero) throw new InvalidDataException("游戏 LZ4 解码器接口不匹配：" + suffix);
        return Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    static string Decode(byte[] raw, string gameRoot, int outputLength)
    {
        if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
            throw new PlatformNotSupportedException("《SOS》原始运镜解码仅支持 Windows");
        var installRoot = string.IsNullOrWhiteSpace(gameRoot) ? PrismGameResourcePaths.DefaultGameInstallRoot : gameRoot;
        var dll = Path.GetFullPath(Path.Combine(installRoot, "imasscprism_Data", "Plugins", "x86_64", "libember.dll"));
        const uint safeSearch = 0x00000100 | 0x00000800; // DLL load directory and System32
        var module = LoadLibraryEx(dll, IntPtr.Zero, safeSearch);
        if (module == IntPtr.Zero) throw new IOException("无法加载游戏 LZ4 解码器：" + dll);
        try
        {
            var destroy = Entry<Destroy>(module, "destroy");
            var context = Entry<Create>(module, "create")();
            if (context == IntPtr.Zero) throw new IOException("无法初始化游戏 LZ4 解码器");
            var input = default(GCHandle);
            var output = default(GCHandle);
            try
            {
                input = GCHandle.Alloc(raw, GCHandleType.Pinned);
                if (Entry<SetInput>(module, "set_input")(context, input.AddrOfPinnedObject(), (ulong)raw.Length) != 1)
                    throw new InvalidDataException("无法读取《SOS》LZ4 帧");
                var length = Entry<GetSize>(module, "get_decompress_size")(context);
                if (length != (ulong)outputLength) throw new InvalidDataException("《SOS》源数据解压长度异常");
                var bytes = new byte[(int)length];
                output = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                if (Entry<Decompress>(module, "decompress")(context, output.AddrOfPinnedObject(), length) != length)
                    throw new InvalidDataException("《SOS》运镜解压失败");
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            finally
            {
                try { destroy(context); }
                finally { if (output.IsAllocated) output.Free(); if (input.IsAllocated) input.Free(); }
            }
        }
        finally { FreeLibrary(module); }
    }
}
