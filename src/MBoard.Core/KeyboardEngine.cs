namespace MBoard.Core;

/// <summary>
/// Platform-neutral MBoard key engine (behaviour ported from mboard-mac MBoardInputController,
/// SmartSuggester, RewriteController and AutoGrammarController):
/// Burmese composition + suggestions, English observe-only suggestions with typo / contraction fixes,
/// personal learning, arithmetic, text replacements, AI Writing panel (Ctrl+Alt+R, local-first),
/// optional cloud Gemini Rewrite, Local Translate (Ctrl+Alt+L), opt-in Auto Grammar and candidate
/// navigation (Tab / Up / Down / Enter / Esc / mouse click / ←→ tabs).
/// All state is guarded by <see cref="_gate"/> because several pipe listeners, timers and AI tasks run concurrently.
/// Contract: every response's MarkedText is the full current composition.
/// Text replacement in the document only ever happens through ReplaceBefore / ExpectSelection, which the
/// TSF DLL re-verifies against the live document before it changes anything.
/// </summary>
public sealed class KeyboardEngine
{
    private const int VK_BACK = 0x08;
    private const int VK_TAB = 0x09;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_SPACE = 0x20;
    private const int VK_LEFT = 0x25;
    private const int VK_UP = 0x26;
    private const int VK_RIGHT = 0x27;
    private const int VK_DOWN = 0x28;
    private const int VK_OEM_7 = 0xDE; // ' "
    private const int VK_OEM_PLUS = 0xBB;
    private const int VK_L = 0x4C;
    private const int VK_R = 0x52;
    private const int VK_Z = 0x5A;
    private const int VK_1 = 0x31;

    private readonly object _gate = new();
    private readonly BurmeseComposition _composition = new();
    private readonly SuggestionEngine _suggestions = new();
    private readonly AISuggester _ai;
    private readonly string _dataDir;
    private readonly string _settingsPath;
    private readonly string _learnedPath;
    private readonly string _bigramPath;
    private readonly string _replacementsPath;
    private readonly string _dictionaryPath;
    private readonly string _shortcutsPath;
    private readonly string _rewriteConfigPath;

    private MBoardSettings _settings;
    private TextReplacements _replacements = new();
    private DateTime _replacementsStamp;
    private DateTime _dictionaryStamp;
    private DateTime _shortcutsStamp;
    private RewriteConfig _rewriteConfig = new();
    private DateTime _rewriteConfigStamp;

    private bool _isBurmese = true;
    /// <summary>Mac <c>oneWordEnglish</c>: one English term while still in Myanmar mode.</summary>
    private bool _oneWordEnglish;
    private string _committedPrefix = string.Empty;
    private string _englishWord = string.Empty;
    private string? _previousWord;
    private string? _beforePreviousWord;
    private string _app = "";

    private List<SuggestionItem> _currentCandidates = new();
    private int? _selectedIndex;
    private int _lastCaretX;
    private int _lastCaretY;
    private int _lastCaretHeight = 20;
    private long _generation;
    private CancellationTokenSource? _aiCts;

    // Server-injected VK_F24 "pokes": a popup click, or an Auto Grammar read / apply step.
    private SuggestionItem? _pendingClick;
    private enum Poke { None, GrammarRead, GrammarApply }
    private Poke _pendingPoke;

    // Undo for text-replacement auto expansion (Backspace right after) and for Rewrite / Grammar (Ctrl+Alt+Z).
    private (string Inserted, string Original)? _expansionUndo;
    /// <summary>Last word-level autocorrection (corrected word + separator, typed word); an immediate Backspace restores it.</summary>
    private (string Corrected, string Original)? _autocorrectUndo;
    /// <summary>Words the user reverted or kept this session: never autocorrect them again (Mac autocorrectRejected).</summary>
    private readonly HashSet<string> _autocorrectRejected = new(StringComparer.Ordinal);
    private string? _keptShortcutAt;
    private (string Inserted, string Original)? _undoSlot;

    // Rewrite / AI Writing session
    private enum RewritePhase { Idle, AwaitConfirm, Pending, Showing, WritingPanel }
    private sealed record RewriteSnapshot(string Draft, string Trailing, bool IsSelection, string App);
    private enum WritingSetup { None, NeedsDownload, Downloading }
    private RewritePhase _rewritePhase;
    private RewriteSnapshot? _rewriteSnapshot;
    private CancellationTokenSource? _rewriteCts;
    private readonly HashSet<string> _sessionConfirmedApps = new(StringComparer.OrdinalIgnoreCase);
    private LocalWritingTab _writingTab = LocalWritingTab.Improve;
    private WritingSetup _writingSetup = WritingSetup.None;
    private LocalWritingTab? _writingReopenTab;
    /// <summary>Tray / UI: Qwen model download in progress.</summary>
    public static bool IsDownloadingRewriteModel { get; set; }

    // Auto Grammar
    private long _grammarGen;
    private Timer? _grammarTimer;
    private RateLimiter _grammarLimiter = new(6);
    private readonly RecentSentences _grammarRecent = new();
    private (string Sentence, string Trailing, string Corrected, long Gen)? _grammarPending;

    // Persistence
    private Timer? _saveTimer;
    private bool _dirty;

    public bool SuggestionsEnabled
    {
        get { lock (_gate) return _settings.SuggestionsEnabled; }
        set { lock (_gate) { _settings.SuggestionsEnabled = value; SaveSettingsLocked(); if (!value) ClearCandidates(); } }
    }

    /// <summary>Fix English spelling as each word is finished (Mac "Auto-correct Spelling (English)").</summary>
    public bool EnglishAutocorrectEnabled
    {
        get { lock (_gate) return _settings.EnglishAutocorrect; }
        set { lock (_gate) { _settings.EnglishAutocorrect = value; SaveSettingsLocked(); } }
    }

    /// <summary>Optional Myanmar spelling corrections in the bar (Mac "Myanmar corrections", off by default).</summary>
    public bool MyanmarCorrectionsEnabled
    {
        get { lock (_gate) return _settings.MyanmarCorrections; }
        set { lock (_gate) { _settings.MyanmarCorrections = value; SaveSettingsLocked(); } }
    }

    public bool AutoTextReplacement
    {
        get { lock (_gate) return _settings.AutoTextReplacement; }
        set { lock (_gate) { _settings.AutoTextReplacement = value; SaveSettingsLocked(); } }
    }

    public bool LearningEnabled
    {
        get { lock (_gate) return _settings.LearningEnabled; }
        set { lock (_gate) { _settings.LearningEnabled = value; SaveSettingsLocked(); } }
    }

    public bool EngineeringDictionary
    {
        get { lock (_gate) return _settings.EngineeringDictionary; }
        set
        {
            lock (_gate)
            {
                _settings.EngineeringDictionary = value;
                SaveSettingsLocked();
                ReloadTypingOptionsIfChanged(force: true);
            }
        }
    }

    /// <summary>Temporary English word in Myanmar mode (Mac <c>mixedTyping</c>). Hotkey: Alt+Shift+Space.</summary>
    public bool MixedTyping
    {
        get { lock (_gate) return _settings.MixedTyping; }
        set { lock (_gate) { _settings.MixedTyping = value; SaveSettingsLocked(); if (!value) _oneWordEnglish = false; } }
    }

    /// <summary>Suggestion bar layout: Horizontal (default) or Vertical. Rewrite/grammar rows stay vertical.</summary>
    public string PopupLayout
    {
        get { lock (_gate) return string.IsNullOrWhiteSpace(_settings.PopupLayout) ? "Horizontal" : _settings.PopupLayout; }
        set
        {
            lock (_gate)
            {
                _settings.PopupLayout = string.Equals(value, "Vertical", StringComparison.OrdinalIgnoreCase)
                    ? "Vertical" : "Horizontal";
                SaveSettingsLocked();
            }
        }
    }

    /// <summary>Mac <c>popupSmart</c>: keep a stable X and prefer flipping above when already above.</summary>
    public bool PopupSmart
    {
        get { lock (_gate) return _settings.PopupSmart; }
        set { lock (_gate) { _settings.PopupSmart = value; SaveSettingsLocked(); } }
    }

    /// <summary>True while one-word English is active (Myanmar mode stays selected).</summary>
    public bool IsTemporaryEnglish { get { lock (_gate) return _oneWordEnglish; } }

    public bool AutoGrammarEnabled
    {
        get { lock (_gate) return RewriteCfg.AutoGrammarEnabled; }
        set
        {
            lock (_gate)
            {
                var cfg = RewriteCfg;
                cfg.AutoGrammarEnabled = value;
                if (value && cfg.AutoGrammarAllowedApps.Count == 0) cfg.AutoGrammarAllowedApps.Add("*");
                cfg.Save(_rewriteConfigPath);
                _rewriteConfigStamp = File.Exists(_rewriteConfigPath) ? File.GetLastWriteTimeUtc(_rewriteConfigPath) : default;
                if (!value) CancelGrammarLocked();
            }
        }
    }

    public bool RewriteEnabled
    {
        get { lock (_gate) return RewriteCfg.RewriteEnabled; }
        set
        {
            lock (_gate)
            {
                var cfg = RewriteCfg;
                cfg.RewriteEnabled = value;
                cfg.Save(_rewriteConfigPath);
                _rewriteConfigStamp = File.Exists(_rewriteConfigPath) ? File.GetLastWriteTimeUtc(_rewriteConfigPath) : default;
            }
        }
    }

    /// <summary>Local Translate target: <c>auto</c>, <c>en</c>, or <c>my</c>.</summary>
    public string LocalTranslationTarget
    {
        get
        {
            lock (_gate)
            {
                var t = _settings.LocalTranslationTarget;
                return t is "en" or "my" or "auto" ? t : "auto";
            }
        }
        set
        {
            lock (_gate)
            {
                _settings.LocalTranslationTarget = value is "en" or "my" ? value : "auto";
                SaveSettingsLocked();
            }
        }
    }

    public MBoardSettings Settings { get { lock (_gate) return _settings; } }
    public bool IsBurmese { get { lock (_gate) return _isBurmese; } }
    public AISuggester AI => _ai;
    public string DataDirectory => _dataDir;
    public string TextReplacementsPath => _replacementsPath;
    public string EngineeringDictionaryPath => _dictionaryPath;
    public string TextShortcutsPath => _shortcutsPath;
    public string RewriteConfigPath => _rewriteConfigPath;

    /// <summary>Raised (outside the lock is NOT guaranteed) — handlers must marshal with BeginInvoke, never block.</summary>
    public event Action<bool>? LanguageChanged;
    public event Action<IReadOnlyList<SuggestionItem>, int, int, int, int?>? CandidatesUpdated;
    /// <summary>AI / Local Translate activity for the tray indicator: "rewriting", "translating", "grammar", "done", "failed" or null (idle).</summary>
    public event Action<string?>? ActivityChanged;
    /// <summary>The user picked a "Configure AI…" row.</summary>
    public event Action? ConfigureAIRequested;

