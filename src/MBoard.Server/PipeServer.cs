using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using MBoard.Core;

namespace MBoard.Server;

/// <summary>
/// Named Pipe server bridging MBoardTSF.dll keystrokes to MBoard.Core composition,
/// candidate navigation (Tab / Up / Down / Enter / Esc), and AI suggestions.
/// </summary>
public sealed class PipeServer
{
    private const int VK_BACK = 0x08;
    private const int VK_TAB = 0x09;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_SPACE = 0x20;
    private const int VK_UP = 0x26;
    private const int VK_DOWN = 0x28;

    private readonly BurmeseComposition _composition = new();
    private readonly SuggestionEngine _suggestions = new();
    private readonly AISuggester _ai = new();

    private bool _isBurmese = true;
    private bool _suggestionsEnabled = true;
    private string _committedPrefix = string.Empty;
    private string? _previousWord;

    private List<SuggestionItem> _currentCandidates = new();
    private int? _selectedIndex;
    private int _lastCaretX;
    private int _lastCaretY;
    private CancellationTokenSource? _aiCts;

    public bool SuggestionsEnabled
    {
        get => _suggestionsEnabled;
        set
        {
            _suggestionsEnabled = value;
            if (!value) ClearCandidates();
        }
    }

    public AISuggester AI => _ai;

    public event Action<bool>? LanguageChanged;
    public event Action<IReadOnlyList<SuggestionItem>, int, int, int?>? CandidatesUpdated;

    public PipeServer(string? burmeseDictPath = null)
    {
        if (!string.IsNullOrEmpty(burmeseDictPath))
            _suggestions.LoadBurmeseDictionary(burmeseDictPath);
    }

