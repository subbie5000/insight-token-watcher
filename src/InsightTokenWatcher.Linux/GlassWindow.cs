using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace InsightTokenWatcher.Linux;

/// <summary>Borderless window with rounded corners as a dark pane. Where the desktop blurs behind
/// windows (KDE), it is clearly translucent; elsewhere only slightly, because sharp content
/// shining through would make the text hard to read; without a compositor it is opaque.</summary>
internal class GlassWindow : Window
{
    /// <summary>Thickness of the window frame drawn around the content.</summary>
    public const double Frame = 1;

    /// <summary>
    /// The brightness behind the window cannot be read on Linux, so the opacity is the one that
    /// still works over a white window: at 0.84 the weakest text (greyed out, on a panel) has 4.8:1.
    /// </summary>
    internal const double BlurOpacity = 0.84, PlainOpacity = 0.94;

    private readonly Border? _chrome;
    private bool _glass = true;

    protected GlassWindow()
    {
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Background = Brushes.Transparent;
        Icon = IconFactory.WindowIcon();
        _chrome = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(Frame), ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255))
        };
        Content = _chrome;
        SetGlass(true);
    }

    protected Control Pane { set => _chrome!.Child = value; }

    public void SetGlass(bool on)
    {
        _glass = on;
        // Transparent in both cases: the rounded corners need it
        TransparencyLevelHint = on
            ? new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent }
            : new[] { WindowTransparencyLevel.Transparent };
        Tint();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty) Tint();
    }

    private void Tint()
    {
        if (_chrome is null) return; // property changes during construction
        var level = ActualTransparencyLevel;
        var opacity = !_glass || level == WindowTransparencyLevel.None ? 1
            : level == WindowTransparencyLevel.Blur || level == WindowTransparencyLevel.AcrylicBlur ? BlurOpacity : PlainOpacity;
        Color C(byte light) => Color.FromArgb((byte)(opacity * 255), (byte)(Ui.Bg.R + light), (byte)(Ui.Bg.G + light), (byte)(Ui.Bg.B + light));
        _chrome.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute), EndPoint = new RelativePoint(0, 120, RelativeUnit.Absolute),
            GradientStops = { new GradientStop(C(22), 0), new GradientStop(C(0), 1) }
        };
    }
}
