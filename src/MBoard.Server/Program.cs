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

        using var tray = new NotifyIcon
        {
            Text = "MBoard (MM) — Shift+Space to switch",
            Visible = true,
            Icon = System.Drawing.SystemIcons.Application
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("MBoard Windows (Hybrid TSF)", null, null).Enabled = false;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit MBoard Server", null, (_, _) =>
        {
            cts.Cancel();
            tray.Visible = false;
            app.Shutdown();
        });
        tray.ContextMenuStrip = menu;

        pipeServer.LanguageChanged += isBurmese =>
        {
            tray.Text = isBurmese ? "MBoard (MM) — Shift+Space to switch" : "MBoard (EN) — Shift+Space to switch";
        };

        _ = Task.Run(() => pipeServer.RunAsync(cts.Token));
        app.Run();
    }
}
