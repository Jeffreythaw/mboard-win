namespace MBoard.Core;

/// <summary>
/// Platform-neutral MBoard key engine (ported behaviour from mboard-mac MBoardInputController):
/// Burmese composition + suggestions, English observe-only suggestions, candidate navigation
/// (Tab / Up / Down / Enter / Esc / mouse click) and debounced AI merge.
/// All state is guarded by <see cref="_gate"/> because several pipe listeners and the AI task run concurrently.
/// Contract: every response's MarkedText is the full current composition.
/// </summary>
public sealed class KeyboardEngine
{
    private const int VK_BACK = 0x08;
    private const int VK_TAB = 0x09;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_SPACE = 0x20;
    private const int VK_UP = 0x26;
    private const int VK_DOWN = 0x28;
    private const int VK_OEM_7 = 0xDE; // ' "

    private readonly object _gate = new();
    private readonly BurmeseComposition _composition = new();
    private readonly SuggestionEngine _suggestions = new();
    private readonly AISuggester _ai = new();
    private readonly string _learnedEnglishPath;

    private bool _isBurmese = true;
    private bool _suggestionsEnabled = true;
    private string _committedPrefix = string.Empty;
    private string _englishWord = string.Empty;
    private string? _previousWord;

    private List<SuggestionItem> _currentCandidates = new();
    private int? _selectedIndex;
    private SuggestionItem? _pendingClick;
    private int _lastCaretX;
    private int _lastCaretY;
    private int _lastCaretHeight = 20;
    private long _generation;
    private CancellationTokenSource? _aiCts;
    private DateTime _lastLearnedSave = DateTime.MinValue;

    public bool SuggestionsEnabled
    {
        get { lock (_gate) return _suggestionsEnabled; }
        set
        {
            lock (_gate)
            {
                _suggestionsEnabled = value;
                if (!value) ClearCandidates();
            }
        }
    }

    public bool IsBurmese { get { lock (_gate) return _isBurmese; } }

    public AISuggester AI => _ai;

    /// <summary>Raised (outside the lock is NOT guaranteed) — handlers must marshal with BeginInvoke, never block.</summary>
    public event Action<bool>? LanguageChanged;

    /// <summary>Injects a key into the focused app (SendInput on Windows) — used to deliver popup clicks.</summary>
    public Action<int>? PokeFocusedApp { get; set; }

    /// <summary>Diagnostics sink (the server writes %APPDATA%\MBoard\server.log).</summary>
    public Action<string>? Logger { get; set; }

    private void Log(string message) => Logger?.Invoke(message);
    public event Action<IReadOnlyList<SuggestionItem>, int, int, int, int?>? CandidatesUpdated;

    public KeyboardEngine(string? burmeseDictPath = null, string? dataDirectory = null)
    {
        if (!string.IsNullOrEmpty(burmeseDictPath))
            _suggestions.LoadBurmeseDictionary(burmeseDictPath);

        var dataDir = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBoard");
        _learnedEnglishPath = Path.Combine(dataDir, "learned-english.txt");
        LoadLearnedEnglish();
    }

    public void ToggleLanguage()
    {
        lock (_gate)
        {
            // Any open composition is left for the app to terminate (it commits via OnCompositionTerminated).
            _composition.Clear();
            _committedPrefix = string.Empty;
            _englishWord = string.Empty;
            _isBurmese = !_isBurmese;
            ClearCandidates();
        }
        LanguageChanged?.Invoke(IsBurmese);
    }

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

    public KeyEventResponse HandleRequest(KeyEventRequest req)
    {
        bool languageChanged = false;
        KeyEventResponse resp;
        lock (_gate)
        {
            if (req.CaretX != 0 || req.CaretY != 0)
            {
                _lastCaretX = req.CaretX;
                _lastCaretY = req.CaretY;
                _lastCaretHeight = req.CaretHeight > 0 ? req.CaretHeight : 20;
            }
            resp = HandleLocked(req, ref languageChanged);
            resp.ActiveLanguage = _isBurmese ? "my" : "en";
            resp.HasCandidates = _currentCandidates.Count > 0;
        }
        if (languageChanged) LanguageChanged?.Invoke(resp.ActiveLanguage == "my");
        return resp;
    }