    public void ToggleLanguage()
    {
        _composition.Clear();
        _committedPrefix = string.Empty;
        _isBurmese = !_isBurmese;
        ClearCandidates();
        LanguageChanged?.Invoke(_isBurmese);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var server = new NamedPipeServerStream(
                "MBoardWinEngine",
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Message,
                PipeOptions.Asynchronous);

            await server.WaitForConnectionAsync(ct);

            var buffer = new byte[4096];
            int read = await server.ReadAsync(buffer, ct);
            if (read <= 0) continue;

            var json = Encoding.UTF8.GetString(buffer, 0, read);
            var req = JsonSerializer.Deserialize<KeyEventRequest>(json) ?? new KeyEventRequest();
            var resp = HandleRequest(req);

            var replyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(resp));
            await server.WriteAsync(replyBytes, ct);
            await server.FlushAsync(ct);
        }
    }

    private KeyEventResponse HandleRequest(KeyEventRequest req)
    {
        _lastCaretX = req.CaretX;
        _lastCaretY = req.CaretY;

        if (req.Action == "commit" || req.Action == "deactivate")
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
            ClearCandidates();
            return new KeyEventResponse { Handled = false, CommitText = pending, ActiveLanguage = _isBurmese ? "my" : "en" };
        }

        // Shift + Space toggles MM / EN mode
        if (req.VkCode == VK_SPACE && req.Shift && !req.Ctrl && !req.Alt)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
            _isBurmese = !_isBurmese;
            ClearCandidates();
            LanguageChanged?.Invoke(_isBurmese);
            return new KeyEventResponse { Handled = true, CommitText = pending, ActiveLanguage = _isBurmese ? "my" : "en" };
        }

        // Candidate popup keyboard navigation (Up / Down / Tab / Enter / Esc)
        if (_currentCandidates.Count > 0)
        {
            if (req.VkCode == VK_DOWN)
            {
                _selectedIndex = _selectedIndex.HasValue ? (_selectedIndex.Value + 1) % _currentCandidates.Count : 0;
                EmitCurrentCandidates();
                return new KeyEventResponse { Handled = true, MarkedText = _composition.FinalizedText, ActiveLanguage = _isBurmese ? "my" : "en" };
            }
            if (req.VkCode == VK_UP)
            {
                _selectedIndex = _selectedIndex.HasValue
                    ? (_selectedIndex.Value - 1 + _currentCandidates.Count) % _currentCandidates.Count
                    : _currentCandidates.Count - 1;
                EmitCurrentCandidates();
                return new KeyEventResponse { Handled = true, MarkedText = _composition.FinalizedText, ActiveLanguage = _isBurmese ? "my" : "en" };
            }
            if (req.VkCode == VK_TAB)
            {
                int idx = _selectedIndex ?? 0;
                return AcceptCandidate(_currentCandidates[idx]);
            }
            if (req.VkCode == VK_RETURN && _selectedIndex.HasValue)
            {
                return AcceptCandidate(_currentCandidates[_selectedIndex.Value]);
            }
            if (req.VkCode == VK_ESCAPE)
            {
                ClearCandidates();
                return new KeyEventResponse { Handled = true, MarkedText = _composition.FinalizedText, ActiveLanguage = _isBurmese ? "my" : "en" };
            }
        }

        if (!_isBurmese)
        {
            return new KeyEventResponse { Handled = false, ActiveLanguage = "en" };
        }

        if (req.VkCode == VK_BACK)
        {
            if (!_composition.IsEmpty)
            {
                _composition.Backspace();
                RefreshBurmeseCandidates();
                return new KeyEventResponse { Handled = true, MarkedText = _composition.FinalizedText, ActiveLanguage = "my" };
            }
            return new KeyEventResponse { Handled = false, ActiveLanguage = "my" };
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
            return new KeyEventResponse { Handled = false, CommitText = pending, ActiveLanguage = "my" };
        }

        var mapped = PyidaungsuKeyMap.Map(req.VkCode, req.Shift);
        if (mapped is null)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
            ClearCandidates();
            return new KeyEventResponse { Handled = false, CommitText = pending, ActiveLanguage = "my" };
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
                return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = _composition.FinalizedText, ActiveLanguage = "my" };

            case KeyOutputKind.DesktopM:
                _composition.AppendDesktopM();
                RefreshBurmeseCandidates();
                return new KeyEventResponse { Handled = true, MarkedText = _composition.FinalizedText, ActiveLanguage = "my" };

            case KeyOutputKind.Literal:
                commit = _composition.FinalizedText + mapped.Value.Value;
                _composition.Clear();
                _committedPrefix = string.Empty;
                ClearCandidates();
                return new KeyEventResponse { Handled = true, CommitText = commit, ActiveLanguage = "my" };
        }

        return new KeyEventResponse { Handled = false, ActiveLanguage = "my" };
    }

    private KeyEventResponse AcceptCandidate(SuggestionItem chosen)
    {
        var commit = _composition.FinalizedText + chosen.Suffix;
        _composition.Clear();
        _committedPrefix = string.Empty;
        _suggestions.RecordBigram(_previousWord, chosen.Title);
        _previousWord = chosen.Title;
        ClearCandidates();
        return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = "", ActiveLanguage = _isBurmese ? "my" : "en" };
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
        EmitCurrentCandidates();

        // Debounced AI lookup (300ms)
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
                if (token.IsCancellationRequested || aiItems.Count == 0) return;
                var merged = baseCopy.Take(3).ToList();
                var seen = new HashSet<string>(merged.Select(x => x.Title), StringComparer.OrdinalIgnoreCase);
                foreach (var a in aiItems)
                    if (merged.Count < 5 && seen.Add(a.Title)) merged.Add(a);
                foreach (var b in baseCopy)
                    if (merged.Count < 5 && seen.Add(b.Title)) merged.Add(b);
                _currentCandidates = merged;
                EmitCurrentCandidates();
            }
            catch { }
        }, token);
    }

    private void ClearCandidates()
    {
        _aiCts?.Cancel();
        _currentCandidates = new List<SuggestionItem>();
        _selectedIndex = null;
        CandidatesUpdated?.Invoke(_currentCandidates, _lastCaretX, _lastCaretY, null);
    }

    private void EmitCurrentCandidates()
    {
        CandidatesUpdated?.Invoke(_currentCandidates, _lastCaretX, _lastCaretY, _selectedIndex);
    }
}
