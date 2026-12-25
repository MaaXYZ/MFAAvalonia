using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using System;
using System.Numerics;

namespace MFAAvalonia.Views.UserControls;

internal static class InstanceSwitchFeedback
{
    internal static float Travel(double width, int from, int to)
    {
        if (width <= 0 || to < 0 || from == to) return 0;
        // Closing the selected tab removes it before the new selection is published.
        var direction = from < 0 ? -1 : Math.Sign(to - from);
        return direction * (float)Math.Clamp(width * 0.014, 8, 18);
    }

    internal static void PlayWhenArranged(Control slot, int from, int to)
    {
        if (slot.IsArrangeValid && slot.Bounds.Width > 0)
        {
            Play(slot, from, to);
            return;
        }

        slot.LayoutUpdated += Start;
        void Start(object? sender, EventArgs args)
        {
            slot.LayoutUpdated -= Start;
            if (slot.IsEffectivelyVisible && slot.IsArrangeValid) Play(slot, from, to);
        }
    }

    internal static void Play(Control host, int from, int to)
    {
        var travel = Travel(host.Bounds.Width, from, to);
        if (travel == 0 || ElementComposition.GetElementVisual(host) is not { } visual) return;

        // The host fills a clipped grid. Only its composition visual moves; no layout or
        // second task view is needed. A new animation replaces the one on the same property.
        var slide = visual.Compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = TimeSpan.FromMilliseconds(135);
        slide.InsertKeyFrame(0f, new Vector3(travel, 0, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, new CubicEaseOut());
        visual.StartAnimation(nameof(visual.Offset), slide);
    }
}