    private KeyEventResponse HandleLocked(KeyEventRequest req, ref bool languageChanged)
    {
        if (req.Action is "commit" or "deactivate" or "focus")
        {
            // The DLL ends the composition itself and keeps its text in the document,
            // so never send it back as CommitText (that would type it twice): just forget our copy.
            _composition.Clear();
            _committedPrefix = string.Empty;
            _englishWord = string.Empty;
            _pendingClick = null;
            ClearCandidates();
            return new KeyEventResponse { Handled = false, MarkedText = "" };
        }

        // Modifier keys alone must never touch the composition (pressing Shift used to commit it
        // and break stacking such as kinzi  i f F).
        if (IpcProtocol.IsModifierKey(req.VkCode))
            return Unchanged(handled: false);

        // Mouse click on the popup (server-injected VK_F24)
        if (req.VkCode == IpcProtocol.VK_CANDIDATE_CLICK)
        {
            if (_pendingClick is SuggestionItem clicked)
            {
                _pendingClick = null;
                return AcceptCandidate(clicked);
            }
            return Unchanged(handled: false);
        }
        _pendingClick = null;

        // Shift + Space toggles MM / EN mode
        if (req.VkCode == VK_SPACE && req.Shift && !req.Ctrl && !req.Alt)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
            _englishWord = string.Empty;
            _isBurmese = !_isBurmese;
            ClearCandidates();
            languageChanged = true;
            return new KeyEventResponse { Handled = true, CommitText = pending, MarkedText = "" };
        }

