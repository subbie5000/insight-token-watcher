using System.Drawing.Imaging;
using System.Text;
using InsightTokenWatcher.Core;
using InsightTokenWatcher.Demo;

namespace InsightTokenWatcher;

/// <summary>
/// Offscreen rendering for visual checks without touching the tray:
///   InsightTokenWatcher.exe --render &lt;outDir&gt; [--scale 1.5]
/// Overview (closed, opened, scrolled), menu, icons and report.txt; synthetic demo data only.
/// The settings window needs real child windows – see <see cref="GlassProbe"/>.
/// </summary>
internal static class RenderHarness
{
    public static int Run(string[] args)
    {
        var outDir = args.Length > 0 ? args[0] : "render";
        for (var i = 1; i < args.Length - 1; i++)
            if (args[i] == "--scale" && float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var s))
                Theme.ForceScale(s);
        Directory.CreateDirectory(outDir);
        string Out(string name) => Path.Combine(outDir, name);
        var report = new StringBuilder();
        var now = DateTimeOffset.UtcNow;

        using var canvas = new PopupCanvas();
        void Fit() => canvas.Size = new Size(Theme.S(PopupCanvas.LogicalWidth), canvas.DesiredHeight);
        canvas.SetData(DemoData.Build(now, 0));
        Fit();
        report.AppendLine($"scale={Theme.DpiScale} size={canvas.Width}x{canvas.Height}");
        report.AppendLine("headline: " + canvas.Overview.Headline);
        foreach (var g in canvas.Overview.Groups)
            report.AppendLine($"{g.Title}: {string.Join(" | ", g.Rows.Select(r => $"{r.View.Config.Name} {r.Value} {r.ModelValue} [{r.When}]"))}");
        Save(canvas, Out("popup.png"));
        SaveGlass(canvas, Out("popup_glass_sim.png"));

        // through the real mouse path: open a row, use its buttons, open another one, close it
        var log = new List<string>();
        canvas.HeightChanged += () => { Fit(); log.Add("height"); };
        canvas.MeasureClicked += _ => log.Add("measure");
        canvas.EditClicked += _ => log.Add("edit");
        var names = canvas.Overview.Rows.Select(r => r.View.Config.Name).ToList();
        var closed = canvas.Height;
        foreach (var name in names)
        {
            canvas.SimulateClick(canvas.PointOf(name));
            Save(canvas, Out($"open_{names.IndexOf(name):00}_{name.Replace(' ', '_')}.png"));
            if (name != names[0]) continue;
            canvas.SimulateClick(canvas.PointOf(name, measure: true));
            canvas.SimulateClick(canvas.PointOf(name, edit: true));
        }
        canvas.SimulateClick(canvas.PointOf(names[^1]));
        report.AppendLine($"clicks: {string.Join(",", log)} (expect height,measure,edit, then {names.Count} x height)");
        report.AppendLine($"height closed again: {canvas.Height} (expect {closed})");
        canvas.SimulateHover(canvas.PointOf(names[1]));
        canvas.MarkAsked(canvas.Overview.Rows.First(r => r.Free > 0.3).View.Config.Id);
        Save(canvas, Out("popup_hover_measuring.png"));
        canvas.ResetHover();

        // cut height: scrolled to the end, five poll updates must not move it
        canvas.Size = new Size(canvas.Width, Theme.S(430));
        canvas.ScrollTo(float.MaxValue);
        var before = canvas.ScrollOffset;
        for (var i = 1; i <= 5; i++) canvas.SetData(DemoData.Build(now, i));
        report.AppendLine($"scroll before={before} after 5 updates={canvas.ScrollOffset} (must be equal)");
        Save(canvas, Out("popup_scrolled.png"));

        canvas.SetData(DemoData.Build(now, 0, fable: false));
        Fit();
        Save(canvas, Out("popup_without_model.png"));
        canvas.SetData(Array.Empty<AccountView>());
        Fit();
        Save(canvas, Out("popup_empty.png"));

        using (var menu = new GlassMenu.View(MenuDemo, () => { }, hot: 1))
        {
            menu.Size = new Size(Theme.S(210), menu.ContentHeight);
            Save(menu, Out("menu.png"));
        }

        var look = new GlassLook();
        foreach (var luminance in new[] { 0.01, 0.10, 0.35, 1.0 })
        {
            look.Adapt(luminance);
            report.AppendLine("glass " + look.Report());
        }
        SaveIcons(Out("icons.png"));
        File.WriteAllText(Out("report.txt"), report.ToString());
        return 0;
    }

    internal static readonly GlassMenu.Item[] MenuDemo =
    {
        new("Übersicht anheften"), new("Jetzt aktualisieren"), new(null), new("Einstellungen"), new(null), new("Beenden")
    };

    private static void Save(GlassControl c, string path)
    {
        // 24bpp: GDI text (TextRenderer) would punch alpha holes into a 32bpp ARGB bitmap
        using var bmp = new Bitmap(c.Width, c.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            c.Render(g, c.Size);
        }
        bmp.Save(path, ImageFormat.Png);
    }

    /// <summary>The glass frame over crisp stripes from dark to white: surfaces must be translucent,
    /// text and bars opaque, no holes. (DWM's blur cannot be rendered offscreen.)</summary>
    private static void SaveGlass(GlassControl c, string path)
    {
        var look = new GlassLook();
        look.Adapt(0.1);
        var size = c.Size;
        var frame = c.GlassFrame(size, look);
        using var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        var row = new int[size.Width];
        Color[] stripes = { Color.FromArgb(14, 21, 34), Color.FromArgb(40, 80, 190), Color.FromArgb(150, 70, 60), Color.FromArgb(90, 60, 150), Color.FromArgb(120, 130, 140) };
        for (var y = 0; y < size.Height; y++)
        {
            for (var x = 0; x < size.Width; x++)
            {
                var p = frame[y * size.Width + x];
                var a = (p >> 24) & 0xFF;
                var back = stripes[Math.Min(stripes.Length - 1, x * stripes.Length / size.Width)];
                int Mix(int premultiplied, int under) => Math.Min(255, premultiplied + under * (255 - a) / 255);
                row[x] = (Mix((p >> 16) & 0xFF, back.R) << 16) | (Mix((p >> 8) & 0xFF, back.G) << 8) | Mix(p & 0xFF, back.B);
            }
            System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, size.Width);
        }
        bmp.UnlockBits(data);
        bmp.Save(path, ImageFormat.Png);
    }

    private static void SaveIcons(string path)
    {
        var states = new (int? free, TrayDot dot)[]
        {
            (64, TrayDot.None), (38, TrayDot.Tight), (0, TrayDot.Blocked), (100, TrayDot.None), (88, TrayDot.Blocked), (7, TrayDot.Tight), (null, TrayDot.None)
        };
        int[] sizes = { 16, 20, 24, 32 };
        const int zoom = 6;
        var cell = 32 * zoom + 16;
        using var sheet = new Bitmap(cell * states.Length, cell * sizes.Length, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(32, 34, 40)); // taskbar-ish
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        for (var c = 0; c < states.Length; c++)
            for (var r = 0; r < sizes.Length; r++)
            {
                using var icon = IconFactory.Render(states[c].free, states[c].dot, sizes[r]);
                g.DrawImage(icon, new Rectangle(c * cell + 8, r * cell + 8, sizes[r] * zoom, sizes[r] * zoom));
            }
        sheet.Save(path, ImageFormat.Png);
    }
}
