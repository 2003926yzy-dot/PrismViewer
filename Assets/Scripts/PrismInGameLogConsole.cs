using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// In-game log console for Player builds.
/// Toggle: F1 or BackQuote (`). Also opens via ViewerUI "Log" button.
/// </summary>
public sealed class PrismInGameLogConsole : MonoBehaviour
{
    public static PrismInGameLogConsole Instance { get; private set; }
    public static bool IsVisible { get; private set; }

    const int MaxLines = 800;
    static readonly List<string> Lines = new List<string>(MaxLines);
    static readonly object Sync = new object();
    static bool _hooked;
    static int _errorCount;
    static int _warningCount;

    Vector2 _scroll = Vector2.zero;
    bool _autoScroll = true;
    string _filter = "";
    GUIStyle _boxStyle;
    GUIStyle _lineStyle;
    GUIStyle _btnStyle;
    GUIStyle _titleStyle;
    bool _stylesReady;
    bool _pendingScrollBottom;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        EnsureHook();
        if (Instance != null) return;
        var go = new GameObject("__PrismInGameLogConsole");
        DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.AddComponent<PrismInGameLogConsole>();
        AddLine("Log", "In-game log ready. Press F1 or ` to toggle. Button: top-bar Log.");
    }

    public static void EnsureHook()
    {
        if (_hooked) return;
        _hooked = true;
        Application.logMessageReceivedThreaded += OnLogThreaded;
    }

    public static void Toggle()
    {
        if (Instance == null)
            Bootstrap();
        IsVisible = !IsVisible;
        if (IsVisible && Instance != null)
            Instance._pendingScrollBottom = true;
    }

    public static void Show()
    {
        if (Instance == null)
            Bootstrap();
        IsVisible = true;
        if (Instance != null)
            Instance._pendingScrollBottom = true;
    }

    public static void Hide() => IsVisible = false;

    public static int ErrorCount => _errorCount;
    public static int WarningCount => _warningCount;
    public static int LineCount
    {
        get { lock (Sync) return Lines.Count; }
    }

    static void OnLogThreaded(string condition, string stackTrace, LogType type)
    {
        // Keep this lightweight; full stack only when user enables it.
        var prefix = type switch
        {
            LogType.Error => "E",
            LogType.Assert => "E",
            LogType.Exception => "X",
            LogType.Warning => "W",
            _ => "I"
        };

        if (type == LogType.Error || type == LogType.Assert || type == LogType.Exception)
            _errorCount++;
        else if (type == LogType.Warning)
            _warningCount++;

        var line = $"[{DateTime.Now:HH:mm:ss}] [{prefix}] {condition}";
        // Optional short stack for exceptions only (first non-empty line).
        if ((type == LogType.Exception || type == LogType.Error) && !string.IsNullOrEmpty(stackTrace))
        {
            var first = stackTrace.Split('\n');
            if (first.Length > 0)
            {
                var s = first[0].Trim();
                if (!string.IsNullOrEmpty(s))
                    line += " | " + s;
            }
        }

        lock (Sync)
        {
            Lines.Add(line);
            if (Lines.Count > MaxLines)
                Lines.RemoveRange(0, Lines.Count - MaxLines);
        }
    }

    static void AddLine(string tag, string msg)
    {
        lock (Sync)
        {
            Lines.Add($"[{DateTime.Now:HH:mm:ss}] [{tag}] {msg}");
            if (Lines.Count > MaxLines)
                Lines.RemoveRange(0, Lines.Count - MaxLines);
        }
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        EnsureHook();
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.F1) || Input.GetKeyDown(KeyCode.BackQuote))
            Toggle();
    }

    void OnGUI()
    {
        if (!IsVisible) return;
        InitStyles();

        // Draw above ViewerUI by using a late script execution order via hideFlags object + high depth.
        GUI.depth = -1000;

        float w = Mathf.Min(Screen.width - 20f, 980f);
        float h = Mathf.Min(Screen.height * 0.48f, 520f);
        var rect = new Rect(10f, Screen.height - h - 10f, w, h);
        GUI.Box(rect, GUIContent.none, _boxStyle);
        GUILayout.BeginArea(new Rect(rect.x + 8, rect.y + 6, rect.width - 16, rect.height - 12));

        GUILayout.BeginHorizontal();
        GUILayout.Label($"In-Game Log  E:{_errorCount} W:{_warningCount} N:{LineCount}", _titleStyle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button(_autoScroll ? "AutoScroll:ON" : "AutoScroll:OFF", _btnStyle, GUILayout.Width(120), GUILayout.Height(24)))
            _autoScroll = !_autoScroll;
        if (GUILayout.Button("Copy", _btnStyle, GUILayout.Width(60), GUILayout.Height(24)))
            CopyAll();
        if (GUILayout.Button("Clear", _btnStyle, GUILayout.Width(60), GUILayout.Height(24)))
            Clear();
        if (GUILayout.Button("Close", _btnStyle, GUILayout.Width(60), GUILayout.Height(24)))
            IsVisible = false;
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Filter", GUILayout.Width(40));
        _filter = GUILayout.TextField(_filter ?? "", GUILayout.Height(22));
        if (GUILayout.Button("X", _btnStyle, GUILayout.Width(28), GUILayout.Height(22)))
            _filter = "";
        GUILayout.EndHorizontal();

        _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
        string[] snapshot;
        lock (Sync)
            snapshot = Lines.ToArray();

        for (int i = 0; i < snapshot.Length; i++)
        {
            var line = snapshot[i];
            if (!string.IsNullOrEmpty(_filter) &&
                line.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            var color = Color.white;
            if (line.Contains("[E]") || line.Contains("[X]"))
                color = new Color(1f, 0.45f, 0.45f);
            else if (line.Contains("[W]"))
                color = new Color(1f, 0.85f, 0.35f);
            else if (line.Contains("[I]") || line.Contains("[Log]"))
                color = new Color(0.85f, 0.95f, 1f);

            var prev = GUI.color;
            GUI.color = color;
            GUILayout.Label(line, _lineStyle);
            GUI.color = prev;
        }
        GUILayout.EndScrollView();

        if (_autoScroll && (_pendingScrollBottom || Event.current.type == EventType.Repaint))
        {
            _scroll.y = float.MaxValue;
            _pendingScrollBottom = false;
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label("F1 / ` toggle · also writes Player.log", _lineStyle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Open Player.log folder", _btnStyle, GUILayout.Width(160), GUILayout.Height(24)))
            OpenLogFolder();
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    void InitStyles()
    {
        if (_stylesReady) return;
        _boxStyle = new GUIStyle(GUI.skin.box);
        var tex = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
        tex.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.82f));
        tex.Apply();
        _boxStyle.normal.background = tex;

        _titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };
        _lineStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            wordWrap = true,
            richText = false,
            normal = { textColor = Color.white }
        };
        _btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 12 };
        _stylesReady = true;
    }

    static void Clear()
    {
        lock (Sync)
        {
            Lines.Clear();
            _errorCount = 0;
            _warningCount = 0;
        }
        AddLine("Log", "Cleared.");
    }

    static void CopyAll()
    {
        string text;
        lock (Sync)
            text = string.Join("\n", Lines);
        GUIUtility.systemCopyBuffer = text;
        AddLine("Log", $"Copied {Lines.Count} lines to clipboard.");
    }

    static void OpenLogFolder()
    {
        try
        {
            var dir = Application.persistentDataPath;
            Application.OpenURL("file:///" + dir.Replace("\\", "/"));
            AddLine("Log", "Opened: " + dir);
        }
        catch (Exception ex)
        {
            AddLine("E", "Open log folder failed: " + ex.Message);
        }
    }
}

// build-stamp 2026-07-18T16:03:46.3846555+08:00
