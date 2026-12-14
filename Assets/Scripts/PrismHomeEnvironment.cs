using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Switch = PRISM.SwitchObject;

internal sealed class PrismHomeEnvironment
{
    static readonly int TextureTransform = Shader.PropertyToID("_MainTex_ST");

    internal const int Noon = 2;
    const int Summer = 1;

    internal static readonly (string Label, string Id, string DefaultWeather)[] Hours =
    {
        ("原场景", null, null), ("清晨", "Morning", "ClearSky"), ("白天", "Noon", "ScatteredClouds"),
        ("黄昏", "Dusk", "FewClouds"), ("夜晚", "Night", "Fine")
    };

    internal static readonly (string Label, string Id)[] Seasons =
        { ("春", "Spring"), ("夏", "Summer"), ("秋", "Autumn"), ("冬", "Winter") };

    static readonly Dictionary<string, string> WeatherNames = new()
    {
        ["ClearSky"] = "晴朗", ["Fine"] = "晴朗", ["FewClouds"] = "少云", ["ScatteredClouds"] = "散云",
        ["BrokenClouds"] = "多云", ["Cloudy"] = "多云", ["OvercastClouds"] = "阴天",
        ["Rain"] = "雨", ["HeavyRain"] = "大雨", ["Snow"] = "雪"
    };

    static readonly Dictionary<string, string> DecorationNames = new()
    {
        ["SchoolBag"] = "日常", ["Christmas"] = "圣诞", ["BoysFestival"] = "男孩节", ["NewYear"] = "新年",
        ["ValentinDay"] = "情人节", ["Setubun"] = "节分", ["GirlsFestival"] = "女儿节", ["WhiteDay"] = "白色情人节",
        ["RainySeason"] = "梅雨季", ["Tanabata"] = "七夕", ["WindChimes"] = "风铃", ["MoonViewing"] = "赏月",
        ["Halloween"] = "万圣节", ["Chrysanthemum_ChitoseCandy"] = "菊花与千岁糖", ["Birthday"] = "生日",
        ["CherryBlossoms"] = "樱花", ["Asagao"] = "牵牛花"
    };

    sealed class Surface
    {
        internal readonly Renderer Renderer;
        internal readonly Vector2 Speed, Scale, Offset;

        internal Surface(PRISM.UVScroller source)
        {
            Renderer = source.GetComponent<Renderer>();
            if (!source.Continuous || Renderer == null || Renderer.sharedMaterials.Length != 1 ||
                Renderer.sharedMaterial == null || Renderer.sharedMaterial.mainTexture == null)
                throw new InvalidOperationException("无法读取主界面贴图滚动：" + source.name);
            Speed = source.Speed;
            Scale = Renderer.sharedMaterial.mainTextureScale;
            Offset = Renderer.sharedMaterial.mainTextureOffset;
        }
    }

    readonly Surface[] _surfaces;
    Surface[] _activeSurfaces;
    readonly MaterialPropertyBlock _properties = new();
    readonly (string Label, string Id, GameObject Root)[][] _skies;
    readonly GameObject[,] _trees;
    readonly GameObject _originalSky, _originalTrees, _snowTrees;
    readonly GameObject[] _skyRoots, _treeRoots;

    internal bool HasWeather => _skies != null;
    internal int Hour { get; private set; }
    internal int Weather { get; private set; }
    internal int Season { get; private set; } = Summer;
    internal int Decoration { get; private set; }
    internal (string Label, GameObject Root)[] Decorations { get; }
    internal (string Label, string Id, GameObject Root)[] WeatherOptions => _skies[Hour];
    internal bool IsSnowing => WeatherOptions[Weather].Id == "Snow";

