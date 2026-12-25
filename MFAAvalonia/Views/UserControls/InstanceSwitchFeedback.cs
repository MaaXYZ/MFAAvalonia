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
        return direction * (float)Math.Clamp(width * 0.065, 36, 80);
    }

    internal static void Play(ContentControl host, int from, int to)
    {
        var travel = Travel(host.Bounds.Width, from, to);
        if (travel == 0 || ElementComposition.GetElementVisual(host) is not { } visual) return;

        // The host fills a clipped grid. Only its composition visual moves; no layout or
        // second task view is needed. A new animation replaces the one on the same property.
        var slide = visual.Compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = TimeSpan.FromMilliseconds(270);
        slide.InsertKeyFrame(0f, new Vector3(travel, 0, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, new CubicEaseOut());
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = TimeSpan.FromMilliseconds(175);
        fade.InsertKeyFrame(0f, 0.32f);
        fade.InsertKeyFrame(1f, 1f, new QuadraticEaseOut());
        visual.StartAnimation(nameof(visual.Offset), slide);
        visual.StartAnimation(nameof(visual.Opacity), fade);
    }
}