    /// <summary>Injects a key into the focused app (SendInput on Windows) — used for popup clicks and Auto Grammar.</summary>
    public Action<int>? PokeFocusedApp { get; set; }

    /// <summary>Test seam: replaces the AI request (prompt → raw model text).</summary>
    public Func<string, CancellationToken, Task<(string? Text, AISuggester.AIFailure Failure)>>? GenerateOverride { get; set; }

    private bool AIReady => GenerateOverride is not null || _ai.IsEnabled;

    private Task<(string? Text, AISuggester.AIFailure Failure)> GenerateAsync(string prompt, int maxTokens, double timeout,
                                                                              double temperature, CancellationToken ct) =>
        GenerateOverride is not null ? GenerateOverride(prompt, ct) : _ai.GenerateAsync(prompt, maxTokens, timeout, temperature, ct);

    /// <summary>Diagnostics sink (the server writes %APPDATA%\MBoard\server.log). Never receives typed text.</summary>
    public Action<string>? Logger { get; set; }

    private void Log(string message) => Logger?.Invoke(message);

    public KeyboardEngine(string? burmeseDictPath = null, string? dataDirectory = null, AISuggester? ai = null)
    {
        if (!string.IsNullOrEmpty(burmeseDictPath))
            _suggestions.LoadBurmeseDictionary(burmeseDictPath);

        _dataDir = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBoard");
        _settingsPath = Path.Combine(_dataDir, "settings.json");
        _learnedPath = Path.Combine(_dataDir, "learned-words.json");
        _bigramPath = Path.Combine(_dataDir, "learned-bigrams.json");
        _replacementsPath = Path.Combine(_dataDir, "text-replacements.txt");
        _dictionaryPath = Path.Combine(_dataDir, "engineering-dictionary.txt");
        _shortcutsPath = Path.Combine(_dataDir, "text-shortcuts.txt");
        _rewriteConfigPath = Path.Combine(_dataDir, "rewrite-config.json");
        _ai = ai ?? new AISuggester(_dataDir);

        Directory.CreateDirectory(_dataDir);
        PrivateFiles.RestrictPath(_dataDir, isDirectory: true);
        PrivateFiles.LockDown(_dataDir);

        _settings = MBoardSettings.Load(_settingsPath);
        _personal = new AIUserLearner(_dataDir, _settings.AIPersonalLearning);
        _suggestions.Personal = _personal;
        _suggestions.SetLearned(LearnedWords.Load(_learnedPath));
        _suggestions.SetBigrams(BigramStore.Load(_bigramPath));
        MigrateLegacyLearnedEnglish();
        ReloadReplacementsIfChanged();
        ReloadTypingOptionsIfChanged(force: true);
        _ = RewriteCfg;
    }

    private RewriteConfig RewriteCfg
    {
        get
        {
            try
            {
                var stamp = File.Exists(_rewriteConfigPath) ? File.GetLastWriteTimeUtc(_rewriteConfigPath) : default;
                if (stamp == default || stamp != _rewriteConfigStamp)
                {
                    _rewriteConfig = RewriteConfig.Load(_rewriteConfigPath);
                    _rewriteConfigStamp = File.Exists(_rewriteConfigPath) ? File.GetLastWriteTimeUtc(_rewriteConfigPath) : default;
                    _grammarLimiter.MaxPerMinute = _rewriteConfig.AutoGrammarMaxPerMinute;
                }
            }
            catch { }
            return _rewriteConfig;
        }
    }

    private void ReloadReplacementsIfChanged()
    {
        try
        {
            var stamp = File.Exists(_replacementsPath) ? File.GetLastWriteTimeUtc(_replacementsPath) : default;
            if (stamp == default || stamp != _replacementsStamp)
            {
                _replacements = TextReplacements.Load(_replacementsPath);
                _replacementsStamp = File.Exists(_replacementsPath) ? File.GetLastWriteTimeUtc(_replacementsPath) : default;
            }
        }
        catch { }
    }

    private void ReloadTypingOptionsIfChanged(bool force = false)
    {
        try
        {
            var dictStamp = File.Exists(_dictionaryPath) ? File.GetLastWriteTimeUtc(_dictionaryPath) : default;
            var shortStamp = File.Exists(_shortcutsPath) ? File.GetLastWriteTimeUtc(_shortcutsPath) : default;
            if (!force && dictStamp == _dictionaryStamp && shortStamp == _shortcutsStamp) return;

            var glossary = TypingOptions.LoadEntries(
                _dictionaryPath,
                seedBody: TypingOptions.DefaultEngineering,
                header: TypingOptions.DictionaryFileHeader);
            var shortcuts = TypingOptions.LoadEntries(
                _shortcutsPath,
                seedBody: "",
                header: TypingOptions.ShortcutsFileHeader);
            _suggestions.SetTypingOptions(glossary, shortcuts, _settings.EngineeringDictionary);
            _dictionaryStamp = File.Exists(_dictionaryPath) ? File.GetLastWriteTimeUtc(_dictionaryPath) : default;
            _shortcutsStamp = File.Exists(_shortcutsPath) ? File.GetLastWriteTimeUtc(_shortcutsPath) : default;
        }
        catch { }
    }

    public void ToggleLanguage()
    {
        lock (_gate)
        {
            // Any open composition is left for the app to terminate (it commits via OnCompositionTerminated).
            _composition.Clear();
            ResetWordState();
            _oneWordEnglish = false;
            _isBurmese = !_isBurmese;
            ClearCandidates();
            CancelRewriteLocked();
        }
        LanguageChanged?.Invoke(IsBurmese);
    }

    /// <summary>True when keys should be treated as English (full EN mode or temporary English word).</summary>
    private bool TypingEnglish => !_isBurmese || _oneWordEnglish;

    /// <summary>Mouse click on a popup row: remember it and poke the focused app's TSF DLL with VK_F24.</summary>
    public void AcceptByClick(SuggestionItem item)
    {
        lock (_gate)
        {
            if (!_currentCandidates.Contains(item)) return;
            _pendingClick = item;
        }
        PokeFocusedApp?.Invoke(IpcProtocol.VK_CANDIDATE_CLICK);
    }

    /// <summary>
    /// A mouse click outside the suggestion bar, or a switch to another app (Mac 0.6.x): close the bar and
    /// drop late results (AI completions, ranking refresh, Auto Grammar) until the next key. An AI Writing /
    /// Rewrite / Translate session stays open, since it is driven with the mouse as well.
    /// </summary>
    public void DismissCandidates()
    {
        lock (_gate)
        {
            if (_rewritePhase != RewritePhase.Idle) return;
            _autocorrectUndo = null;
            _expansionUndo = null;
            ForgetPrevious();
            CancelGrammarLocked();
            ClearCandidates();
        }
    }

    public KeyEventResponse HandleRequest(KeyEventRequest req)
    {
        bool languageChanged = false;
        KeyEventResponse resp;
        lock (_gate)
        {
            // Ignore empty / denormal / absurd heights (Excel (0,0) + ~0 height; off-host ghosts).
            // Keep last-good so a single bad report does not yank the bar to the mouse.
            if (req.CaretX != 0 || req.CaretY != 0)
            {
                int h = req.CaretHeight > 0 ? req.CaretHeight : 20;
                if (h >= 4 && h <= 120)
                {
                    _lastCaretX = req.CaretX;
                    _lastCaretY = req.CaretY;
                    _lastCaretHeight = h;
                }
            }
            if (!string.IsNullOrEmpty(req.App)) _app = req.App.ToLowerInvariant();
            resp = HandleLocked(req, ref languageChanged);
            // ActiveLanguage stays Myanmar during temporary English (Mac: activeLanguage unchanged).
            resp.ActiveLanguage = _isBurmese ? "my" : "en";
            resp.TemporaryEnglish = _oneWordEnglish;
            resp.HasCandidates = _currentCandidates.Count > 0;
        }
        if (languageChanged) LanguageChanged?.Invoke(resp.ActiveLanguage == "my");
        return resp;
    }

    private void ResetWordState()
    {
        _committedPrefix = string.Empty;
        _englishWord = string.Empty;
    }

    private void ShiftPrevious(string word)
    {
        _beforePreviousWord = _previousWord;
        _previousWord = word;
    }

    private void ForgetPrevious()
    {
        _previousWord = null;
        _beforePreviousWord = null;
    }

