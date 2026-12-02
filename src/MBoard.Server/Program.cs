using System.Diagnostics;
using System.Windows;
using System.Windows.Forms;

namespace MBoard.Server;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var cts = new CancellationTokenSource();

        var dictPath = Path.Combine(AppContext.BaseDirectory, "resources", "BurmeseWords.txt");
        var pipeServer = new PipeServer(dictPath);
        var popup = new CandidateWindow();

        using var tray = new NotifyIcon
        {
            Text = "MBoard (MM) — Shift+Space to switch",
            Visible = true,
            Icon = System.Drawing.SystemIcons.Application
        };

        var modeItem = new ToolStripMenuItem("Mode: MM (Burmese) → Switch to EN (Shift+Space)");
        modeItem.Click += (_, _) => pipeServer.ToggleLanguage();

        var sugItem = new ToolStripMenuItem("Word Suggestions") { Checked = true, CheckOnClick = true };
        sugItem.CheckedChanged += (_, _) => pipeServer.SuggestionsEnabled = sugItem.Checked;

        var aiConfigItem = new ToolStripMenuItem("Configure AI Key…");
        aiConfigItem.Click += (_, _) =>
        {
            _ = pipeServer.AI.LoadConfig();
            Process.Start(new ProcessStartInfo(pipeServer.AI.ConfigPath) { UseShellExecute = true });
        };

        var exitItem = new ToolStripMenuItem("Exit MBoard Server");
        exitItem.Click += (_, _) =>
        {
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

        pipeServer.LanguageChanged += isBurmese =>
        {
            app.Dispatcher.Invoke(() =>
            {
                tray.Text = isBurmese ? "MBoard (MM) — Shift+Space to switch" : "MBoard (EN) — Shift+Space to switch";
                modeItem.Text = isBurmese
                    ? "Mode: MM (Burmese) → Switch to EN (Shift+Space)"
                    : "Mode: EN (English) → Switch to MM (Shift+Space)";
            });
        };

        pipeServer.CandidatesUpdated += (items, x, y, sel) =>
        {
            app.Dispatcher.Invoke(() => popup.ShowCandidates(items, x, y, sel));
        };

        _ = Task.Run(() => pipeServer.RunAsync(cts.Token));
        app.Run();
    }
}