        // Ctrl / Alt shortcuts: commit whatever is composed and let the app handle the shortcut.
        if (req.Ctrl || req.Alt)
            return CommitAndPassThrough();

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
            {
                return AcceptCandidate(_currentCandidates[_selectedIndex ?? 0]);
            }
            if (req.VkCode == VK_RETURN && _selectedIndex.HasValue)
            {
                return AcceptCandidate(_currentCandidates[_selectedIndex.Value]);
            }
            if (req.VkCode == VK_ESCAPE)
            {
                ClearCandidates();
                return Unchanged(handled: true);
            }
        }

        return _isBurmese ? HandleBurmese(req) : HandleEnglish(req);
    }

    // ---------------- English mode: the app types the letters itself; we only observe for suggestions.

    private KeyEventResponse HandleEnglish(KeyEventRequest req)
    {
        int vk = req.VkCode;
        if (vk == VK_BACK)
        {
            if (_englishWord.Length > 0)
            {
                _englishWord = _englishWord[..^1];
                RefreshEnglishCandidates();
            }
            else
            {
                _previousWord = null;
                ClearCandidates();
            }
            return PassThrough();
        }
        if (vk == VK_SPACE)
        {
            FinalizeEnglishWord();
            ShowNextWordCandidates(isBurmese: false);
            return PassThrough();
        }
        if (vk >= 'A' && vk <= 'Z')
        {
            bool upper = req.Shift ^ req.CapsLock;
            _englishWord += upper ? (char)vk : char.ToLowerInvariant((char)vk);
            RefreshEnglishCandidates();
            return PassThrough();
        }
        if (vk == VK_OEM_7 && !req.Shift && _englishWord.Length > 0)
        {
            _englishWord += '\'';
            RefreshEnglishCandidates();
            return PassThrough();
        }

        // Anything else (Enter, punctuation, digits, arrows, Home/End …) ends the word.
        FinalizeEnglishWord();
        _previousWord = null;
        ClearCandidates();
        return PassThrough();
    }

    private void FinalizeEnglishWord()
    {
        var word = _englishWord.TrimEnd('\'');
        _englishWord = string.Empty;
        if (word.Length >= 2)
        {
            _suggestions.RecordBigram(_previousWord, word);
            _suggestions.LearnEnglishWord(word);
            _previousWord = word;
            SaveLearnedEnglishThrottled();
        }
    }

    private void RefreshEnglishCandidates()
    {
        if (!_suggestionsEnabled || _englishWord.Length < 2)
        {
            ClearCandidates();
            return;
        }
        _currentCandidates = _suggestions.SuggestEnglish(_englishWord, _previousWord, limit: 5);
        _selectedIndex = null;
        _generation++;
        EmitCurrentCandidates();
    }

    private void ShowNextWordCandidates(bool isBurmese)
    {
        if (!_suggestionsEnabled || string.IsNullOrEmpty(_previousWord))
        {
            ClearCandidates();
            return;
        }
        _currentCandidates = _suggestions.SuggestNextWord(_previousWord, isBurmese, limit: 5);
        _selectedIndex = null;
        _generation++;
        EmitCurrentCandidates();
    }

    // ---------------- Burmese mode

    private KeyEventResponse HandleBurmese(KeyEventRequest req)
    {
        if (req.VkCode == VK_BACK)
        {
            if (!_composition.IsEmpty)
            {
                _composition.Backspace();
                RefreshBurmeseCandidates();
                return Unchanged(handled: true);
            }
            _committedPrefix = _committedPrefix.Length > 0 ? _committedPrefix[..^1] : string.Empty;
            if (_committedPrefix.Length > 0) RefreshBurmeseCandidates(); else ClearCandidates();
            return PassThrough();
        }

        if (req.VkCode is VK_SPACE or VK_RETURN or VK_TAB or VK_ESCAPE)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            var word = _committedPrefix + pending;
            if (!string.IsNullOrEmpty(word))
            {
                _suggestions.RecordBigram(_previousWord, word);
                _previousWord = word;
            }
            _committedPrefix = string.Empty;
            ClearCandidates();
            return new KeyEventResponse { Handled = false, CommitText = pending, MarkedText = "" };
        }

        var mapped = PyidaungsuKeyMap.Map(req.VkCode, req.Shift);
        if (mapped is null)
        {
            _previousWord = null;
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
                RefreshBurmeseCandidates();
                return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = _composition.FinalizedText };

            case KeyOutputKind.DesktopM:
                _composition.AppendDesktopM();
                RefreshBurmeseCandidates();
                return Unchanged(handled: true);

            case KeyOutputKind.Literal:
                commit = _composition.FinalizedText + mapped.Value.Value;
                _composition.Clear();
                _committedPrefix = string.Empty;
                ClearCandidates();
                return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = "" };
        }

        return Unchanged(handled: false);
    }

    private KeyEventResponse AcceptCandidate(SuggestionItem chosen)
    {
        var commit = _composition.FinalizedText + chosen.Suffix;
        _composition.Clear();
        _committedPrefix = string.Empty;
        _englishWord = string.Empty;
        _suggestions.RecordBigram(_previousWord, chosen.Title);
        if (!_isBurmese) _suggestions.LearnEnglishWord(chosen.Title);
        _previousWord = chosen.Title;
        ClearCandidates();
        return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = "" };
    }

    private KeyEventResponse Unchanged(bool handled) =>
        new() { Handled = handled, MarkedText = _composition.FinalizedText };

    private KeyEventResponse PassThrough() => new() { Handled = false, MarkedText = _composition.FinalizedText };

    private KeyEventResponse CommitAndPassThrough()
    {
        var pending = _composition.FinalizedText;
        _composition.Clear();
        _committedPrefix = string.Empty;
        _englishWord = string.Empty;
        ClearCandidates();
        return new KeyEventResponse { Handled = false, CommitText = pending, MarkedText = "" };
    }

    private void RefreshBurmeseCandidates()
    {
        if (!_suggestionsEnabled)
        {
            ClearCandidates();
            return;
        }
        var full = _committedPrefix + _composition.FinalizedText;
        if (string.IsNullOrEmpty(full))
        {
            ClearCandidates();
            return;
        }
        _currentCandidates = _suggestions.SuggestBurmese(full, _previousWord, limit: 5);
        _selectedIndex = null;
        long generation = ++_generation;
        EmitCurrentCandidates();

        if (!_ai.IsEnabled) return;

        // Debounced AI lookup (300ms). Results are merged only if nothing was typed meanwhile.
        _aiCts?.Cancel();
        _aiCts = new CancellationTokenSource();
        var token = _aiCts.Token;
        var prev = _previousWord;
        var baseCopy = _currentCandidates.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, token);
                var aiItems = await _ai.FetchCompletionsAsync(full, prev, isBurmese: true, token);
                if (aiItems.Count == 0) return;
                lock (_gate)
                {
                    if (token.IsCancellationRequested || generation != _generation) return;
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
        }, token);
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

    // ---------------- learned English persistence (%APPDATA%\MBoard\learned-english.txt, "word<TAB>count")

    private void LoadLearnedEnglish()
    {
        try
        {
            if (!File.Exists(_learnedEnglishPath)) return;
            var entries = File.ReadAllLines(_learnedEnglishPath)
                .Select(l => l.Split('\t'))
                .Where(p => p.Length == 2 && int.TryParse(p[1], out _))
                .Select(p => new KeyValuePair<string, int>(p[0], int.Parse(p[1])));
            _suggestions.LoadLearnedEnglish(entries);
        }
        catch (Exception ex) { Log($"load learned English failed: {ex.Message}"); }
    }

    private void SaveLearnedEnglishThrottled()
    {
        if ((DateTime.UtcNow - _lastLearnedSave).TotalSeconds < 30) return;
        _lastLearnedSave = DateTime.UtcNow;
        var snapshot = _suggestions.LearnedEnglish.OrderByDescending(x => x.Value).Take(5000)
            .Select(x => $"{x.Key}\t{x.Value}").ToList();
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_learnedEnglishPath)!);
                File.WriteAllLines(_learnedEnglishPath, snapshot);
            }
            catch (Exception ex) { Log($"save learned English failed: {ex.Message}"); }
        });
    }

    public void SaveLearnedEnglishNow()
    {
        List<string> snapshot;
        lock (_gate)
            snapshot = _suggestions.LearnedEnglish.OrderByDescending(x => x.Value).Take(5000)
                .Select(x => $"{x.Key}\t{x.Value}").ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_learnedEnglishPath)!);
            File.WriteAllLines(_learnedEnglishPath, snapshot);
        }
        catch { }
    }
}
