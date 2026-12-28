using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using InsightTokenWatcher.Core;
using InsightTokenWatcher.Demo;
using SkiaSharp;

namespace InsightTokenWatcher.Linux;

/// <summary>Offscreen rendering with demo data: insight-token-watcher --render &lt;outDir&gt;.
/// Uses Avalonia.Headless with real Skia drawing – the same Render() path as on a desktop. The
/// clicks go through the real pointer path. The glass itself needs a compositor and is not shown.</summary>
internal static class RenderHarness
{
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("--render <outDir>");
            return 2;
        }
        var outDir = args[0];
        Directory.CreateDirectory(outDir);
        // a throw-away configuration: never the one of the user
        var temp = Directory.CreateTempSubdirectory("itw-render");
        ConfigStore.AppDirOverride = temp.FullName;
        try
        {
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            var report = new List<string>();
            RenderPopup(outDir, report);
            RenderSettings(outDir, report);
            RenderIcons(outDir, report);
            File.WriteAllLines(Path.Combine(outDir, "report.txt"), report);
        }
        finally
        {
            temp.Delete(true);
        }
        return 0;
    }

    private static void Shoot(TopLevel win, string path)
    {
        // Headless renders only when a frame is captured; the first one after a size change still
        // shows the previous arrangement. A desktop render loop does not have this.
        Pump(3);
        win.CaptureRenderedFrame();
        using var fs = File.Create(path);
        win.CaptureRenderedFrame()!.Save(fs);
    }

    private static void Click(TopLevel win, Point at)
    {
        win.MouseMove(at);
        win.MouseDown(at, MouseButton.Left);
        win.MouseUp(at, MouseButton.Left);
        Pump(2);
    }

    private static void RenderPopup(string outDir, List<string> report)
    {
        string Out(string name) => Path.Combine(outDir, name);
        var now = DateTimeOffset.UtcNow;
        var win = new PopupWindow { Position = new PixelPoint(50, 50) };
        var canvas = win.Canvas;
        win.Show();
        win.SetData(DemoData.Build(now, 0)); // the same accounts as the Windows harness
        Shoot(win, Out("popup.png"));
        report.Add($"size={win.Width}x{win.Height} scrollable={canvas.IsScrollable} (expect False)");
        report.Add("headline: " + canvas.Overview.Headline);
        foreach (var g in canvas.Overview.Groups)
            report.Add($"{g.Title}: {string.Join(" | ", g.Rows.Select(r => $"{r.View.Config.Name} {r.Value} {r.ModelValue} [{r.When}]"))}");

        // every spot of the popup must belong to the canvas for the pointer – also where nothing
        // but background is drawn (free header space, gap between two panels)
        Point InWindow(Point p) => canvas.TranslatePoint(p, win) ?? p;
        string Hit(Point p) => win.InputHitTest(InWindow(p))?.GetType().Name ?? "null";
        report.Add($"pointer target: header={Hit(new Point(300, 10))} panel-gap={Hit(new Point(100, 199))} (expect PopupCanvas everywhere)");

        var log = new List<string>();
        canvas.PinClicked += () => log.Add("pin");
        canvas.HeightChanged += () => log.Add("height");
        canvas.MeasureClicked += _ => log.Add("measure");
        canvas.EditClicked += _ => log.Add("edit");
        Click(win, InWindow(canvas.PinButtonPoint()));
        var names = canvas.Overview.Rows.Select(r => r.View.Config.Name).ToList();
        var closed = win.Height;
        foreach (var name in names)
        {
            Click(win, InWindow(canvas.PointOf(name)));
            Shoot(win, Out($"open_{names.IndexOf(name):00}_{name.Replace(' ', '_')}.png"));
            if (name != names[0]) continue;
            Click(win, InWindow(canvas.PointOf(name, measure: true)));
            Click(win, InWindow(canvas.PointOf(name, edit: true)));
        }
        Click(win, InWindow(canvas.PointOf(names[^1])));
        report.Add($"clicks: {string.Join(",", log)} (expect pin,height,measure,edit, then {names.Count} x height)");
        report.Add($"height closed again: {win.Height} (expect {closed})");

        canvas.MarkAsked(canvas.Overview.Rows.First(r => r.Free > 0.3).View.Config.Id);
        win.MouseMove(InWindow(canvas.PointOf(names[1])));
        Shoot(win, Out("popup_hover_measuring.png"));

        win.Height = 430;
        Pump(3);
        canvas.ScrollTo(double.MaxValue);
        Shoot(win, Out("popup_scrolled.png"));
        win.SetData(DemoData.Build(now, 0, fable: false));
        Shoot(win, Out("popup_without_model.png"));
        win.SetData(Array.Empty<AccountView>());
        Shoot(win, Out("popup_empty.png"));
        win.Hide();
    }

    private static void RenderSettings(string outDir, List<string> report)
    {
        string Out(string name) => Path.Combine(outDir, name);
        var store = new ConfigStore();
        var empty = new SettingsWindow(store, () => { });
        empty.Show();
        Shoot(empty, Out("settings_empty.png"));
        empty.CloseForGood();

        var views = DemoData.Build(DateTimeOffset.UtcNow, 0);
        foreach (var v in views) store.UpsertAccount(v.Config, v.Config.Name == "Groq" ? null : "demo-key");
        var win = new SettingsWindow(store, () => { });
        win.Show();
        var id = views[1].Config.Id;
        win.Select(id);
        Shoot(win, Out("settings.png"));

        // type into the name, switch the account off, try to leave, then save
        win.NameBox.Focus();
        win.NameBox.CaretIndex = win.NameBox.Text!.Length;
        win.KeyTextInput(" Büro");
        win.ActiveSwitch.IsChecked = false;
        Pump(2);
        win.Close();
        Shoot(win, Out("settings_unsaved.png"));
        report.Add($"unsaved input: asks={win.Asking} visible={win.IsVisible} (expect True True)");
        var saved = win.Save();
        AccountConfig Stored() => new ConfigStore().Accounts.First(a => a.Id == id); // what the next start reads
        report.Add($"save: {saved} name=\"{Stored().Name}\" enabled={Stored().Enabled} key kept={new ConfigStore().PlainKey(Stored()) == "demo-key"} " +
                   "(expect True \"Anthropic 2 Büro\" False True)");
        win.CloseForGood();
    }

    private static void RenderIcons(string outDir, List<string> report)
    {
        var states = new (int? free, TrayDot dot)[]
        {
            (64, TrayDot.None), (38, TrayDot.Tight), (0, TrayDot.Blocked), (100, TrayDot.None), (88, TrayDot.Blocked), (null, TrayDot.None)
        };
        using var sheet = new SKBitmap(states.Length * 144, 144);
        using (var c = new SKCanvas(sheet))
        {
            c.Clear(new SKColor(24, 26, 32));
            for (var i = 0; i < states.Length; i++)
            {
                using var png = IconFactory.TrayIconPng(states[i].free, states[i].dot);
                using var bmp = SKBitmap.Decode(png);
                c.DrawBitmap(bmp, new SKRect(i * 144 + 8, 8, i * 144 + 136, 136));
            }
        }
        Save(sheet, Path.Combine(outDir, "icons.png"));
        using var app = IconFactory.AppIconPng(256); // launcher/menu icon: the brand ring
        Save(app, Path.Combine(outDir, "app-icon.png"));
        report.Add($"tray icon bitmap: {OpaqueBounds(IconFactory.TrayIconPng(40, TrayDot.Tight))}");
    }

    private static void Save(SKBitmap bmp, string path)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    /// <summary>Where the icon actually has pixels – a tray scales the whole bitmap, so the
    /// gauge must fill it.</summary>
    private static string OpaqueBounds(MemoryStream png)
    {
        using var ms = png;
        using var bmp = SKBitmap.Decode(ms);
        int minX = bmp.Width, minY = bmp.Height, maxX = -1, maxY = -1;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
                if (bmp.GetPixel(x, y).Alpha > 16)
                {
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                }
        return $"{bmp.Width}x{bmp.Height}, opaque ({minX},{minY})-({maxX},{maxY})";
    }

    private static void Pump(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(40);
        }
    }
}
