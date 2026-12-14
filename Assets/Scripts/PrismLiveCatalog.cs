using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

internal static class PrismLiveCatalog
{
    internal const string FileName = "prism_live_catalog.json";
    internal const string SosKey = "019_fuysos";

    [Serializable]
    internal sealed class LipSource
    {
        public string bundle, address, name;
        public int frameRate, offsetFrame, frameCount;

        internal PRISM.LipSyncTable Load()
        {
            if (string.IsNullOrEmpty(bundle) || string.IsNullOrEmpty(address) || string.IsNullOrEmpty(name) || frameCount <= 0)
                throw new InvalidDataException("Live 缺少已核实的口型绑定");
            var loaded = BundleManager.Instance.LoadWithDeps(bundle);
            var table = loaded?.LoadAsset<PRISM.LipSyncTable>(address);
            if (table == null || table.name != name || table.frameRate != frameRate ||
                table.offsetFrame != offsetFrame || table.datas?.Length != frameCount)
                throw new InvalidDataException("原版口型表与索引不匹配：" + address);
            return table;
        }
    }

    [Serializable]
    internal sealed class AudioSource
    {
        public string root, file, sha256, cue;
        public int size, subsong, sampleRate, samples;
        internal double Duration => samples / (double)sampleRate;
    }

    [Serializable]
    internal sealed class Row
    {
        public string key, bundle, state, cameraFile, cameraSha256, bodyClip, bodyBundle;
        public int performers, cuts, cameraSize, cameraDecodedSize, endFrame;
        public LipSource lip;
        public AudioSource audio;
        internal bool IsSos => state == "sos";
        internal bool IsSolo => state == "solo";
        internal double Duration => IsSos ? PrismSosOpeningMotion.PreviewEndTime :
            endFrame / (double)PrismSosOpeningMotion.FrameRate;
        internal string Label => IsSos ? "019 · SOS" : key;
        internal string Availability => state switch
        {
            "sos" or "solo" => "原版口型 · 歌曲音轨",
            "cast" => $"待接入 · {performers} 个演出位",
            "motion" => "待接入 · 角色动作未核实",
            "stage" => "待接入 · 舞台或台屏未核实",
            "camera-mode" => "待接入 · 运镜类型尚未支持",
            "camera-missing" => "未找到本地运镜资源",
            _ => "源资源绑定不唯一"
        };
    }

    [Serializable] sealed class Catalog { public Row[] rows; }
    static Row[] _rows;

    internal static IReadOnlyList<Row> Rows => _rows ??= Read();
    internal static Row Find(string key) => Rows.FirstOrDefault(row => row.key == key);
    internal static Row Sos => Find(SosKey) ?? throw new InvalidDataException("Live 索引缺少《SOS》");

    static Row[] Read()
    {
        var path = Path.Combine(Application.streamingAssetsPath, "PrismData", FileName);
        var catalog = JsonUtility.FromJson<Catalog>(File.ReadAllText(path));
        if (catalog?.rows == null || catalog.rows.Length == 0 ||
            catalog.rows.Any(row => row == null || string.IsNullOrEmpty(row.key) ||
                (row.IsSos || row.IsSolo) && (row.lip == null || row.audio == null)) ||
            catalog.rows.Select(row => row.key).Distinct(StringComparer.Ordinal).Count() != catalog.rows.Length)
            throw new InvalidDataException("Live 曲目索引不完整或有重复项目");
        return catalog.rows;
    }
}