    internal PrismHomeEnvironment(GameObject stage, IEnumerable<PRISM.UVScroller> scrollers)
    {
        _surfaces = scrollers.Select(source => new Surface(source)).ToArray();
        var switches = stage.GetComponentsInChildren<Switch>(true);
        var sky = switches.SingleOrDefault(source => source.name == "Office_Sky_Group");
        if (sky == null) return;

        var window = switches.Single(source => source.name == "Office_Window_Group");
        var decor = switches.Single(source => source.name == "Season_Objects");
        _skyRoots = sky.Entries.Select(entry => entry.objectsRoot).Distinct().ToArray();
        _treeRoots = window.Entries.Select(entry => entry.objectsRoot).Distinct().ToArray();
        _originalSky = _skyRoots.Single(root => root.activeSelf);
        _originalTrees = _treeRoots.Single(root => root.activeSelf);
        _snowTrees = FindEntry(window, Switch.Condition.Season, "Winter", Switch.Condition.Weather, "Snow");
        _skies = new (string, string, GameObject)[Hours.Length][];
        _trees = new GameObject[Hours.Length, Seasons.Length];
        for (int hour = 1; hour < Hours.Length; hour++)
        {
            var (_, time, defaultWeather) = Hours[hour];
            _skies[hour] = sky.Entries.Where(entry => entry.conditions.Length == 2 &&
                    entry.conditions.Any(condition => condition.condition == Switch.Condition.TimeOfDay && condition.value == time))
                .Select(entry => (Id: entry.conditions.Single(condition => condition.condition == Switch.Condition.Weather).value,
                    Root: entry.objectsRoot))
                .OrderBy(choice => choice.Id == defaultWeather ? 0 : 1)
                .GroupBy(choice => choice.Root).Select(group => group.First())
                .Select(choice => (WeatherNames[choice.Id], choice.Id, choice.Root)).ToArray();
            for (int season = 0; season < Seasons.Length; season++)
                _trees[hour, season] = FindEntry(window, Switch.Condition.TimeOfDay, time, Switch.Condition.Season, Seasons[season].Id);
        }
        _skies[0] = _skies[Noon];
        Decorations = decor.Entries.OrderByDescending(entry => entry.objectsRoot.activeSelf)
            .Select(entry => (DecorationNames[entry.conditions.Single(condition => condition.condition == Switch.Condition.CultureEvent).value],
                entry.objectsRoot)).ToArray();
    }

    static GameObject FindEntry(Switch source, Switch.Condition first, string firstValue,
        Switch.Condition second, string secondValue)
    {
        return source.Entries.Single(entry => entry.conditions.Length == 2 &&
            entry.conditions.Any(condition => condition.condition == first && condition.value == firstValue) &&
            entry.conditions.Any(condition => condition.condition == second && condition.value == secondValue)).objectsRoot;
    }

    internal void RefreshActiveSurfaces() =>
        _activeSurfaces = _surfaces.Where(surface => surface.Renderer.enabled && surface.Renderer.gameObject.activeInHierarchy).ToArray();

    internal bool Set(int hour, int weather, int season, int decoration, double time)
    {
        if (!HasWeather || (uint)hour >= _skies.Length || (uint)weather >= _skies[hour].Length ||
            (uint)season >= Seasons.Length || (uint)decoration >= Decorations.Length || hour == 0 && weather != 0)
            return false;

        var sky = _skies[hour][weather];
        var trees = sky.Id == "Snow" ? _snowTrees : hour == 0 && season == Summer ? _originalTrees : _trees[hour == 0 ? Noon : hour, season];
        var selectedSky = hour == 0 ? _originalSky : sky.Root;
        foreach (var root in _skyRoots) root.SetActive(root == selectedSky);
        foreach (var root in _treeRoots) root.SetActive(root == trees);
        foreach (var choice in Decorations) choice.Root.SetActive(choice.Root == Decorations[decoration].Root);
        Hour = hour;
        Weather = weather;
        Season = season;
        Decoration = decoration;
        RefreshActiveSurfaces();
        Evaluate(time);
        return true;
    }

    internal void Evaluate(double time)
    {
        foreach (var surface in _activeSurfaces)
        {
            var offset = surface.Offset + surface.Speed * (float)time;
            surface.Renderer.GetPropertyBlock(_properties);
            _properties.SetVector(TextureTransform, new Vector4(surface.Scale.x, surface.Scale.y, offset.x, offset.y));
            surface.Renderer.SetPropertyBlock(_properties);
        }
    }
}
