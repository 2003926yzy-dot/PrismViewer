using System.Collections.Generic;
using UnityEngine;

// GUI.tooltip also reports the keyboard-focused control after a click. It is
// not a hover hit test. Rebuild this state from visible controls every repaint.
public sealed class PrismHoverTooltip
{
    readonly List<Rect> clips = new();
    Vector2 pointer;
    bool allowed;
    public string Text { get; private set; }

    public void BeginPass(Vector2 screenPointer, bool canShow)
    {
        pointer = screenPointer;
        allowed = canShow;
        Text = null;
        clips.Clear();
    }

    public void PushClip(Rect screenRect)
    {
        if (clips.Count > 0)
        {
            var parent = clips[clips.Count - 1];
            screenRect = Rect.MinMaxRect(Mathf.Max(parent.xMin, screenRect.xMin),
                Mathf.Max(parent.yMin, screenRect.yMin), Mathf.Min(parent.xMax, screenRect.xMax),
                Mathf.Min(parent.yMax, screenRect.yMax));
        }
        clips.Add(screenRect);
    }

    public void PopClip() { if (clips.Count > 0) clips.RemoveAt(clips.Count - 1); }

    public void Offer(Rect screenRect, string text, bool enabled)
    {
        if (!allowed || !enabled || string.IsNullOrEmpty(text) || !screenRect.Contains(pointer)) return;
        foreach (var clip in clips)
            if (clip.width <= 0 || clip.height <= 0 || !clip.Contains(pointer)) return;
        Text = text;
    }

    public static Rect Place(Vector2 pointer, Vector2 size, Vector2 viewport)
    {
        var width = Mathf.Min(size.x, Mathf.Max(1, viewport.x - 8));
        var height = Mathf.Min(size.y, Mathf.Max(1, viewport.y - 8));
        var y = pointer.y + 20;
        if (y + height > viewport.y - 4) y = pointer.y - height - 12;
        return new Rect(Mathf.Clamp(pointer.x + 14, 4, Mathf.Max(4, viewport.x - width - 4)),
            Mathf.Clamp(y, 4, Mathf.Max(4, viewport.y - height - 4)), width, height);
    }
}

public sealed partial class ViewerUI
{
    readonly PrismHoverTooltip _wardrobeTooltip = new();
    GUIStyle _wardrobeTooltipStyle;

    void BeginWardrobeTooltipPass()
    {
        var canShow = Event.current.type == EventType.Repaint && Application.isFocused &&
            GUIUtility.hotControl == 0 && !Input.GetMouseButton(0) &&
            !Input.GetMouseButton(1) && !Input.GetMouseButton(2);
        _wardrobeTooltip.BeginPass(GUIUtility.GUIToScreenPoint(Event.current.mousePosition), canShow);
    }

    bool WardrobeTooltipButton(Rect rect, string label, string tooltip, GUIStyle style)
    {
        var clicked = GUI.Button(rect, label, style);
        if (Event.current.type == EventType.Repaint)
            _wardrobeTooltip.Offer(WardrobeTooltipScreenRect(rect), tooltip, GUI.enabled);
        return clicked;
    }

    static Rect WardrobeTooltipScreenRect(Rect rect) => new(GUIUtility.GUIToScreenPoint(rect.position), rect.size);
    void PushWardrobeTooltipClip(Rect rect) => _wardrobeTooltip.PushClip(WardrobeTooltipScreenRect(rect));
    void PopWardrobeTooltipClip() => _wardrobeTooltip.PopClip();

    void DrawWardrobeTooltip()
    {
        if (Event.current.type != EventType.Repaint || string.IsNullOrEmpty(_wardrobeTooltip.Text)) return;
        _wardrobeTooltipStyle ??= new GUIStyle(_lblStyle)
        {
            wordWrap = true, alignment = TextAnchor.UpperLeft,
            padding = new RectOffset(10, 10, 7, 7),
            normal = { background = WardrobeTexture(new Color(.12f, .14f, .16f, .96f), new Color(.4f, .45f, .48f)), textColor = Color.white }
        };
        var content = new GUIContent(_wardrobeTooltip.Text);
        var width = Mathf.Min(Mathf.Min(340, Mathf.Max(64, _wardrobeTooltipStyle.CalcSize(content).x)), Mathf.Max(1, Screen.width - 8));
        var height = _wardrobeTooltipStyle.CalcHeight(content, width);
        var rect = PrismHoverTooltip.Place(Event.current.mousePosition, new Vector2(width, height), new Vector2(Screen.width, Screen.height));
        GUI.Label(rect, content, _wardrobeTooltipStyle);
    }
}
