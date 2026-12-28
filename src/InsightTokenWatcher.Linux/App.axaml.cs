using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace InsightTokenWatcher.Linux;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var host = new TrayHost();
            var engine = new EngineHost(host);
            var popup = new PopupWindow();
            var settings = new SettingsWindow(engine.Store, engine.ReconfigureAccounts);
            void ApplyGlass()
            {
                popup.SetGlass(engine.Store.Settings.Glass);
                settings.SetGlass(engine.Store.Settings.Glass);
            }
            ApplyGlass();
            settings.GlassChanged += ApplyGlass;

            if (engine.Store.Settings.PopupX is { } px && engine.Store.Settings.PopupY is { } py)
                popup.PreferredLocation = new PixelPoint(px, py);

            engine.ViewUpdated += views =>
                Dispatcher.UIThread.Post(() => { if (popup.IsVisible) popup.SetData(views); });

            void Measure(Guid? id)
            {
                popup.Canvas.MarkAsked(id);
                engine.ForceRefresh(id);
            }

            void ShowSettings(Guid? account)
            {
                popup.HidePopup();
                Dispatcher.UIThread.Post(() => settings.Open(account));
            }

            void TogglePopup()
            {
                if (popup.IsVisible) popup.HidePopup();
                else
                {
                    popup.SetData(engine.Engine.GetView());
                    popup.ShowPopup(pinned: false);
                }
            }

            host.OverviewRequested += TogglePopup;
            host.PinRequested += () =>
            {
                popup.SetData(engine.Engine.GetView());
                popup.ShowPopup(pinned: true);
            };
            host.SettingsRequested += () => ShowSettings(null);
            host.RefreshRequested += () => Measure(null);
            host.ExitRequested += () =>
            {
                popup.HidePopup();
                settings.CloseForGood();
                host.Dispose();
                engine.Dispose();
                desktop.Shutdown();
            };

            popup.Canvas.PinClicked += () =>
            {
                popup.Canvas.Pinned = !popup.Canvas.Pinned;
                popup.Canvas.InvalidateVisual();
            };
            popup.Canvas.PopupMoved += loc =>
            {
                var placed = popup.Park(loc);
                engine.SaveUiSettings(s =>
                {
                    s.PopupX = placed.X;
                    s.PopupY = placed.Y;
                });
            };
            popup.Canvas.RefreshAllClicked += () => Measure(null);
            popup.Canvas.MeasureClicked += id => Measure(id);
            popup.Canvas.SettingsClicked += () => ShowSettings(null);
            popup.Canvas.EditClicked += id => ShowSettings(id);

            // Linux has no hover-on-tray: show the popup once at startup so the app is
            // discoverable even on desktops without a StatusNotifier host.
            popup.SetData(engine.Engine.GetView());
            popup.ShowPopup(pinned: false);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