    private KeyEventResponse HandleLocked(KeyEventRequest req, ref bool languageChanged)
    {
        if (req.Action is "commit" or "deactivate" or "focus")
        {
            // The DLL ends the composition itself and keeps its text in the document,
            // so never send it back as CommitText (that would type it twice): just forget our copy.
            _composition.Clear();
            ResetWordState();
            _oneWordEnglish = false;
            _pendingClick = null;
            _expansionUndo = null;
            _autocorrectUndo = null;
            if (req.Action != "commit")
            {
                ForgetPrevious();
                _undoSlot = null;
                CancelRewriteLocked();
                CancelGrammarLocked();
            }
            ClearCandidates();
            return new KeyEventResponse { Handled = false, MarkedText = "" };
        }

        // Password / secure fields: never compose, suggest, learn, or call AI (Mac Secure Input).
        if (req.SecureField)
            return EnterSecureField();

        // Modifier keys alone must never touch the composition (pressing Shift used to commit it
        // and break stacking such as kinzi  i f F).
        if (IpcProtocol.IsModifierKey(req.VkCode))
            return Unchanged(handled: false);

        // Server poke (VK_F24): popup click or an Auto Grammar step.
        if (req.VkCode == IpcProtocol.VK_CANDIDATE_CLICK)
            return HandlePoke(req);

        _pendingClick = null;
        _pendingPoke = Poke.None;
        _grammarGen++;
        _grammarTimer?.Dispose();
        _grammarTimer = null;

        // Ctrl+Alt+R: AI Writing panel (local).  Ctrl+Alt+L: Local Translate.  Ctrl+Alt+Z: undo.
        if (req.Ctrl && req.Alt && !req.Shift && req.VkCode == VK_R)
            return StartRewrite(req);
        if (req.Ctrl && req.Alt && !req.Shift && req.VkCode == VK_L)
            return StartLocalTranslate(req);
        if (req.Ctrl && req.Alt && !req.Shift && req.VkCode == VK_Z)
            return UndoReplacement();

        // Alt+Shift+Space: temporary English word while in Myanmar (Mac ⌥⇧Space / mixedTyping).
        // Prefer Alt+Shift+Space (maps ⌥⇧Space). Windows Alt+Shift alone may switch input languages;
        // this chord includes Space and is consumed only when MBoard is the active TIP.
        if (req.VkCode == VK_SPACE && req.Alt && req.Shift && !req.Ctrl && _isBurmese && _settings.MixedTyping)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            ResetWordState();
            ForgetPrevious();
            _oneWordEnglish = !_oneWordEnglish;
            ClearCandidates();
            CancelRewriteLocked();
            return new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };
        }

        // Shift + Space toggles MM / EN mode
        if (req.VkCode == VK_SPACE && req.Shift && !req.Ctrl && !req.Alt)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            ResetWordState();
            _oneWordEnglish = false;
            _isBurmese = !_isBurmese;
            ClearCandidates();
            CancelRewriteLocked();
            languageChanged = true;
            return new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };
        }

        // Ctrl / Alt shortcuts: commit whatever is composed and let the app handle the shortcut.
        if (req.Ctrl || req.Alt)
        {
            CancelRewriteLocked();
            _oneWordEnglish = false;
            return CommitAndPassThrough();
        }

        // AI Writing panel: ←/→ tabs, digits 1–6, ↑/↓ option, Enter/Tab pick, Esc close.
        if (_rewritePhase == RewritePhase.WritingPanel)
        {
            if (req.VkCode == VK_LEFT) { SwitchWritingTab(-1); return Unchanged(handled: true); }
            if (req.VkCode == VK_RIGHT) { SwitchWritingTab(1); return Unchanged(handled: true); }
            if (req.VkCode is >= VK_1 and <= VK_1 + 5)
            {
                int digit = req.VkCode - VK_1;
                return PickWritingOption(digit, req);
            }
        }

        // Candidate popup keyboard navigation (Up / Down / Tab / Enter / Esc)
        if (_currentCandidates.Count > 0)
        {
            if (req.VkCode == VK_DOWN)
            {
                _selectedIndex = _selectedIndex.HasValue ? (_selectedIndex.Value + 1) % _currentCandidates.Count : 0;
                EmitCurrentCandidates();
                return Unchanged(handled: true);
            }
            if (req.VkCode == VK_UP)
            {
                _selectedIndex = _selectedIndex.HasValue
                    ? (_selectedIndex.Value - 1 + _currentCandidates.Count) % _currentCandidates.Count
                    : _currentCandidates.Count - 1;
                EmitCurrentCandidates();
                return Unchanged(handled: true);
            }
            if (req.VkCode == VK_TAB && !req.Shift)
                return AcceptCandidate(_currentCandidates[_selectedIndex ?? 0], req);
            if (req.VkCode == VK_RETURN && _selectedIndex.HasValue)
                return AcceptCandidate(_currentCandidates[_selectedIndex.Value], req);
            if (req.VkCode == VK_ESCAPE)
            {
                CancelRewriteLocked();
                ClearCandidates();
                return Unchanged(handled: true);
            }
        }

        // Any other key dismisses transient AI rows (rewrite variants, grammar suggestion, notices).
        if (_rewritePhase != RewritePhase.Idle) CancelRewriteLocked();
        if (_currentCandidates.Any(c => c.Kind is CandidateKind.Action or CandidateKind.RewriteVariant or CandidateKind.Grammar))
            ClearCandidates();
        _grammarPending = null;

        var response = TypingEnglish ? HandleEnglish(req) : HandleBurmese(req);
        // Space / Return / Escape end the temporary English word (Mac oneWordEnglish / resetBuffers).
        if (_oneWordEnglish && req.VkCode is VK_SPACE or VK_RETURN or VK_ESCAPE)
        {
            _oneWordEnglish = false;
            ResetWordState();
            ForgetPrevious();
            ClearCandidates();
        }
        ArmGrammarTimer(req);
        return response;
    }

    // ---------------- pokes (VK_F24)

    private KeyEventResponse HandlePoke(KeyEventRequest req)
    {
        if (_pendingClick is SuggestionItem clicked)
        {
            _pendingClick = null;
            return AcceptCandidate(clicked, req);
        }
        var poke = _pendingPoke;
        _pendingPoke = Poke.None;
        switch (poke)
        {
            case Poke.GrammarRead:
                StartGrammarCheck(req);
                return Unchanged(handled: true);
            case Poke.GrammarApply:
                return ApplyGrammar();
            default:
                return Unchanged(handled: false);
        }
    }

    // ---------------- English mode: the app types the letters itself; we only observe for suggestions.

    private KeyEventResponse HandleEnglish(KeyEventRequest req)
    {
        int vk = req.VkCode;
        bool hasContext = req.Before is not null;
        if (hasContext) _englishWord = Completions.EnglishPrefix(req.Before!);
        var autocorrectUndo = _autocorrectUndo;
        _autocorrectUndo = null;
        // Email address / URL / path being typed: no suggestions, autocorrect or learning (Mac EnglishTokenContext).
        bool technical = hasContext && EnglishAutocorrect.IsTechnicalContext(req.Before);

        if (vk == VK_BACK)
        {
            if (autocorrectUndo is { } ac && TryUndoAutocorrect(req, ac) is KeyEventResponse reverted) return reverted;
            if (TryUndoExpansion(req) is KeyEventResponse undo) return undo;
            _keptShortcutAt = null;
            if (_englishWord.Length > 0)
            {
                _englishWord = _englishWord[..^1];
                var ctx = hasContext && req.Before!.Length > 0 ? req.Before[..^1] : null;
                if (EnglishAutocorrect.IsTechnicalContext(ctx)) ClearCandidates();
                else RefreshEnglishCandidates(ctx);
            }
            else
            {
                ForgetPrevious();
                ClearCandidates();
            }
            return PassThrough();
        }
        _expansionUndo = null;

        if (vk == VK_SPACE)
        {
            if (!technical && TryAutoExpand(req) is KeyEventResponse expanded) return expanded;
            var corrected = technical ? null : TryAutocorrect(req, ' ');
            FinalizeEnglishWord(learn: !technical);
            if (technical)
            {
                // No "next word" guesses after an email / URL.
                ForgetPrevious();
                ClearCandidates();
            }
            else ShowNextWordCandidates(isBurmese: false);
            return corrected ?? PassThrough();
        }
        _keptShortcutAt = null;

        char? typed = EnglishChar(req);
        if (typed is char ch && (Completions.IsAsciiLetter(ch) || (ch == '\'' && _englishWord.Length > 0)))
        {
            _englishWord += ch;
            if (hasContext && EnglishAutocorrect.IsTechnicalContext(req.Before + ch)) ClearCandidates();
            else RefreshEnglishCandidates(hasContext ? req.Before + ch : null);
            return PassThrough();
        }

        // Anything else (Enter, punctuation, digits, arrows, Home/End …) ends the word.
        // Enter and sentence punctuation finish the word: autocorrect it first (the app then types the key).
        KeyEventResponse? fixedWord = null;
        if (!technical && (vk == VK_RETURN || (typed is char p && AutocorrectTriggers.Contains(p))))
            fixedWord = TryAutocorrect(req, vk == VK_RETURN ? null : typed);
        FinalizeEnglishWord(learn: !technical);
        ForgetPrevious();
        ClearCandidates();
        if (fixedWord is null && typed is char other && hasContext) ShowReplacementOrArithmetic(req.Before + other, req.BeforeIsStart);
        return fixedWord ?? PassThrough();
    }

    /// <summary>Keys that finish a word and trigger autocorrect (Mac: Space, Return, <c>. , ! ? ; : ) "</c>).</summary>
    private const string AutocorrectTriggers = ".,!?;:)\"";

    /// <summary>Apps where silent correction would damage code (Mac <c>noCorrection</c> default: VS Code).</summary>
    private static readonly HashSet<string> NoAutocorrectApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "code.exe", "code - insiders.exe", "cursor.exe", "devenv.exe", "windowsterminal.exe", "wt.exe",
        "powershell_ise.exe", "rider64.exe", "idea64.exe", "pycharm64.exe", "notepad++.exe", "sublime_text.exe",
    };

    /// <summary>
    /// Word-level English autocorrect when a word is finished (Mac 0.6.x <c>autocorrectEnglishWord</c>).
    /// The key itself still reaches the app (Handled = false); the DLL first replaces the typed word, and
    /// only if the document still shows exactly that word before the caret.
    /// </summary>
    private KeyEventResponse? TryAutocorrect(KeyEventRequest req, char? separator)
    {
        if (!_settings.EnglishAutocorrect || req.Before is null || NoAutocorrectApps.Contains(_app)) return null;
        var typed = Completions.EnglishPrefix(req.Before);
        if (typed.Length == 0 || typed.Length > 40) return null;
        int start = req.Before.Length - typed.Length;
        if (start > 0)
        {
            char c = req.Before[start - 1];
            // Not a whole word (we missed its start), or part of an email / URL / path.
            if (char.IsLetterOrDigit(c) || "@./\\:_#~".Contains(c)) return null;
        }
        else if (!req.BeforeIsStart) return null;
        var learned = _suggestions.Learned;
        string? fixedWord;
        try
        {
            fixedWord = EnglishAutocorrect.Correction(
                typed,
                isRejected: w => _autocorrectRejected.Contains(w),
                isKnownWord: w => learned.Contains(w, WordLanguage.English),
                spellGuess: Spell is ISpellGuesser sp ? sp.AutocorrectGuess : null);
        }
        catch (Exception ex)
        {
            Log($"autocorrect failed: {ex.Message}");
            return null;
        }
        if (fixedWord is null || fixedWord == typed) return null;
        _englishWord = fixedWord;
        // Backspace right after the separator restores the typed word (Return: newline forms differ, no undo).
        if (separator is char sep) _autocorrectUndo = (fixedWord + sep, typed);
        return new KeyEventResponse { Handled = false, CommitText = fixedWord, ReplaceBefore = typed, MarkedText = "" };
    }

    /// <summary>Backspace straight after an autocorrection: put the typed word back and drop the separator,
    /// as the Backspace would have. The word is never autocorrected again this session.</summary>
    private KeyEventResponse? TryUndoAutocorrect(KeyEventRequest req, (string Corrected, string Original) undo)
    {
        if (req.Before is null || !req.Before.EndsWith(undo.Corrected, StringComparison.Ordinal)) return null;
        _autocorrectRejected.Add(undo.Original.ToLowerInvariant());
        _englishWord = string.Empty;
        ForgetPrevious();
        ClearCandidates();
        return new KeyEventResponse { Handled = true, CommitText = undo.Original, ReplaceBefore = undo.Corrected, MarkedText = "" };
    }

    /// <summary>System spelling dictionary for autocorrect, spelling guesses and tap-to-correct.</summary>
    public ISpellGuesser? Spell
    {
        get => _suggestions.Spell;
        set => _suggestions.Spell = value;
    }

    /// <summary>The character a US-layout key produces in English mode (letters, digits and common punctuation).</summary>
    private static char? EnglishChar(KeyEventRequest req)
    {
        int vk = req.VkCode;
        if (vk >= 'A' && vk <= 'Z')
        {
            bool upper = req.Shift ^ req.CapsLock;
            return upper ? (char)vk : char.ToLowerInvariant((char)vk);
        }
        if (vk >= '0' && vk <= '9')
            return req.Shift ? ")!@#$%^&*("[vk - '0'] : (char)vk;
        if (vk >= 0x60 && vk <= 0x69) return (char)('0' + vk - 0x60); // numpad digits
        return vk switch
        {
            VK_OEM_PLUS => req.Shift ? '+' : '=',
            0xBD => req.Shift ? '_' : '-',
            0xBA => req.Shift ? ':' : ';',
            VK_OEM_7 => req.Shift ? '"' : '\'',
            0xBC => req.Shift ? '<' : ',',
            0xBE => req.Shift ? '>' : '.',
            0xBF => req.Shift ? '?' : '/',
            0xDB => req.Shift ? '{' : '[',
            0xDD => req.Shift ? '}' : ']',
            0x6A => '*', 0x6B => '+', 0x6D => '-', 0x6E => '.', 0x6F => '/',
            _ => null,
        };
    }

    private void FinalizeEnglishWord(bool learn = true)
    {
        var word = _englishWord.TrimEnd('\'');
        _englishWord = string.Empty;
        if (word.Length >= 2 && learn)
        {
            if (_settings.LearningEnabled)
            {
                _suggestions.RecordBigram(_previousWord, word);
                _suggestions.RecordWord(word, isBurmese: false, _previousWord, typed: true);
                MarkDirty();
            }
            ShiftPrevious(word);
        }
    }

    private void RefreshEnglishCandidates(string? contextBefore)
    {
        if (!_settings.SuggestionsEnabled)
        {
            ClearCandidates();
            return;
        }
        ReloadTypingOptionsIfChanged();
        var rows = new List<SuggestionItem>();
        if (contextBefore is not null) rows.AddRange(ReplacementRows(contextBefore));
        if (_englishWord.Length >= 2 || (_englishWord.Length == 1 && rows.Count > 0))
        {
            var seen = new HashSet<string>(rows.Select(r => r.Title), StringComparer.OrdinalIgnoreCase);
            foreach (var s in _suggestions.SuggestEnglish(_englishWord, _previousWord, canReplace: contextBefore is not null, limit: 5))
                if (rows.Count < 5 && seen.Add(s.Title)) rows.Add(s);
        }
        if (rows.Count == 0)
        {
            ClearCandidates();
            return;
        }
        ShowCandidates(rows);
        if (_englishWord.Length >= 3) ScheduleAIMerge(_englishWord, isBurmese: false);
    }

    private List<SuggestionItem> ReplacementRows(string before)
    {
        ReloadReplacementsIfChanged();
        if (_keptShortcutAt == before) return new List<SuggestionItem>();
        return _replacements.Matches(before)
            .Select(m => SuggestionItem.ReplaceWith(m.Replacement, m.Input, "replace"))
            .ToList();
    }

    private void ShowReplacementOrArithmetic(string before, bool atStart)
    {
        if (!_settings.SuggestionsEnabled) return;
        if (before.EndsWith('=') && ArithmeticSuggestion.TryCreate(before, atStart) is ArithmeticSuggestion math)
        {
            ShowCandidates(math.Candidates());
            return;
        }
        var rows = ReplacementRows(before);
        if (rows.Count > 0) ShowCandidates(rows);
    }

    /// <summary>Space after a text-replacement shortcut expands it (one unambiguous match only).</summary>
    private KeyEventResponse? TryAutoExpand(KeyEventRequest req)
    {
        if (!_settings.AutoTextReplacement || req.Before is null || _keptShortcutAt == req.Before) return null;
        ReloadReplacementsIfChanged();
        var matches = _replacements.Matches(req.Before);
        if (matches.Count != 1) return null;
        var (input, replacement) = matches[0];
        _englishWord = string.Empty;
        _expansionUndo = (replacement + " ", input);
        ClearCandidates();
        return new KeyEventResponse
        {
            Handled = true,
            CommitText = replacement + " ",
            ReplaceBefore = input,
            MarkedText = _composition.FinalizedText,
        };
    }

    /// <summary>Backspace right after an auto expansion restores the shortcut (and keeps it unexpanded).</summary>
    private KeyEventResponse? TryUndoExpansion(KeyEventRequest req)
    {
        if (_expansionUndo is not (string inserted, string original)) return null;
        _expansionUndo = null;
        if (req.Before is null || !req.Before.EndsWith(inserted, StringComparison.Ordinal)) return null;
        _keptShortcutAt = req.Before[..^inserted.Length] + original;
        ClearCandidates();
        return new KeyEventResponse { Handled = true, CommitText = original, ReplaceBefore = inserted, MarkedText = "" };
    }

    private void ShowNextWordCandidates(bool isBurmese)
    {
        if (!_settings.SuggestionsEnabled || string.IsNullOrEmpty(_previousWord))
        {
            ClearCandidates();
            return;
        }
        ShowCandidates(_suggestions.SuggestNextWord(_previousWord, isBurmese, _beforePreviousWord, limit: 5));
    }

    // ---------------- Burmese mode

    private KeyEventResponse HandleBurmese(KeyEventRequest req)
    {
        _expansionUndo = null;
        if (req.VkCode == VK_BACK)
        {
            if (!_composition.IsEmpty)
            {
                _composition.Backspace();
                RefreshBurmeseCandidates(req.Before);
                return Unchanged(handled: true);
            }
            _committedPrefix = _committedPrefix.Length > 0 ? _committedPrefix[..^1] : string.Empty;
            var ctx = req.Before is { Length: > 0 } b ? b[..^1] : null;
            if ((ctx ?? _committedPrefix).Length > 0) RefreshBurmeseCandidates(ctx); else ClearCandidates();
            return PassThrough();
        }

        if (req.VkCode is VK_SPACE or VK_RETURN or VK_TAB or VK_ESCAPE)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            var word = CurrentBurmeseWord(req.Before, pending);
            if (!string.IsNullOrEmpty(word))
            {
                if (_settings.LearningEnabled)
                {
                    _suggestions.RecordBigram(_previousWord, word);
                    _suggestions.RecordWord(word, isBurmese: true, _previousWord, typed: true);
                    MarkDirty();
                }
                ShiftPrevious(word);
            }
            _committedPrefix = string.Empty;
            ClearCandidates();
            if (req.VkCode == VK_SPACE && !string.IsNullOrEmpty(word)) ShowNextWordCandidates(isBurmese: true);
            return new KeyEventResponse { Handled = false, CommitText = pending, MarkedText = "" };
        }

        var mapped = PyidaungsuKeyMap.Map(req.VkCode, req.Shift);
        if (mapped is null)
        {
            ForgetPrevious();
            return CommitAndPassThrough();
        }

        string? commit = null;
        switch (mapped.Value.Kind)
        {
            case KeyOutputKind.Composable:
                if (_composition.StartsNewSegment(mapped.Value.Value))
                {
                    commit = _composition.FinalizedText;
                    _committedPrefix += commit;
                    _composition.Clear();
                }
                _composition.Append(mapped.Value.Value);
                RefreshBurmeseCandidates(req.Before is null ? null : req.Before + commit);
                return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = _composition.FinalizedText };

            case KeyOutputKind.DesktopM:
                _composition.AppendDesktopM();
                RefreshBurmeseCandidates(req.Before);
                return Unchanged(handled: true);

            case KeyOutputKind.Literal:
                commit = _composition.FinalizedText + mapped.Value.Value;
                _composition.Clear();
                _committedPrefix = string.Empty;
                ClearCandidates();
                if (req.Before is not null) ShowReplacementOrArithmetic(req.Before + commit, req.BeforeIsStart);
                return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = "" };
        }

        return Unchanged(handled: false);
    }

    /// <summary>The unspaced Myanmar run ending at the caret (document text when the app shares it).</summary>
    private string CurrentBurmeseWord(string? before, string pending)
    {
        if (before is null) return _committedPrefix + pending;
        int i = before.Length;
        while (i > 0 && before.Length - i < 48 && Completions.IsMyanmar(before[i - 1])) i--;
        return before[i..] + pending;
    }

    private void RefreshBurmeseCandidates(string? before)
    {
        if (!_settings.SuggestionsEnabled)
        {
            ClearCandidates();
            return;
        }
        var full = (before ?? _committedPrefix) + _composition.FinalizedText;
        if (string.IsNullOrEmpty(full) || !Completions.IsMyanmar(full[^1]))
        {
            ClearCandidates();
            return;
        }
        var word = CurrentBurmeseWord(before, _composition.FinalizedText);
        var rows = _suggestions.SuggestBurmese(full, _previousWord, limit: 5);
        // Optional Myanmar spelling fix first (Mac 0.6.0 myCorrections, off by default): replaces the run.
        if (_settings.MyanmarCorrections && before is not null && MyanmarCorrection.Fix(word) is string fixedWord)
            rows = new[] { SuggestionItem.ReplaceWith(fixedWord, word, "fix") }
                .Concat(rows.Where(r => r.Title != fixedWord).Take(4)).ToList();
        ShowCandidates(rows);
        if (word.Length > 0) ScheduleAIMerge(word, isBurmese: true);
    }

    // ---------------- accepting candidates

    private KeyEventResponse AcceptCandidate(SuggestionItem chosen, KeyEventRequest req)
    {
        switch (chosen.Kind)
        {
            case CandidateKind.Action:
                return RunAction(chosen.ActionId ?? "dismiss", req);
            case CandidateKind.RewriteVariant:
                return InsertRewriteVariant(chosen);
            case CandidateKind.Grammar:
                return ApplyGrammar();
        }

        if (chosen.Kind == CandidateKind.Keep && chosen.Replace is string kept)
        {
            // "Keep" row: the typed spelling is intended. Insert nothing, stop autocorrect from
            // changing it and learn it (Mac keepSpelling).
            ClearCandidates();
            _autocorrectRejected.Add(kept.ToLowerInvariant());
            if (_settings.LearningEnabled && LooksLikeWord(kept))
            {
                _suggestions.RecordWord(kept, isBurmese: false, _previousWord, typed: false);
                MarkDirty();
            }
            return Unchanged(handled: true);
        }

        var pending = _composition.FinalizedText;
        _composition.Clear();
        ResetWordState();
        ClearCandidates();

        bool typingEnglish = TypingEnglish;
        if (chosen.Kind == CandidateKind.Replace && chosen.Replace is string input)
        {
            // Mac shortcuts: accept without learning / previous-word context.
            if (!chosen.IsShortcut && typingEnglish && LooksLikeWord(chosen.Title) && _settings.LearningEnabled)
            {
                _suggestions.RecordWord(chosen.Title, isBurmese: false, _previousWord, typed: false);
                MarkDirty();
            }
            return new KeyEventResponse
            {
                Handled = true,
                CommitText = chosen.Title,
                // A pending composition is ended (kept) by the DLL before it verifies the text.
                ReplaceBefore = input,
                MarkedText = "",
            };
        }

        var commit = pending + chosen.Suffix;
        if (chosen.IsShortcut)
        {
            return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = "" };
        }
        if (_settings.LearningEnabled)
        {
            _suggestions.RecordBigram(_previousWord, chosen.Title);
            _suggestions.RecordWord(chosen.Title, isBurmese: !typingEnglish, _previousWord, typed: false);
            MarkDirty();
        }
        ShiftPrevious(chosen.Title);
        // Burmese is unspaced: offer the next word right away. English waits for Space.
        if (_isBurmese && !_oneWordEnglish) ShowNextWordCandidates(isBurmese: true);
        return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = "" };
    }

    private static bool LooksLikeWord(string s) => s.Length >= 2 && s.All(c => Completions.IsAsciiLetter(c) || c == '\'');

    private KeyEventResponse RunAction(string actionId, KeyEventRequest req)
    {
        switch (actionId)
        {
            case "confirm-app" when _rewritePhase == RewritePhase.AwaitConfirm && _rewriteSnapshot is RewriteSnapshot snap:
                if (RewriteCfg.IsBrowser(snap.App)) _sessionConfirmedApps.Add(snap.App);
                else if (!_settings.RewriteConfirmedApps.Contains(snap.App, StringComparer.OrdinalIgnoreCase))
                {
                    _settings.RewriteConfirmedApps.Add(snap.App);
                    SaveSettingsLocked();
                }
                BeginCloudRewrite(snap);
                return Unchanged(handled: true);
            case "confirm-writing" when _rewritePhase == RewritePhase.AwaitConfirm && _rewriteSnapshot is RewriteSnapshot writingSnap:
                if (RewriteCfg.IsBrowser(writingSnap.App)) _sessionConfirmedApps.Add(writingSnap.App);
                else if (!_settings.RewriteConfirmedApps.Contains(writingSnap.App, StringComparer.OrdinalIgnoreCase))
                {
                    _settings.RewriteConfirmedApps.Add(writingSnap.App);
                    SaveSettingsLocked();
                }
                ShowWritingPanel(writingSnap, LocalWritingTab.Improve);
                return Unchanged(handled: true);
            case "writing-noop":
                return Unchanged(handled: true);
            case "configure":
                CancelRewriteLocked();
                ClearCandidates();
                ThreadPool.QueueUserWorkItem(_ => ConfigureAIRequested?.Invoke());
                return Unchanged(handled: true);
            case "local-back" when _rewriteSnapshot is RewriteSnapshot backSnap:
                ShowWritingPanel(backSnap, _writingReopenTab ?? LocalWritingTab.Improve);
                return Unchanged(handled: true);
            case "writing-setup-download":
                CancelRewriteLocked();
                ClearCandidates();
                ThreadPool.QueueUserWorkItem(_ => RewriteSetupRequested?.Invoke(true));
                return Unchanged(handled: true);
            case "writing-setup-skip":
                CancelRewriteLocked();
                ClearCandidates();
                return Unchanged(handled: true);
            default:
                if (actionId.StartsWith("writing-pick-", StringComparison.Ordinal)
                    && int.TryParse(actionId["writing-pick-".Length..], out int pick))
                    return PickWritingOption(pick, req);
                if (actionId.StartsWith("writing-tab-", StringComparison.Ordinal)
                    && int.TryParse(actionId["writing-tab-".Length..], out int tabIdx)
                    && tabIdx >= 0 && tabIdx < LocalWritingActions.AllTabs.Count)
                {
                    _writingTab = LocalWritingActions.AllTabs[tabIdx];
                    EmitWritingPanel();
                    return Unchanged(handled: true);
                }
                CancelRewriteLocked();
                ClearCandidates();
                return Unchanged(handled: true);
        }
    }

    /// <summary>Tray: open Local Models setup for Qwen download.</summary>
    public event Action<bool>? RewriteSetupRequested;

    // ---------------- Local Translate (Ctrl+Alt+L) — offline, no cloud

    private KeyEventResponse StartLocalTranslate(KeyEventRequest req)
    {
        CancelRewriteLocked();
        CancelGrammarLocked();
        var pending = _composition.FinalizedText;
        _composition.Clear();
        ResetWordState();
        var resp = new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };

        if (!LocalTranslation.Ready)
        {
            ShowError(LocalTranslation.NotReadyMessage);
            return resp;
        }

        RewriteSnapshot snapshot;
        if (!string.IsNullOrEmpty(req.Selection))
        {
            snapshot = new RewriteSnapshot(req.Selection, "", IsSelection: true, _app);
        }
        else if (req.Before is null)
        {
            ShowError("Select the text first, then press Ctrl+Alt+L");
            return resp;
        }
        else
        {
            var source = req.Before + pending;
            int nl = source.LastIndexOfAny(new[] { '\n', '\r', '\u2029', '\u2028' });
            if (nl < 0 && !req.BeforeIsStart && source.Length >= 1000)
            {
                ShowError(LocalTranslation.TooLongMessage);
                return resp;
            }
            var paragraph = source[(nl + 1)..];
            var core = paragraph.TrimEnd();
            var trailing = paragraph[core.Length..];
            core = core.TrimStart();
            snapshot = new RewriteSnapshot(core, trailing, IsSelection: false, _app);
        }

        if (snapshot.Draft.Trim().Length == 0)
        {
            ShowError("Nothing to translate");
            return resp;
        }

        BeginLocalTranslate(snapshot);
        return resp;
    }

    /// <summary>Tray / menu entry for Local Translate (uses last document poke context via empty selection).</summary>
    public void RequestLocalTranslate()
    {
        // Engine-driven path expects a key event with selection/before; tray uses a status message.
        lock (_gate)
        {
            if (!LocalTranslation.Ready)
            {
                ShowError(LocalTranslation.NotReadyMessage);
                return;
            }
            ShowCandidates(new List<SuggestionItem>
            {
                SuggestionItem.ActionRow("Select text, then press Ctrl+Alt+L", "dismiss"),
            });
        }
    }

    private void BeginLocalTranslate(RewriteSnapshot snap)
    {
        var configured = LocalTranslationTarget;
        var target = LocalTranslation.TargetFor(snap.Draft, configured == "auto" ? null : configured);
        _rewritePhase = RewritePhase.Pending;
        _rewriteSnapshot = snap;
        ShowCandidates(new List<SuggestionItem>
        {
            SuggestionItem.ActionRow($"Translate → {(target == "my" ? "Myanmar" : "English")}…  (Esc cancels)", "dismiss"),
        });
        ActivityChanged?.Invoke("translating");
        Log("local-translate: start");

        var cts = new CancellationTokenSource();
        _rewriteCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await LocalTranslation.TranslateAsync(snap.Draft, target, cts.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (cts.IsCancellationRequested || _rewriteCts != cts || _rewritePhase != RewritePhase.Pending) return;
                    _rewritePhase = RewritePhase.Showing;
                    ShowCandidates(new List<SuggestionItem>
                    {
                        new(result, result, IsAI: true) { Kind = CandidateKind.RewriteVariant, Label = "Translate ⇥" },
                    }, selected: 0);
                    ActivityChanged?.Invoke("done");
                    Log("local-translate: ready");
                }
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    if (_rewriteCts == cts) { _rewritePhase = RewritePhase.Idle; ActivityChanged?.Invoke(null); }
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (cts.IsCancellationRequested || _rewriteCts != cts || _rewritePhase != RewritePhase.Pending) return;
                    _rewritePhase = RewritePhase.Idle;
                    var msg = ex is LocalTranslationException lt ? lt.Message : LocalTranslation.TranslateFailedMessage;
                    ShowError(msg);
                    ActivityChanged?.Invoke("failed");
                    Log($"local-translate: failed ({msg})");
                }
            }
        });
    }

    // ---------------- AI Writing panel (Ctrl+Alt+R) — local-first; cloud is optional tray path

    private KeyEventResponse StartRewrite(KeyEventRequest req) => StartWritingPanel(req);

    /// <summary>Tray / tests: hint for AI Writing hotkey.</summary>
    public void RequestAiWriting()
    {
        lock (_gate)
        {
            ShowCandidates(new List<SuggestionItem>
            {
                SuggestionItem.ActionRow("Select text, then press Ctrl+Alt+R", "dismiss"),
            });
        }
    }

    /// <summary>Optional cloud Gemini Rewrite (not the default Ctrl+Alt+R path).</summary>
    public KeyEventResponse StartCloudRewrite(KeyEventRequest req)
    {
        CancelRewriteLocked();
        CancelGrammarLocked();
        var pending = _composition.FinalizedText;
        _composition.Clear();
        ResetWordState();
        var resp = new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };
        var cfg = RewriteCfg;
        var app = _app;

        if (!cfg.RewriteEnabled)
        {
            ShowError("Cloud AI Rewrite is off — enable it from the tray menu");
            return resp;
        }
        if (!AIReady)
        {
            ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow("AI key missing — Configure AI…", "configure") });
            return resp;
        }
        if (!cfg.IsRewriteAllowed(app))
        {
            ShowError("Rewrite not enabled for this app");
            return resp;
        }

        if (!TryBuildRewriteSnapshot(req, pending, cfg, app, out var snapshot, out var err))
        {
            ShowError(err!);
            return resp;
        }

        bool confirmed = _sessionConfirmedApps.Contains(app)
                         || (!cfg.IsBrowser(app) && _settings.RewriteConfirmedApps.Contains(app, StringComparer.OrdinalIgnoreCase));
        _rewriteSnapshot = snapshot;
        if (!confirmed)
        {
            _rewritePhase = RewritePhase.AwaitConfirm;
            var name = string.IsNullOrEmpty(app) ? "this app" : app;
            var label = cfg.IsBrowser(app)
                ? $"Allow cloud AI Rewrite in {name} this session? (Tab)"
                : $"Allow cloud AI Rewrite in {name}? (Tab)";
            ShowCandidates(new List<SuggestionItem>
            {
                SuggestionItem.ActionRow(label, "confirm-app"),
                SuggestionItem.ActionRow("Esc cancels", "dismiss"),
            });
            return resp;
        }

        BeginCloudRewrite(snapshot);
        return resp;
    }

    private KeyEventResponse StartWritingPanel(KeyEventRequest req)
    {
        CancelRewriteLocked();
        CancelGrammarLocked();
        var pending = _composition.FinalizedText;
        _composition.Clear();
        ResetWordState();
        var resp = new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };
        var cfg = RewriteCfg;
        var app = _app;

        if (!cfg.RewriteEnabled)
        {
            ShowError("AI Writing is off — enable it from the tray menu");
            return resp;
        }
        if (!cfg.IsRewriteAllowed(app))
        {
            ShowError("AI Writing not enabled for this app");
            return resp;
        }

        if (!TryBuildRewriteSnapshot(req, pending, cfg, app, out var snapshot, out var err))
        {
            ShowError(err!);
            return resp;
        }

        var reason = RewriteMasking.BlockReason(snapshot.Draft, cfg.MaxSourceScalars);
        if (reason != RewriteBlockReason.None)
        {
            ShowError(reason switch
            {
                RewriteBlockReason.Empty => "Nothing to rewrite",
                RewriteBlockReason.TooLong => $"Draft too long (max {cfg.MaxSourceScalars} chars)",
                RewriteBlockReason.HandleOrUrl => "Remove @ / links, then retry",
                RewriteBlockReason.Path => "Remove file paths, then retry",
                _ => "Looks like a secret — Rewrite disabled",
            });
            return resp;
        }

        bool confirmed = _sessionConfirmedApps.Contains(app)
                         || (!cfg.IsBrowser(app) && _settings.RewriteConfirmedApps.Contains(app, StringComparer.OrdinalIgnoreCase));
        _rewriteSnapshot = snapshot;
        if (!confirmed)
        {
            _rewritePhase = RewritePhase.AwaitConfirm;
            var name = string.IsNullOrEmpty(app) ? "this app" : app;
            var label = cfg.IsBrowser(app)
                ? $"Allow AI Writing in {name} this session? (Tab)"
                : $"Allow AI Writing in {name}? (Tab)";
            ShowCandidates(new List<SuggestionItem>
            {
                SuggestionItem.ActionRow(label, "confirm-writing"),
                SuggestionItem.ActionRow("Esc cancels", "dismiss"),
            });
            return resp;
        }

        ShowWritingPanel(snapshot, LocalWritingTab.Improve);
        return resp;
    }

    private bool TryBuildRewriteSnapshot(
        KeyEventRequest req, string pending, RewriteConfig cfg, string app,
        out RewriteSnapshot snapshot, out string? error)
    {
        snapshot = null!;
        error = null;
        if (!string.IsNullOrEmpty(req.Selection))
        {
            snapshot = new RewriteSnapshot(req.Selection, "", IsSelection: true, app);
        }
        else if (req.Before is null)
        {
            error = "Select the text first, then press Ctrl+Alt+R";
            return false;
        }
        else
        {
            var source = req.Before + pending;
            int nl = source.LastIndexOfAny(new[] { '\n', '\r', '\u2029', '\u2028' });
            if (nl < 0 && !req.BeforeIsStart && source.Length >= 1000)
            {
                error = $"Draft too long (max {cfg.MaxSourceScalars} chars)";
                return false;
            }
            var paragraph = source[(nl + 1)..];
            var core = paragraph.TrimEnd();
            var trailing = paragraph[core.Length..];
            core = core.TrimStart();
            snapshot = new RewriteSnapshot(core, trailing, IsSelection: false, app);
        }

        if (snapshot.Draft.Trim().Length == 0)
        {
            error = "Nothing to rewrite";
            return false;
        }
        return true;
    }

    private void ShowWritingPanel(RewriteSnapshot snap, LocalWritingTab tab)
    {
        _rewriteSnapshot = snap;
        _rewritePhase = RewritePhase.WritingPanel;
        _writingTab = tab;
        _writingReopenTab = tab;
        if (LocalRewrite.QwenReady || LocalRewrite.OllamaSeen) _writingSetup = WritingSetup.None;
        else if (IsDownloadingRewriteModel) _writingSetup = WritingSetup.Downloading;
        else _writingSetup = WritingSetup.NeedsDownload;
        EmitWritingPanel();
        _ = Task.Run(async () =>
        {
            var seen = await LocalRewrite.OllamaReachableAsync().ConfigureAwait(false);
            LocalRewrite.OllamaSeen = seen;
        });
    }

    private void EmitWritingPanel()
    {
        var rows = new List<SuggestionItem>
        {
            SuggestionItem.ActionRow(
                $"{_writingTab.Title()} · ←/→ tabs · Esc close · on this PC",
                "writing-noop"),
        };

        bool needsSetup = _writingSetup != WritingSetup.None && _writingTab != LocalWritingTab.Translate;
        if (needsSetup)
        {
            switch (_writingSetup)
            {
                case WritingSetup.NeedsDownload:
                    rows.Add(SuggestionItem.ActionRow("Download Qwen 4B (2.5 GB) for offline AI Writing", "writing-setup-download"));
                    rows.Add(SuggestionItem.ActionRow("Skip", "writing-setup-skip"));
                    break;
                case WritingSetup.Downloading:
                    rows.Add(SuggestionItem.ActionRow("Downloading Qwen 4B… see tray → Local Models", "dismiss"));
                    break;
                case WritingSetup.None:
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
        else
        {
            var actions = _writingTab.Actions();
            for (int i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                rows.Add(SuggestionItem.ActionRow($"{i + 1}  {a.Title()}", $"writing-pick-{i}"));
            }
        }

        ShowCandidates(rows, selected: Math.Min(1, rows.Count - 1));
    }

    private void SwitchWritingTab(int delta)
    {
        var all = LocalWritingActions.AllTabs;
        int i = all.ToList().IndexOf(_writingTab);
        if (i < 0) i = 0;
        _writingTab = all[(i + delta + all.Count) % all.Count];
        EmitWritingPanel();
    }

    private KeyEventResponse PickWritingOption(int index, KeyEventRequest req)
    {
        if (_rewritePhase != RewritePhase.WritingPanel || _rewriteSnapshot is not RewriteSnapshot snap)
            return Unchanged(handled: true);

        bool needsSetup = _writingSetup != WritingSetup.None && _writingTab != LocalWritingTab.Translate;
        if (needsSetup)
        {
            if (_writingSetup == WritingSetup.NeedsDownload && index == 0)
                return RunAction("writing-setup-download", req);
            return RunAction("writing-setup-skip", req);
        }

        var actions = _writingTab.Actions();
        if (index < 0 || index >= actions.Count) return Unchanged(handled: true);
        RunLocalWriting(actions[index], snap);
        return Unchanged(handled: true);
    }

    private void RunLocalWriting(LocalWritingAction action, RewriteSnapshot snap)
    {
        _writingReopenTab = action.Tab();
        if (action.IsTranslation() && !LocalTranslation.Ready)
        {
            _rewritePhase = RewritePhase.Showing;
            ShowCandidates(new List<SuggestionItem>
            {
                SuggestionItem.ActionRow(LocalTranslation.NotReadyMessage, "dismiss"),
                SuggestionItem.ActionRow("← More options", "local-back"),
            });
            return;
        }

        _rewritePhase = RewritePhase.Pending;
        _rewriteSnapshot = snap;
        var working = action == LocalWritingAction.Grammar ? "Checking English grammar on this PC…"
            : action.IsTranslation() ? "Translating on this PC…" : $"{action.ResultLabel()} on this PC…";
        ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow(working, "dismiss") });
        ActivityChanged?.Invoke(action.IsTranslation() ? "translating" : "rewriting");
        Log($"ai-writing: {action}");

        var configured = LocalTranslationTarget;
        var target = action.TranslationTarget()
            ?? LocalTranslation.TargetFor(snap.Draft, configured == "auto" ? null : configured);

        var cts = new CancellationTokenSource();
        _rewriteCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                string result;
                IReadOnlyList<string> warnings = Array.Empty<string>();
                var engineName = "";
                if (action.IsTranslation())
                {
                    result = await LocalTranslation.TranslateAsync(snap.Draft, target, cts.Token).ConfigureAwait(false);
                }
                else
                {
                    var edit = await LocalGrammar.EditAsync(snap.Draft, action, cts.Token).ConfigureAwait(false);
                    result = edit.Text;
                    warnings = edit.Warnings;
                    engineName = edit.Engine.ShortLabel();
                }

                lock (_gate)
                {
                    if (cts.IsCancellationRequested || _rewriteCts != cts || _rewritePhase != RewritePhase.Pending) return;
                    var back = new List<SuggestionItem> { SuggestionItem.ActionRow("← More options", "local-back") };
                    if (!action.IsTranslation() && result == snap.Draft.Trim())
                    {
                        _rewritePhase = RewritePhase.Showing;
                        var msg = action == LocalWritingAction.Grammar
                            ? "No grammar corrections suggested"
                            : "No changes suggested";
                        ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow(msg, "dismiss") }
                            .Concat(back).ToList());
                        ActivityChanged?.Invoke("done");
                        return;
                    }

                    _rewritePhase = RewritePhase.Showing;
                    var baseLabel = action.IsTranslation() ? "Local" : action.ShortTitle();
                    var tone = engineName.Length == 0 ? baseLabel : baseLabel + " · " + engineName;
                    var rows = new List<SuggestionItem>
                    {
                        new(result, result, IsAI: true) { Kind = CandidateKind.RewriteVariant, Label = tone + " ⇥" },
                    };
                    foreach (var w in warnings)
                        rows.Add(SuggestionItem.ActionRow(w, "dismiss"));
                    rows.AddRange(back);
                    ShowCandidates(rows, selected: 0);
                    ActivityChanged?.Invoke("done");
                    Log("ai-writing: ready");
                }
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    if (_rewriteCts == cts) { _rewritePhase = RewritePhase.Idle; ActivityChanged?.Invoke(null); }
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (cts.IsCancellationRequested || _rewriteCts != cts || _rewritePhase != RewritePhase.Pending) return;
                    _rewritePhase = RewritePhase.Showing;
                    var msg = ex.Message;
                    if (string.IsNullOrWhiteSpace(msg)) msg = LocalRewrite.SetupMessage;
                    ShowCandidates(new List<SuggestionItem>
                    {
                        SuggestionItem.ActionRow(msg, "dismiss"),
                        SuggestionItem.ActionRow("← More options", "local-back"),
                    });
                    ActivityChanged?.Invoke("failed");
                    Log($"ai-writing: failed ({msg})");
                    if (!action.IsTranslation() && msg == LocalRewrite.SetupMessage)
                        ThreadPool.QueueUserWorkItem(_ => RewriteSetupRequested?.Invoke(false));
                }
            }
        });
    }

    private void ShowError(string message)
    {
        ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow(message, "dismiss") });
        ActivityChanged?.Invoke("failed");
    }

    private void BeginCloudRewrite(RewriteSnapshot snap)
    {
        var cfg = RewriteCfg;
        var reason = RewriteMasking.BlockReason(snap.Draft, cfg.MaxSourceScalars);
        if (reason != RewriteBlockReason.None)
        {
            _rewritePhase = RewritePhase.Idle;
            ShowError(reason switch
            {
                RewriteBlockReason.Empty => "Nothing to rewrite",
                RewriteBlockReason.TooLong => $"Draft too long (max {cfg.MaxSourceScalars} chars)",
                RewriteBlockReason.HandleOrUrl => "Remove @ / links, then retry",
                RewriteBlockReason.Path => "Remove file paths, then retry",
                _ => "Looks like a secret — Rewrite disabled",
            });
            return;
        }

        var mask = RewriteMasking.Mask(snap.Draft, cfg.CustomMaskTerms);
        bool targetEnglish = RewriteMasking.PrefersEnglishTarget(snap.Draft);
        var prompt = RewritePrompt.Build(mask.Masked, targetEnglish ? "English" : "same-as-source", cfg.IsFormal);
        _rewritePhase = RewritePhase.Pending;
        _rewriteSnapshot = snap;
        ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow("✦ Rewriting…  (Esc cancels)", "dismiss") });
        ActivityChanged?.Invoke("rewriting");
        Log("rewrite: request sent");

        var cts = new CancellationTokenSource();
        _rewriteCts = cts;
        _ = Task.Run(async () =>
        {
            var (text, failure) = await GenerateAsync(prompt, cfg.MaxTokens, cfg.RequestTimeoutSeconds, 0.4, cts.Token);
            lock (_gate)
            {
                if (cts.IsCancellationRequested || _rewriteCts != cts || _rewritePhase != RewritePhase.Pending) return;
                if (text is null)
                {
                    _rewritePhase = RewritePhase.Idle;
                    Log($"rewrite: failed ({failure})");
                    if (failure is AISuggester.AIFailure.MissingKey or AISuggester.AIFailure.KeyRejected or AISuggester.AIFailure.Quota)
                        ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow(AISuggester.FailureMessage(failure), "configure") });
                    else ShowError(AISuggester.FailureMessage(failure));
                    ActivityChanged?.Invoke("failed");
                    return;
                }
                var rows = BuildRewriteRows(text, snap.Draft, mask, out bool badResponse);
                if (rows.Count == 0)
                {
                    _rewritePhase = RewritePhase.Idle;
                    ShowError(badResponse ? "Rewrite failed — try again" : "Rewrite failed — placeholders mismatch");
                    return;
                }
                _rewritePhase = RewritePhase.Showing;
                ShowCandidates(rows, selected: 0);
                ActivityChanged?.Invoke("done");
                Log($"rewrite: {rows.Count} variants");
            }
        });
    }

    private static List<SuggestionItem> BuildRewriteRows(string raw, string draft, MaskResult mask, out bool badResponse)
    {
        badResponse = false;
        var rows = new List<SuggestionItem>();
        if (RewriteResponseParser.Parse(raw) is not RewriteVariants parsed)
        {
            badResponse = true;
            return rows;
        }
        foreach (var (tone, text) in RewriteResponseParser.CollapseDuplicates(parsed))
        {
            if (!RewriteMasking.IsAcceptableVariant(text, mask.Masked))
            {
                if (RewriteMasking.LooksLikeZawgyi(text) || RewriteMasking.ExceedsRunawayLength(text, mask.Masked)) badResponse = true;
                continue;
            }
            // Put the user's own numbers / times back exactly as typed (mac re-rendered English drafts with ၀-၉ digits).
            if (AutoGrammar.Restore(text, draft, mask) is string unmasked)
                rows.Add(new SuggestionItem(unmasked, unmasked, IsAI: true) { Kind = CandidateKind.RewriteVariant, Label = tone });
        }
        return rows;
    }

    private KeyEventResponse InsertRewriteVariant(SuggestionItem chosen)
    {
        var snap = _rewriteSnapshot;
        CancelRewriteLocked();
        ClearCandidates();
        ActivityChanged?.Invoke(null);
        if (snap is null) return Unchanged(handled: true);
        ResetWordState();
        if (snap.IsSelection)
        {
            _undoSlot = (chosen.Title, snap.Draft);
            return new KeyEventResponse { Handled = true, CommitText = chosen.Title, ExpectSelection = snap.Draft, MarkedText = "" };
        }
        _undoSlot = (chosen.Title + snap.Trailing, snap.Draft + snap.Trailing);
        return new KeyEventResponse
        {
            Handled = true,
            CommitText = chosen.Title + snap.Trailing,
            ReplaceBefore = snap.Draft + snap.Trailing,
            MarkedText = "",
        };
    }

    private KeyEventResponse UndoReplacement()
    {
        CancelRewriteLocked();
        if (_undoSlot is not (string inserted, string original))
            return CommitAndPassThrough();
        _undoSlot = null;
        var pending = _composition.FinalizedText;
        _composition.Clear();
        ResetWordState();
        ClearCandidates();
        if (pending.Length > 0) return new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };
        return new KeyEventResponse { Handled = true, CommitText = original, ReplaceBefore = inserted, MarkedText = "" };
    }

    private void CancelRewriteLocked()
    {
        _rewriteCts?.Cancel();
        _rewriteCts = null;
        if (_rewritePhase != RewritePhase.Idle) ActivityChanged?.Invoke(null);
        _rewritePhase = RewritePhase.Idle;
        _rewriteSnapshot = null;
    }

    // ---------------- Auto Grammar (opt-in, per app)

    private static bool IsTypingKey(int vk) =>
        (vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9') || vk == VK_SPACE || vk == VK_BACK
        || (vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xDE) || (vk >= 0x60 && vk <= 0x6F);

    /// <summary>
    /// Mac AutoGrammarController.fire <c>isTyping</c>: never start Auto Grammar while a word is
    /// still being composed, an English prefix is open, or a non-grammar suggestion bar is up.
    /// </summary>
    private bool IsTypingForGrammar()
    {
        if (!_composition.IsEmpty || _englishWord.Length > 0) return true;
        if (_currentCandidates.Count == 0) return false;
        // Word / rewrite / action rows mean the user is mid-choice. Grammar rows alone are ours.
        return _currentCandidates.Any(c => c.Kind != CandidateKind.Grammar);
    }

    private void ArmGrammarTimer(KeyEventRequest req)
    {
        var cfg = RewriteCfg;
        if (!cfg.IsAutoGrammarAllowed(_app) || !IsTypingKey(req.VkCode) || !AIReady) return;
        long gen = _grammarGen;
        var app = _app;
        _grammarTimer?.Dispose();
        _grammarTimer = new Timer(_ =>
        {
            lock (_gate)
            {
                if (gen != _grammarGen || app != _app || _rewritePhase != RewritePhase.Idle) return;
                if (IsTypingForGrammar()) return;
                _pendingPoke = Poke.GrammarRead;
            }
            PokeFocusedApp?.Invoke(IpcProtocol.VK_CANDIDATE_CLICK);
        }, null, Math.Max(500, cfg.AutoGrammarIdleMs), Timeout.Infinite);
    }

    /// <summary>Last Auto Grammar outcome, for the tray status line (Mac AutoGrammarController.lastResult).</summary>
    private string? _grammarLastResult;
    private void NoteGrammar(string result) => _grammarLastResult = result;

    /// <summary>
    /// One tray-menu line saying what Auto Grammar does in the current app right now
    /// (Mac 0.6.x <c>statusLine</c>): off, not allowed here, needs an AI key, or the last check's result.
    /// </summary>
    public string AutoGrammarStatus
    {
        get
        {
            lock (_gate)
            {
                var cfg = RewriteCfg;
                if (!cfg.AutoGrammarEnabled) return "Status: off";
                if (string.IsNullOrEmpty(_app)) return "Status: click into a text field first";
                var appName = Path.GetFileNameWithoutExtension(_app);
                if (!cfg.IsAutoGrammarAllowed(_app)) return $"Status: not allowed in {appName}";
                if (!AIReady) return "Status: needs an AI key (Configure AI Key…)";
                if (_grammarLastResult is string last) return $"Status: on · last check: {last}";
                return $"Status: on · pause typing {Math.Max(500, cfg.AutoGrammarIdleMs) / 1000.0:0.0} s to check";
            }
        }
    }

    private void StartGrammarCheck(KeyEventRequest req)
    {
        var cfg = RewriteCfg;
        if (!cfg.IsAutoGrammarAllowed(_app)) return;
        if (req.Before is null) { NoteGrammar("app did not share its text"); return; }
        if (IsTypingForGrammar()) { NoteGrammar("waiting (word still being typed)"); return; }
        if (AutoGrammar.ExtractCurrent(req.Before) is not AutoGrammar.Extracted ex) { NoteGrammar("nothing to check"); return; }
        if (_grammarRecent.Contains(ex.Text)) return;
        if (RewriteMasking.BlockReason(ex.Text, cfg.MaxSourceScalars) != RewriteBlockReason.None)
        { NoteGrammar("skipped (email, link, path, secret-looking or too long)"); return; }
        if (AutoGrammar.LooksRomanizedBurmese(ex.Text)) { NoteGrammar("skipped (Romanized Burmese)"); return; }
        if (!_grammarLimiter.TryAcquire(DateTime.UtcNow)) { NoteGrammar($"rate limit reached ({cfg.AutoGrammarMaxPerMinute}/min)"); return; }
        _grammarRecent.Insert(ex.Text);

        var mask = RewriteMasking.Mask(ex.Text, cfg.CustomMaskTerms);
        var prompt = RewritePrompt.BuildAuto(mask.Masked, cfg.IsFormal, ex.Unfinished);
        long gen = _grammarGen;
        bool auto = !string.Equals(cfg.AutoGrammarApply, "suggest", StringComparison.OrdinalIgnoreCase);
        ActivityChanged?.Invoke("grammar");
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            var (text, _) = await GenerateAsync(prompt, 300, cfg.RequestTimeoutSeconds, 0.2, cts.Token);
            bool poke = false;
            lock (_gate)
            {
                ActivityChanged?.Invoke(null);
                if (gen != _grammarGen) return;
                if (text is null) { NoteGrammar("AI request failed (check key / network)"); return; }
                if (RewriteResponseParser.ParseGrammar(text) is not (string corrected0, bool changed, _))
                { NoteGrammar("AI answer could not be read"); return; }
                var corrected = ex.Unfinished ? AutoGrammar.KeepTrailingPunctuation(ex.Text, corrected0) : corrected0;
                if (!RewriteMasking.IsAcceptableVariant(corrected, mask.Masked)) { NoteGrammar("not applied (a number or time changed)"); return; }
                if (AutoGrammar.Restore(corrected, ex.Text, mask) is not string restored) { NoteGrammar("not applied (a number or time changed)"); return; }
                if (!AutoGrammar.ShouldShow(ex.Text, restored, changed)) { NoteGrammar("no change needed"); return; }
                // 0.7.4: refuse completions that add / continue content words.
                if (AutoGrammar.AddsContent(ex.Text, restored)) { NoteGrammar("not applied (the AI added words)"); return; }
                _grammarRecent.Insert(restored);
                _grammarPending = (ex.Text, ex.Trailing, restored, gen);
                if (auto && AutoGrammar.IsSafeForAutoApply(ex.Text, restored))
                {
                    _pendingPoke = Poke.GrammarApply;
                    poke = true;
                }
                else
                {
                    NoteGrammar("suggested (Tab to apply)");
                    ShowCandidates(new List<SuggestionItem>
                    {
                        new(restored, restored, IsAI: true) { Kind = CandidateKind.Grammar, Label = "Grammar ⇥" },
                    });
                }
            }
            if (poke) PokeFocusedApp?.Invoke(IpcProtocol.VK_CANDIDATE_CLICK);
        });
    }

    private KeyEventResponse ApplyGrammar()
    {
        if (_grammarPending is not (string sentence, string trailing, string corrected, long gen) || gen != _grammarGen)
        {
            _grammarPending = null;
            return Unchanged(handled: false);
        }
        _grammarPending = null;
        NoteGrammar("fixed");
        _undoSlot = (corrected + trailing, sentence + trailing);
        ShowCandidates(new List<SuggestionItem> { SuggestionItem.ActionRow("✦ Grammar fixed · Ctrl+Alt+Z undo", "dismiss") });
        return new KeyEventResponse
        {
            Handled = true,
            CommitText = corrected + trailing,
            ReplaceBefore = sentence + trailing,
            MarkedText = "",
        };
    }

    private void CancelGrammarLocked()
    {
        _grammarGen++;
        _grammarTimer?.Dispose();
        _grammarTimer = null;
        _grammarPending = null;
        if (_pendingPoke != Poke.None) _pendingPoke = Poke.None;
    }

    // ---------------- helpers

    private KeyEventResponse Unchanged(bool handled) =>
        new() { Handled = handled, MarkedText = _composition.FinalizedText };

    private KeyEventResponse PassThrough() => new() { Handled = false, MarkedText = _composition.FinalizedText };

    private KeyEventResponse CommitAndPassThrough()
    {
        var pending = _composition.FinalizedText;
        _composition.Clear();
        ResetWordState();
        ClearCandidates();
        return new KeyEventResponse { Handled = false, CommitText = pending, MarkedText = "" };
    }

    /// <summary>
    /// Drop all IME state and pass the key to the host. Matches Mac <c>IsSecureEventInputEnabled</c>:
    /// no suggestions, learning, Rewrite, or Auto Grammar in password fields.
    /// </summary>
    private KeyEventResponse EnterSecureField()
    {
        _composition.Clear();
        ResetWordState();
        _oneWordEnglish = false;
        _pendingClick = null;
        _expansionUndo = null;
        ForgetPrevious();
        _undoSlot = null;
        CancelRewriteLocked();
        CancelGrammarLocked();
        ClearCandidates();
        _aiCts?.Cancel();
        return new KeyEventResponse { Handled = false, MarkedText = "" };
    }

    private void ShowCandidates(List<SuggestionItem> items, int? selected = null)
    {
        if (items.Count == 0)
        {
            ClearCandidates();
            return;
        }
        _aiCts?.Cancel();
        _currentCandidates = items;
        _selectedIndex = selected;
        _generation++;
        EmitCurrentCandidates();
    }

    /// <summary>Debounced (300 ms) AI completions, merged only if nothing was typed meanwhile.</summary>
    // ---------------- AI Personal Learning (Mac AIUserLearner, opt-in)

    private readonly AIUserLearner _personal;

    /// <summary>Opt-in: sends privacy-filtered frequent words to the configured AI about once a day.</summary>
    public bool AIPersonalLearningEnabled
    {
        get { lock (_gate) return _settings.AIPersonalLearning; }
        set
        {
            lock (_gate) { _settings.AIPersonalLearning = value; SaveSettingsLocked(); }
            _personal.SetEnabled(value);
        }
    }

    public bool IsLearningStyle => _personal.IsDistilling;
    public AIUserLearner PersonalLearner => _personal;

    /// <summary>One committed word: start a background distillation when one is due (20 words, once a day).</summary>
    private void NotePersonalCommitLocked()
    {
        if (!_personal.NoteCommittedWord(AIReady)) return;
        var (mm, en, pairs) = PersonalInputsLocked();
        _ = Task.Run(async () =>
        {
            var outcome = await _personal.DistillAsync(mm, en, pairs, AIReady, PersonalGenerate).ConfigureAwait(false);
            Log($"AI personal learning: {outcome}");
        });
    }

    private (List<string>, List<string>, Dictionary<string, Dictionary<string, int>>) PersonalInputsLocked() =>
        (_suggestions.Learned.GetRanking(WordLanguage.Burmese).Words.ToList(),
         _suggestions.Learned.GetRanking(WordLanguage.English).Words.ToList(),
         _suggestions.Bigrams.Map.ToDictionary(kv => kv.Key, kv => new Dictionary<string, int>(kv.Value), StringComparer.Ordinal));

    private Task<(string? Text, AISuggester.AIFailure Failure)> PersonalGenerate(string prompt, int maxTokens, double timeout, CancellationToken ct) =>
        GenerateAsync(prompt, maxTokens, timeout, 0.3, ct);

    /// <summary>Tray "Refresh AI Style Profile Now": returns a title + message for the user.</summary>
    public async Task<(string Title, string Message)> RefreshPersonalProfileAsync()
    {
        List<string> mm, en;
        Dictionary<string, Dictionary<string, int>> pairs;
        bool ready;
        lock (_gate)
        {
            (mm, en, pairs) = PersonalInputsLocked();
            ready = AIReady;
        }
        var outcome = await _personal.DistillAsync(mm, en, pairs, ready, PersonalGenerate).ConfigureAwait(false);
        return _personal.Describe(outcome);
    }

    private void ScheduleAIMerge(string prefix, bool isBurmese)
    {
        if (!_ai.IsEnabled || !AISuggester.IsSafePrefix(prefix)) return;
        _aiCts?.Cancel();
        var cts = new CancellationTokenSource();
        _aiCts = cts;
        long generation = _generation;
        var prev = _previousWord;
        var baseCopy = _currentCandidates.ToList();
        var style = _personal.StyleContext(isBurmese,
            _suggestions.Learned.GetRanking(isBurmese ? WordLanguage.Burmese : WordLanguage.English).Words);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                var aiItems = await _ai.FetchCompletionsAsync(prefix, prev, isBurmese, cts.Token, style);
                if (aiItems.Count == 0) return;
                lock (_gate)
                {
                    if (cts.IsCancellationRequested || generation != _generation) return;
                    // AI rows continue the current word, so their suffix applies after the typed prefix.
                    var merged = baseCopy.Take(3).ToList();
                    var seen = new HashSet<string>(merged.Select(x => x.Title), StringComparer.OrdinalIgnoreCase);
                    foreach (var a in aiItems)
                        if (merged.Count < 5 && seen.Add(a.Title)) merged.Add(a);
                    foreach (var b in baseCopy)
                        if (merged.Count < 5 && seen.Add(b.Title)) merged.Add(b);
                    _currentCandidates = merged;
                    _selectedIndex = null;
                    EmitCurrentCandidates();
                }
            }
            catch { }
        }, cts.Token);
    }

    private void ClearCandidates()
    {
        _aiCts?.Cancel();
        _generation++;
        bool wasShowing = _currentCandidates.Count > 0;
        _currentCandidates = new List<SuggestionItem>();
        _selectedIndex = null;
        if (wasShowing)
            CandidatesUpdated?.Invoke(_currentCandidates, _lastCaretX, _lastCaretY, _lastCaretHeight, null);
    }

    private void EmitCurrentCandidates()
    {
        CandidatesUpdated?.Invoke(_currentCandidates.ToList(), _lastCaretX, _lastCaretY, _lastCaretHeight, _selectedIndex);
    }

    // ---------------- persistence

    private void SaveSettingsLocked() => _settings.Save(_settingsPath);

    public void SaveSettings()
    {
        lock (_gate) SaveSettingsLocked();
    }

    private void MarkDirty()
    {
        NotePersonalCommitLocked();
        _dirty = true;
        _saveTimer ??= new Timer(_ => SaveLearnedNow(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(1500, Timeout.Infinite);
    }

    public void SaveLearnedNow()
    {
        string learned, bigrams;
        lock (_gate)
        {
            if (!_dirty) return;
            _dirty = false;
            learned = _suggestions.Learned.Serialize();
            bigrams = _suggestions.Bigrams.Serialize();
        }
        try
        {
            Directory.CreateDirectory(_dataDir);
            PrivateFiles.Write(_learnedPath, learned);
            PrivateFiles.Write(_bigramPath, bigrams);
        }
        catch (Exception ex) { Log($"save learned words failed: {ex.Message}"); }
    }

    /// <summary>Kept for the tray's Exit handler.</summary>
    public void SaveLearnedEnglishNow() => SaveLearnedNow();

    public void ClearLearned()
    {
        lock (_gate)
        {
            _suggestions.Learned.Clear();
            _suggestions.Bigrams.Clear();
            _personal.Clear();
            ForgetPrevious();
            _dirty = true;
        }
        SaveLearnedNow();
    }

    /// <summary>v0.5.0 kept typed English words in learned-english.txt ("word&lt;TAB&gt;count"): fold them in once.</summary>
    private void MigrateLegacyLearnedEnglish()
    {
        var legacy = Path.Combine(_dataDir, "learned-english.txt");
        try
        {
            if (!File.Exists(legacy) || File.Exists(_learnedPath)) return;
            foreach (var line in File.ReadAllLines(legacy))
            {
                var parts = line.Split('\t');
                if (parts.Length != 2 || !int.TryParse(parts[1], out var count)) continue;
                for (int i = 0; i < Math.Min(count, 3); i++)
                    _suggestions.RecordWord(parts[0], isBurmese: false, previous: null, typed: true);
            }
            _dirty = true;
            SaveLearnedNow();
            File.Move(legacy, legacy + ".migrated", overwrite: true);
        }
        catch (Exception ex) { Log($"legacy learned-english migration failed: {ex.Message}"); }
    }

    /// <summary>Test seam: run all pending learning writes synchronously.</summary>
    public void Flush() => SaveLearnedNow();
}
