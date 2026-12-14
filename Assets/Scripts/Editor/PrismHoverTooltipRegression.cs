using System;
using UnityEngine;

public static class PrismHoverTooltipRegression
{
    public static void Validate()
    {
        var tip = new PrismHoverTooltip();
        var button = new Rect(100, 100, 60, 60);
        tip.BeginPass(new Vector2(120, 120), true);
        tip.Offer(button, "动画", true);
        Check(tip.Text == "动画", "hover missing");
        tip.BeginPass(new Vector2(400, 300), true);
        tip.Offer(button, "动画", true);
        Check(tip.Text == null, "clicked/focused button persisted outside hover");
        tip.BeginPass(new Vector2(120, 120), true);
        Check(tip.Text == null, "removed control persisted on next repaint");
        foreach (var canShow in new[] { false, true })
        {
            tip.BeginPass(new Vector2(120, 120), canShow);
            tip.Offer(button, "disabled", false);
            Check(tip.Text == null, "disabled/modal-covered control tooltip");
        }
        tip.BeginPass(new Vector2(120, 120), false);
        tip.Offer(button, "drag/focus lost", true);
        Check(tip.Text == null, "tooltip during click, drag or focus loss");
        tip.BeginPass(new Vector2(120, 120), true);
        tip.PushClip(new Rect(130, 100, 100, 100));
        tip.Offer(button, "clipped", true);
        Check(tip.Text == null, "off-viewport scrolled card tooltip");
        tip.PopClip();
        tip.Offer(button, "header", true);
        Check(tip.Text == "header", "scroll clip leaked into following controls");
        tip.BeginPass(new Vector2(140, 120), true);
        tip.PushClip(new Rect(100, 100, 100, 100));
        tip.PushClip(new Rect(130, 100, 100, 100));
        tip.Offer(button, "nested visible", true);
        Check(tip.Text == "nested visible", "nested visible scroll intersection");
        foreach (var point in new[] { Vector2.zero, new Vector2(1599, 899), new Vector2(20, 885) })
        {
            var rect = PrismHoverTooltip.Place(point, new Vector2(340, 120), new Vector2(1600, 900));
            Check(rect.xMin >= 0 && rect.yMin >= 0 && rect.xMax <= 1600 && rect.yMax <= 900,
                "tooltip outside screen");
        }
        Debug.Log("[HoverTooltipRegression] PASS hoverOnly=True clickLeaveClears=True disabledAndDragHidden=True scrollClipped=True multilineBounds=True noDesktopInput=True");
    }

    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
