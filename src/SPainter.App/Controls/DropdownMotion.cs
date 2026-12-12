using SPainter.Core.Config;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace SPainter.App.Controls;

/// <summary>Shared open animation of all dropdowns, flyouts and menus: short fade with a 4px slide (AditoHub standard).</summary>
public static class DropdownMotion
{
    /// <summary>The start state (hidden, 4px up) also comes from a style, so the popup never shows a full frame early.</summary>
    public static void Play(Control target)
    {
        target.ClearValue(Animatable.TransitionsProperty);
        target.Opacity = 0;
        target.RenderTransform = TransformOperations.Parse("translate(0px, -4px)");
        Dispatcher.UIThread.Post(() =>
        {
            target.Transitions =
            [
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(AppConfig.Style.Motion.PopupFadeMs) },
                new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(AppConfig.Style.Motion.PopupMoveMs), Easing = new CubicEaseOut() },
            ];
            target.Opacity = 1;
            target.RenderTransform = TransformOperations.Parse("translate(0px, 0px)");
        }, DispatcherPriority.Render);
    }

    public static void Reset(Control target)
    {
        target.ClearValue(Visual.OpacityProperty);
        target.ClearValue(Visual.RenderTransformProperty);
        target.ClearValue(Animatable.TransitionsProperty);
    }
}
