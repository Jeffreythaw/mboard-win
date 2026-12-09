using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using Brushes = System.Drawing.Brushes;
using Color = System.Drawing.Color;

namespace MBoard.Server;

public static class Program
{
    private const string SingleInstanceMutex = "Local\\MBoardWinEngine.SingleInstance";

    [STAThread]
    public static void Main()
    {
        // MBoardTSF.dll may try to launch the server from several apps at once: only one may run.
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutex, out bool createdNew);
        if (!createdNew) return;

        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var cts = new CancellationTokenSource();

        var dictPath = Path.Combine(AppContext.BaseDirectory, "resources", "BurmeseWords.txt");
        var pipeServer = new PipeServer(dictPath);
        var engine = pipeServer.Engine;
        var popup = new CandidateWindow();
        popup.CandidateClicked += item => engine.AcceptByClick(item);

        using var mmIcon = ModeIcon("MM", Color.FromArgb(0x2B, 0x6C, 0xE5));
        using var enIcon = ModeIcon("EN", Color.FromArgb(0x4B, 0x55, 0x63));

        using var tray = new NotifyIcon
        {
            Text = "MBoard (MM) — Shift+Space to switch",
            Visible = true,
            Icon = mmIcon
        };

        var modeItem = new ToolStripMenuItem("Mode: MM (Burmese) → Switch to EN (Shift+Space)");
        modeItem.Click += (_, _) => engine.ToggleLanguage();

        var sugItem = new ToolStripMenuItem("Word Suggestions") { Checked = true, CheckOnClick = true };
        sugItem.CheckedChanged += (_, _) => engine.SuggestionsEnabled = sugItem.Checked;

        var aiConfigItem = new ToolStripMenuItem("Configure AI Key…");
        aiConfigItem.Click += (_, _) =>
        {
            _ = engine.AI.LoadConfig();
            Process.Start(new ProcessStartInfo(engine.AI.ConfigPath) { UseShellExecute = true });
        };

        var exitItem = new ToolStripMenuItem("Exit MBoard Server");
        exitItem.Click += (_, _) =>
        {
            engine.SaveLearnedEnglishNow();
            cts.Cancel();
            tray.Visible = false;
            popup.Close();
            app.Shutdown();
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(modeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(sugItem);
        menu.Items.Add(aiConfigItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) engine.ToggleLanguage();
        };

        // Events arrive on pipe threads while the engine lock may be held:
        // always marshal with BeginInvoke (never Invoke) so the UI thread can't deadlock with the engine.
        engine.LanguageChanged += isBurmese =>
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                tray.Icon = isBurmese ? mmIcon : enIcon;
                tray.Text = isBurmese ? "MBoard (MM) — Shift+Space to switch" : "MBoard (EN) — Shift+Space to switch";
                modeItem.Text = isBurmese
                    ? "Mode: MM (Burmese) → Switch to EN (Shift+Space)"
                    : "Mode: EN (English) → Switch to MM (Shift+Space)";
            });
        };

        engine.CandidatesUpdated += (items, x, y, h, sel) =>
        {
            app.Dispatcher.BeginInvoke(() => popup.ShowCandidates(items, x, y, h, sel));
        };

        app.Exit += (_, _) => engine.SaveLearnedEnglishNow();

        _ = Task.Run(() => pipeServer.RunAsync(cts.Token));
        app.Run();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Draws a small "MM" / "EN" badge for the tray, like the M / E menu-bar icons on macOS.</summary>
    private static Icon ModeIcon(string label, Color background)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            const int r = 8;
            path.AddArc(0, 0, r, r, 180, 90);
            path.AddArc(31 - r, 0, r, r, 270, 90);
            path.AddArc(31 - r, 31 - r, r, r, 0, 90);
            path.AddArc(0, 31 - r, r, r, 90, 90);
            path.CloseFigure();
            using var brush = new SolidBrush(background);
            g.FillPath(brush, path);
            using var font = new Font("Segoe UI", 12, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString(label, font);
            g.DrawString(label, font, Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        IntPtr h = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(h).Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }
}
