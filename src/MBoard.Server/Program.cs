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
using MBoard.Core;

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
        // Windows' own spelling dictionary (Mac uses NSSpellChecker) for autocorrect and spelling guesses.
        engine.Spell = WindowsSpellChecker.TryCreate(PipeServer.Log);
        var popup = new CandidateWindow();
        popup.CandidateClicked += item => engine.AcceptByClick(item);
        // Mac 0.6.x: a click outside the bar or an app switch closes it.
        using var dismissWatcher = new PopupDismissWatcher(popup, engine.DismissCandidates);

        using var mmIcon = ModeIcon("MM", Color.FromArgb(0x2B, 0x6C, 0xE5), false);
        using var enIcon = ModeIcon("EN", Color.FromArgb(0x4B, 0x55, 0x63), false);
        using var mmBusyIcon = ModeIcon("MM", Color.FromArgb(0x2B, 0x6C, 0xE5), true);
        using var enBusyIcon = ModeIcon("EN", Color.FromArgb(0x4B, 0x55, 0x63), true);
        bool isBurmese = true;
        string? activity = null;

        using var tray = new NotifyIcon
        {
            Text = "MBoard (MM) — Shift+Space to switch",
            Visible = true,
            Icon = mmIcon
        };

        void RefreshTray()
        {
            bool busy = activity is "rewriting" or "translating" or "grammar";
            tray.Icon = isBurmese ? (busy ? mmBusyIcon : mmIcon) : (busy ? enBusyIcon : enIcon);
            var mode = isBurmese ? "MM" : "EN";
            tray.Text = activity switch
            {
                "rewriting" => $"MBoard ({mode}) ✦ Rewriting…",
                "translating" => $"MBoard ({mode}) Translating…",
                "grammar" => $"MBoard ({mode}) ✦ Checking grammar…",
                _ => $"MBoard ({mode}) — Shift+Space to switch",
            };
        }

        void OpenFile(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { PipeServer.Log($"open {Path.GetFileName(path)} failed: {ex.Message}"); }
        }

        var modeItem = new ToolStripMenuItem("Mode: MM (Burmese) → Switch to EN (Shift+Space)");
        modeItem.Click += (_, _) => engine.ToggleLanguage();

        var sugItem = new ToolStripMenuItem("Word Suggestions") { Checked = engine.SuggestionsEnabled, CheckOnClick = true };
        sugItem.CheckedChanged += (_, _) => engine.SuggestionsEnabled = sugItem.Checked;

        var learnItem = new ToolStripMenuItem("Learn My Words") { Checked = engine.LearningEnabled, CheckOnClick = true };
        learnItem.CheckedChanged += (_, _) => engine.LearningEnabled = learnItem.Checked;

        var autocorrectItem = new ToolStripMenuItem("Auto-correct Spelling (English)") { Checked = engine.EnglishAutocorrectEnabled, CheckOnClick = true };
        autocorrectItem.CheckedChanged += (_, _) => engine.EnglishAutocorrectEnabled = autocorrectItem.Checked;

        var myCorrectionsItem = new ToolStripMenuItem("Myanmar Spelling Corrections") { Checked = engine.MyanmarCorrectionsEnabled, CheckOnClick = true };
        myCorrectionsItem.CheckedChanged += (_, _) => engine.MyanmarCorrectionsEnabled = myCorrectionsItem.Checked;

        var replaceItem = new ToolStripMenuItem("Auto Text Replacement (Space)") { Checked = engine.AutoTextReplacement, CheckOnClick = true };
        replaceItem.CheckedChanged += (_, _) => engine.AutoTextReplacement = replaceItem.Checked;

        var editReplacements = new ToolStripMenuItem("Edit Text Replacements…");
        editReplacements.Click += (_, _) => OpenFile(engine.TextReplacementsPath);

        var engineeringItem = new ToolStripMenuItem("Engineering Dictionary") { Checked = engine.EngineeringDictionary, CheckOnClick = true };
        engineeringItem.CheckedChanged += (_, _) => engine.EngineeringDictionary = engineeringItem.Checked;

        var editDictionary = new ToolStripMenuItem("Edit Engineering Dictionary…");
        editDictionary.Click += (_, _) => OpenFile(engine.EngineeringDictionaryPath);

        var editShortcuts = new ToolStripMenuItem("Edit Text Shortcuts…");
        editShortcuts.Click += (_, _) => OpenFile(engine.TextShortcutsPath);

        var mixedItem = new ToolStripMenuItem("Temporary English in Myanmar (Alt+Shift+Space)") { Checked = engine.MixedTyping, CheckOnClick = true };
        mixedItem.CheckedChanged += (_, _) => engine.MixedTyping = mixedItem.Checked;

        var horizontalPopup = !string.Equals(engine.PopupLayout, "Vertical", StringComparison.OrdinalIgnoreCase);
        var popupLayoutItem = new ToolStripMenuItem("Horizontal Suggestion Bar") { Checked = horizontalPopup, CheckOnClick = true };
        popupLayoutItem.CheckedChanged += (_, _) =>
            engine.PopupLayout = popupLayoutItem.Checked ? "Horizontal" : "Vertical";

        var aiWritingItem = new ToolStripMenuItem("AI Writing… (Ctrl+Alt+R)") { Checked = engine.RewriteEnabled, CheckOnClick = true };
        aiWritingItem.CheckedChanged += (_, _) => engine.RewriteEnabled = aiWritingItem.Checked;

        var localTranslateItem = new ToolStripMenuItem("Local Translate… (Ctrl+Alt+L)");
        localTranslateItem.Click += (_, _) => engine.RequestLocalTranslate();

        var cloudRewriteItem = new ToolStripMenuItem("Cloud AI Rewrite (Gemini)…");
        cloudRewriteItem.Click += (_, _) =>
        {
            System.Windows.Forms.MessageBox.Show(
                "Cloud AI Rewrite is optional and off the default path.\n\n"
                + "1. Tray → Configure AI Key… (stores keys in Credential Manager)\n"
                + "2. Select text in an allowed app\n"
                + "3. Choose this menu item again after configuring keys, or keep using Ctrl+Alt+R for on-device AI Writing.\n\n"
                + "Ctrl+Alt+R always opens the local AI Writing panel (Qwen / Ollama), never Gemini.",
                "MBoard — Cloud AI Rewrite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            if (!engine.AI.IsEnabled)
            {
                ConfigureAiKeys(engine);
            }
        };

        var grammarItem = new ToolStripMenuItem("✦ Auto Grammar") { Checked = engine.AutoGrammarEnabled, CheckOnClick = true };
        grammarItem.CheckedChanged += (_, _) => engine.AutoGrammarEnabled = grammarItem.Checked;
        // Mac 0.6.x: one greyed line under Auto Grammar saying why it is quiet (refreshed when the menu opens).
        var grammarStatusItem = new ToolStripMenuItem(engine.AutoGrammarStatus) { Enabled = false };

        var aiConfigItem = new ToolStripMenuItem("Configure AI Key…");
        aiConfigItem.Click += (_, _) => ConfigureAiKeys(engine);

        // Mac AIUserLearner: opt-in, sends privacy-filtered frequent words to the configured AI about once a day.
        var aiLearnItem = new ToolStripMenuItem("AI Personal Learning (opt-in)") { Checked = engine.AIPersonalLearningEnabled, CheckOnClick = true };
        aiLearnItem.CheckedChanged += (_, _) => engine.AIPersonalLearningEnabled = aiLearnItem.Checked;
        var aiRefreshItem = new ToolStripMenuItem("Refresh AI Style Profile Now");
        aiRefreshItem.Click += async (_, _) =>
        {
            var (title, message) = await engine.RefreshPersonalProfileAsync();
            System.Windows.Forms.MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };

        var rewriteSettings = new ToolStripMenuItem("Rewrite / Grammar Settings…");
        rewriteSettings.Click += (_, _) => OpenFile(engine.RewriteConfigPath);

        bool downloadingLocalModel = false;
        bool downloadingRewriteModel = false;
        var localModelsRoot = new ToolStripMenuItem("Local Models");

        async Task StartRewriteDownloadAsync()
        {
            if (downloadingRewriteModel) return;
            if (!LocalRewrite.HelperExists)
            {
                System.Windows.Forms.MessageBox.Show(LocalRewrite.HelperMissingMessage, "MBoard",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            downloadingRewriteModel = true;
            KeyboardEngine.IsDownloadingRewriteModel = true;
            RebuildLocalModelsMenu();
            tray.ShowBalloonTip(4000, "MBoard", "Downloading Qwen 4B (SHA-checked, ~2.5 GB)…", ToolTipIcon.Info);
            try
            {
                await LocalRewrite.DownloadAsync();
                tray.ShowBalloonTip(5000, "MBoard", "Qwen 4B ready offline for AI Writing.", ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    ex.Message + "\n\nNo cloud rewrite was used. Your existing install was not changed.",
                    "Could not download Qwen 4B",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                downloadingRewriteModel = false;
                KeyboardEngine.IsDownloadingRewriteModel = false;
                RebuildLocalModelsMenu();
            }
        }

        engine.RewriteSetupRequested += download =>
        {
            if (download)
                _ = StartRewriteDownloadAsync();
        };

        void RebuildLocalModelsMenu()
        {
            localModelsRoot.DropDownItems.Clear();

            // --- AI Writing / Qwen ---
            string rewriteHeader;
            if (downloadingRewriteModel)
            {
                var pct = LocalRewrite.DownloadProgress is double p ? $" ({(int)(p * 100)}%)" : "";
                rewriteHeader = "Downloading Qwen 4B…" + pct;
            }
            else if (LocalRewrite.QwenReady)
                rewriteHeader = "AI Writing: Qwen 4B · Ready offline";
            else if (LocalRewrite.OllamaSeen)
                rewriteHeader = "AI Writing: Ollama · Ready";
            else if (!LocalRewrite.HelperExists)
                rewriteHeader = "AI Writing — rewrite helper not installed";
            else
                rewriteHeader = "AI Writing: Qwen 4B · 2.5 GB";
            localModelsRoot.DropDownItems.Add(new ToolStripMenuItem(rewriteHeader) { Enabled = false });

            if (!downloadingRewriteModel && LocalRewrite.HelperExists)
            {
                if (LocalRewrite.ModelReady)
                {
                    var removeQwen = new ToolStripMenuItem("Remove Qwen 4B Download");
                    removeQwen.Click += (_, _) =>
                    {
                        var answer = System.Windows.Forms.MessageBox.Show(
                            "Remove downloaded Qwen 4B?\n\nAI Writing will use Ollama if it is running, otherwise it will ask you to set it up again. Keyboard and cloud AI settings stay unchanged.",
                            "MBoard", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                        if (answer != DialogResult.OK) return;
                        try { LocalRewrite.RemoveDownload(); }
                        catch (Exception ex)
                        {
                            System.Windows.Forms.MessageBox.Show(ex.Message, "Could not remove download",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        RebuildLocalModelsMenu();
                    };
                    localModelsRoot.DropDownItems.Add(removeQwen);
                }
                else
                {
                    var downloadQwen = new ToolStripMenuItem("Download Qwen 4B for AI Writing (2.5 GB)");
                    downloadQwen.Click += async (_, _) => await StartRewriteDownloadAsync();
                    localModelsRoot.DropDownItems.Add(downloadQwen);
                }
            }

            var setupWriting = new ToolStripMenuItem("Set Up AI Writing…");
            setupWriting.Click += async (_, _) =>
            {
                var ollama = await LocalRewrite.OllamaReachableAsync();
                LocalRewrite.OllamaSeen = ollama;
                var qwenText = !LocalRewrite.HelperExists ? "Engine missing from this MBoard build"
                    : LocalRewrite.QwenReady ? "Ready offline"
                    : downloadingRewriteModel ? "Download in progress"
                    : "Not downloaded (2.5 GB)";
                var body =
                    "AI Writing (Improve, Adjust Tone, Reply) runs only on this PC:\n\n"
                    + "• Qwen 4B via bundled llama.cpp helper — " + qwenText + "\n"
                    + "• Ollama (qwen3:4b-instruct-2507-q4_K_M) — " + (ollama ? "Ready" : "Not detected on 127.0.0.1:11434") + "\n\n"
                    + LocalRewrite.LicenseNotice;
                if (LocalRewrite.HelperExists && !LocalRewrite.QwenReady && !downloadingRewriteModel)
                {
                    var answer = System.Windows.Forms.MessageBox.Show(
                        body + "\n\nDownload Qwen 4B now?",
                        "Set Up AI Writing", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (answer == DialogResult.Yes) await StartRewriteDownloadAsync();
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show(body, "AI Writing", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                RebuildLocalModelsMenu();
            };
            localModelsRoot.DropDownItems.Add(setupWriting);

            localModelsRoot.DropDownItems.Add(new ToolStripSeparator());

            // --- Myanmar Translator ---
            var ready = LocalTranslation.Ready;
            var header = downloadingLocalModel
                ? "Downloading Myanmar Translator…"
                : ready
                    ? "Myanmar Translator 210M Pro · Ready offline"
                    : LocalTranslation.HelperExists
                        ? "Myanmar Translator 210M Pro · 424 MB"
                        : "Myanmar Translator — helper not installed";
            localModelsRoot.DropDownItems.Add(new ToolStripMenuItem(header) { Enabled = false });

            if (!downloadingLocalModel && LocalTranslation.HelperExists)
            {
                if (ready)
                {
                    var remove = new ToolStripMenuItem("Remove Myanmar Translator Download");
                    remove.Click += (_, _) =>
                    {
                        var answer = System.Windows.Forms.MessageBox.Show(
                            "Remove downloaded Myanmar Translator?\n\nYou can download the 424 MB model again. Keyboard and AI settings stay unchanged.",
                            "MBoard", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                        if (answer != DialogResult.OK) return;
                        try { LocalTranslation.RemoveDownload(); }
                        catch (Exception ex)
                        {
                            System.Windows.Forms.MessageBox.Show(ex.Message, "Could not remove download",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        RebuildLocalModelsMenu();
                    };
                    localModelsRoot.DropDownItems.Add(remove);
                }
                else
                {
                    var download = new ToolStripMenuItem("Download English ↔ Myanmar (424 MB)");
                    download.Click += async (_, _) =>
                    {
                        if (downloadingLocalModel) return;
                        downloadingLocalModel = true;
                        RebuildLocalModelsMenu();
                        tray.ShowBalloonTip(4000, "MBoard", "Downloading Myanmar Translator (SHA-checked)…", ToolTipIcon.Info);
                        try
                        {
                            await LocalTranslation.DownloadAsync();
                            tray.ShowBalloonTip(5000, "MBoard", "Myanmar Translator ready offline.", ToolTipIcon.Info);
                        }
                        catch (Exception ex)
                        {
                            System.Windows.Forms.MessageBox.Show(
                                ex.Message + "\n\nNo cloud translation was used. Your existing install was not changed.",
                                "Could not download the local model",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        finally
                        {
                            downloadingLocalModel = false;
                            RebuildLocalModelsMenu();
                        }
                    };
                    localModelsRoot.DropDownItems.Add(download);
                }
            }

            localModelsRoot.DropDownItems.Add(new ToolStripSeparator());
            foreach (var (value, title) in new[] { ("auto", "Target: Automatic"), ("en", "Target: English"), ("my", "Target: Myanmar") })
            {
                var item = new ToolStripMenuItem(title)
                {
                    Checked = string.Equals(engine.LocalTranslationTarget, value, StringComparison.OrdinalIgnoreCase),
                    Tag = value,
                };
                item.Click += (_, _) =>
                {
                    engine.LocalTranslationTarget = (string)item.Tag!;
                    RebuildLocalModelsMenu();
                };
                localModelsRoot.DropDownItems.Add(item);
            }

            localModelsRoot.DropDownItems.Add(new ToolStripSeparator());
            var openFolder = new ToolStripMenuItem("Open Local Models Folder");
            openFolder.Click += (_, _) =>
            {
                Directory.CreateDirectory(LocalTranslation.Root);
                OpenFile(LocalTranslation.Root);
            };
            localModelsRoot.DropDownItems.Add(openFolder);
        }
        RebuildLocalModelsMenu();
        _ = Task.Run(async () =>
        {
            LocalRewrite.OllamaSeen = await LocalRewrite.OllamaReachableAsync();
            try { tray.ContextMenuStrip?.Invoke(RebuildLocalModelsMenu); } catch { }
        });

        var clearItem = new ToolStripMenuItem("Clear Learned Words…");
        clearItem.Click += (_, _) =>
        {
            var answer = System.Windows.Forms.MessageBox.Show("Forget every word and phrase MBoard has learned from your typing?",
                "MBoard", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.OK) engine.ClearLearned();
        };

        var dataItem = new ToolStripMenuItem("Open MBoard Data Folder");
        dataItem.Click += (_, _) => OpenFile(engine.DataDirectory);

        var diagnosticsItem = new ToolStripMenuItem("Diagnostics…");
        diagnosticsItem.Click += (_, _) => ShowDiagnostics(engine);

        string? updateUrl = null;
        UpdateChecker.Result? pendingUpdate = null;
        bool updateInstallBusy = false;

        async Task OfferVerifiedInstall(UpdateChecker.Result release)
        {
            if (updateInstallBusy) return;
            if (!release.CanAutoInstall)
            {
                OpenFile(release.Url);
                return;
            }

            var notes = string.IsNullOrWhiteSpace(release.Notes) ? ""
                : "\n\nWhat's new:\n" + release.Notes.Trim()[..Math.Min(release.Notes.Trim().Length, 500)];
            var body =
                $"Current version: v{UpdateChecker.CurrentVersionText}\nNew version: v{release.LatestVersion}" +
                "\n\nThe installer will be downloaded over HTTPS and installed only after its SHA-256 checksum matches." +
                (string.IsNullOrWhiteSpace(UpdateChecker.ExpectedPublisherThumbprint)
                    ? " Authenticode publisher pinning is not configured yet (SHA-only)."
                    : " Authenticode publisher will also be checked.") +
                notes;

            var answer = System.Windows.Forms.MessageBox.Show(
                body + "\n\nYes = Download & Install (SHA verified)\nNo = Open on GitHub\nCancel = Later",
                $"MBoard {release.LatestVersion} is Available",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Information);
            if (answer == DialogResult.No)
            {
                OpenFile(release.Url);
                return;
            }
            if (answer != DialogResult.Yes) return;

            updateInstallBusy = true;
            tray.ShowBalloonTip(4000, "MBoard", "Downloading and verifying update…", ToolTipIcon.Info);
            UpdateChecker.InstallResult install;
            try { install = await UpdateChecker.DownloadVerifyAndLaunchAsync(release); }
            finally { updateInstallBusy = false; }

            _ = app.Dispatcher.BeginInvoke(() =>
            {
                if (install.Ok)
                {
                    tray.ShowBalloonTip(6000, "MBoard update verified",
                        install.Message + " Finish the installer wizard when it appears.", ToolTipIcon.Info);
                }
                else
                {
                    System.Windows.Forms.MessageBox.Show(
                        install.Message + "\n\nYour current MBoard installation was not modified.",
                        "Update Installation Failed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            });
        }

        async Task CheckForUpdates(bool manual)
        {
            var result = await UpdateChecker.CheckAsync();
            _ = app.Dispatcher.BeginInvoke(() =>
            {
                if (result.UpdateAvailable && result.LatestVersion is string v)
                {
                    if (!manual && engine.Settings.SkippedUpdateVersion == v) return;
                    pendingUpdate = result;
                    updateUrl = result.Url;
                    if (manual)
                    {
                        _ = OfferVerifiedInstall(result);
                    }
                    else
                    {
                        tray.ShowBalloonTip(8000, "MBoard update available",
                            $"MBoard {v} is available (you have {UpdateChecker.CurrentVersionText}). Click to download & verify.",
                            ToolTipIcon.Info);
                    }
                }
                else if (manual)
                {
                    pendingUpdate = null;
                    updateUrl = result.Error is null ? null : UpdateChecker.ReleasesPage;
                    tray.ShowBalloonTip(5000, "MBoard",
                        result.Error is null ? $"You're up to date (MBoard {UpdateChecker.CurrentVersionText})."
                                             : "Couldn't check for updates right now. Click to open the releases page.",
                        ToolTipIcon.Info);
                }
            });
        }
        tray.BalloonTipClicked += (_, _) =>
        {
            if (pendingUpdate is { UpdateAvailable: true } release)
                _ = OfferVerifiedInstall(release);
            else if (updateUrl is string url)
                OpenFile(url);
        };

        var updateItem = new ToolStripMenuItem("Check for Updates…");
        updateItem.Click += (_, _) => _ = CheckForUpdates(manual: true);

        var autoUpdateItem = new ToolStripMenuItem("Check for Updates Automatically") { Checked = engine.Settings.CheckForUpdates, CheckOnClick = true };
        autoUpdateItem.CheckedChanged += (_, _) => { engine.Settings.CheckForUpdates = autoUpdateItem.Checked; engine.SaveSettings(); };

        var aboutItem = new ToolStripMenuItem($"MBoard {UpdateChecker.CurrentVersionText} for Windows") { Enabled = false };

        var exitItem = new ToolStripMenuItem("Exit MBoard Server");
        exitItem.Click += (_, _) =>
        {
            engine.SaveLearnedNow();
            cts.Cancel();
            tray.Visible = false;
            popup.Close();
            app.Shutdown();
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(modeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(sugItem);
        menu.Items.Add(learnItem);
        menu.Items.Add(autocorrectItem);
        menu.Items.Add(myCorrectionsItem);
        menu.Items.Add(replaceItem);
        menu.Items.Add(editReplacements);
        menu.Items.Add(engineeringItem);
        menu.Items.Add(editDictionary);
        menu.Items.Add(editShortcuts);
        menu.Items.Add(mixedItem);
        menu.Items.Add(popupLayoutItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(aiWritingItem);
        menu.Items.Add(localTranslateItem);
        menu.Items.Add(localModelsRoot);
        menu.Items.Add(cloudRewriteItem);
        menu.Items.Add(grammarItem);
        menu.Items.Add(grammarStatusItem);
        menu.Items.Add(aiConfigItem);
        menu.Items.Add(aiLearnItem);
        menu.Items.Add(aiRefreshItem);
        menu.Items.Add(rewriteSettings);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(clearItem);
        menu.Items.Add(dataItem);
        menu.Items.Add(diagnosticsItem);
        menu.Items.Add(updateItem);
        menu.Items.Add(autoUpdateItem);
        menu.Items.Add(aboutItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);
        menu.Opening += (_, _) =>
        {
            // rewrite-config.json may have been edited by hand.
            grammarItem.Checked = engine.AutoGrammarEnabled;
            grammarStatusItem.Text = engine.AutoGrammarStatus;
            aiLearnItem.Checked = engine.AIPersonalLearningEnabled;
            aiRefreshItem.Text = engine.IsLearningStyle ? "Learning Your Style…" : "Refresh AI Style Profile Now";
            aiRefreshItem.Enabled = engine.AIPersonalLearningEnabled && !engine.IsLearningStyle;
            autocorrectItem.Checked = engine.EnglishAutocorrectEnabled;
            aiWritingItem.Checked = engine.RewriteEnabled;
            aboutItem.Text = $"MBoard {UpdateChecker.CurrentVersionText} for Windows";
            RebuildLocalModelsMenu();
        };
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) engine.ToggleLanguage();
        };

        // Events arrive on pipe threads while the engine lock may be held:
        // always marshal with BeginInvoke (never Invoke) so the UI thread can't deadlock with the engine.
        engine.LanguageChanged += burmese =>
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                isBurmese = burmese;
                RefreshTray();
                modeItem.Text = burmese
                    ? "Mode: MM (Burmese) → Switch to EN (Shift+Space)"
                    : "Mode: EN (English) → Switch to MM (Shift+Space)";
            });
        };

        engine.ActivityChanged += state =>
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                activity = state is "rewriting" or "translating" or "grammar" ? state : null;
                RefreshTray();
            });
        };

        engine.ConfigureAIRequested += () => app.Dispatcher.BeginInvoke(() => aiConfigItem.PerformClick());

        engine.CandidatesUpdated += (items, x, y, h, sel) =>
        {
            app.Dispatcher.BeginInvoke(() =>
                popup.ShowCandidates(items, x, y, h, sel, engine.PopupLayout, engine.PopupSmart));
        };

        app.Exit += (_, _) => engine.SaveLearnedNow();

        if (engine.Settings.CheckForUpdates)
        {
            var updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            updateTimer.Tick += (_, _) =>
            {
                updateTimer.Interval = TimeSpan.FromHours(24);
                if (engine.Settings.CheckForUpdates) _ = CheckForUpdates(manual: false);
            };
            updateTimer.Start();
        }

        _ = Task.Run(() => pipeServer.RunAsync(cts.Token));
        app.Run();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>
    /// API keys go to Windows Credential Manager; ai-config.json keeps only provider/model settings.
    /// </summary>
    private static void ConfigureAiKeys(KeyboardEngine engine)
    {
        var cfg = engine.AI.LoadConfig();
        var current = string.Join(Environment.NewLine, cfg.ResolveApiKeys());

        using var form = new Form
        {
            Text = "MBoard — AI API keys",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new System.Drawing.Size(440, 260),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
        };
        var label = new Label
        {
            Left = 12,
            Top = 12,
            Width = 416,
            Height = 48,
            Text = "Keys are stored in Windows Credential Manager (not in ai-config.json). "
                 + "Enter up to 3 Gemini (or OpenAI-compatible) keys, one per line. "
                 + "Clear the box and save to remove stored keys.",
        };
        var box = new TextBox
        {
            Left = 12,
            Top = 68,
            Width = 416,
            Height = 120,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            AcceptsReturn = true,
            Text = current,
        };
        var openCfg = new Button { Text = "Provider settings…", Left = 12, Top = 200, Width = 130 };
        openCfg.Click += (_, _) => OpenFile(engine.AI.ConfigPath);
        var ok = new Button { Text = "Save", Left = 260, Top = 200, Width = 80, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 348, Top = 200, Width = 80, DialogResult = DialogResult.Cancel };
        form.Controls.AddRange(new Control[] { label, box, openCfg, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        if (form.ShowDialog() != DialogResult.OK) return;

        var keys = box.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0).Take(3).ToList();
        cfg.ApiKey = keys.Count > 0 ? keys[0] : "";
        cfg.ApiKeys = keys.Count > 0 ? keys : new List<string> { "", "", "" };
        if (keys.Count > 0) cfg.Enabled = true;
        engine.AI.SaveConfig(cfg);
        System.Windows.Forms.MessageBox.Show(
            keys.Count == 0
                ? "Stored API keys cleared. Provider settings remain in ai-config.json."
                : $"{keys.Count} API key(s) saved to Windows Credential Manager.",
            "MBoard", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { PipeServer.Log($"open {Path.GetFileName(path)} failed: {ex.Message}"); }
    }

    /// <summary>
    /// Tray Settings stand-in for macOS Settings → Diagnostics: marketing version + safe paths only.
    /// Never includes typed text, API keys, or document contents.
    /// </summary>
    private static void ShowDiagnostics(KeyboardEngine engine)
    {
        var logPath = Path.Combine(engine.DataDirectory, "server.log");
        var body =
            $"MBoard for Windows {UpdateChecker.CurrentVersionText}\n\n"
            + $"Data folder:\n{engine.DataDirectory}\n\n"
            + $"Diagnostics log:\n{logPath}\n\n"
            + "The log never records keystrokes, document text, or API keys.\n\n"
            + "Open the diagnostics log now?";
        var answer = System.Windows.Forms.MessageBox.Show(
            body,
            "MBoard — Diagnostics",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);
        if (answer != DialogResult.Yes) return;
        Directory.CreateDirectory(engine.DataDirectory);
        if (!File.Exists(logPath))
        {
            try { File.WriteAllText(logPath, $"# MBoard {UpdateChecker.CurrentVersionText} diagnostics log\n"); }
            catch (Exception ex) { PipeServer.Log($"create server.log failed: {ex.Message}"); }
        }
        OpenFile(logPath);
    }

    /// <summary>Draws a small "MM" / "EN" badge for the tray, like the M / E menu-bar icons on macOS.</summary>
    private static Icon ModeIcon(string label, Color background, bool busy)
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
            if (busy)
            {
                // ✦ activity dot (AI request in flight), like the macOS menu-bar badge.
                using var dot = new SolidBrush(Color.FromArgb(0xC0, 0x84, 0xFC));
                g.FillEllipse(dot, 21, 0, 11, 11);
            }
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
