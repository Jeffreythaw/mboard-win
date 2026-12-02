using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using MBoard.Core;

namespace MBoard.Server;

/// <summary>
/// Named Pipe server bridging MBoardTSF.dll keystrokes to MBoard.Core composition & suggestions.
/// Supports Shift+Space in-app MM/EN toggle, Tab/Enter candidate selection, and live marked text.
/// </summary>
public sealed class PipeServer
{
    private const int VK_BACK = 0x08;
    private const int VK_TAB = 0x09;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_SPACE = 0x20;

    private readonly BurmeseComposition _composition = new();
    private readonly SuggestionEngine _suggestions = new();
    private bool _isBurmese = true;
    private string _committedPrefix = string.Empty;
    private string? _previousWord;

    public event Action<bool>? LanguageChanged;
    public event Action<IReadOnlyList<SuggestionItem>, int, int>? CandidatesUpdated;

    public PipeServer(string? burmeseDictPath = null)
    {
        if (!string.IsNullOrEmpty(burmeseDictPath))
            _suggestions.LoadBurmeseDictionary(burmeseDictPath);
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
        if (req.Action == "commit" || req.Action == "deactivate")
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
            CandidatesUpdated?.Invoke(Array.Empty<SuggestionItem>(), req.CaretX, req.CaretY);
            return new KeyEventResponse { Handled = false, CommitText = pending, ActiveLanguage = _isBurmese ? "my" : "en" };
        }

        // Shift + Space toggles MM / EN mode
        if (req.VkCode == VK_SPACE && req.Shift && !req.Ctrl && !req.Alt)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
            _isBurmese = !_isBurmese;
            LanguageChanged?.Invoke(_isBurmese);
            CandidatesUpdated?.Invoke(Array.Empty<SuggestionItem>(), req.CaretX, req.CaretY);
            return new KeyEventResponse { Handled = true, CommitText = pending, ActiveLanguage = _isBurmese ? "my" : "en" };
        }

        if (!_isBurmese)
        {
            // English mode observes keys and lets host app type natively
            return new KeyEventResponse { Handled = false, ActiveLanguage = "en" };
        }

        if (req.VkCode == VK_BACK)
        {
            if (!_composition.IsEmpty)
            {
                _composition.Backspace();
                EmitBurmeseCandidates(req.CaretX, req.CaretY);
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
            CandidatesUpdated?.Invoke(Array.Empty<SuggestionItem>(), req.CaretX, req.CaretY);
            return new KeyEventResponse { Handled = false, CommitText = pending, ActiveLanguage = "my" };
        }

        var mapped = PyidaungsuKeyMap.Map(req.VkCode, req.Shift);
        if (mapped is null)
        {
            var pending = _composition.FinalizedText;
            _composition.Clear();
            _committedPrefix = string.Empty;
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
                EmitBurmeseCandidates(req.CaretX, req.CaretY);
                return new KeyEventResponse { Handled = true, CommitText = commit, MarkedText = _composition.FinalizedText, ActiveLanguage = "my" };

            case KeyOutputKind.DesktopM:
                _composition.AppendDesktopM();
                EmitBurmeseCandidates(req.CaretX, req.CaretY);
                return new KeyEventResponse { Handled = true, MarkedText = _composition.FinalizedText, ActiveLanguage = "my" };

            case KeyOutputKind.Literal:
                commit = _composition.FinalizedText + mapped.Value.Value;
                _composition.Clear();
                _committedPrefix = string.Empty;
                CandidatesUpdated?.Invoke(Array.Empty<SuggestionItem>(), req.CaretX, req.CaretY);
                return new KeyEventResponse { Handled = true, CommitText = commit, ActiveLanguage = "my" };
        }

        return new KeyEventResponse { Handled = false, ActiveLanguage = "my" };
    }

    private void EmitBurmeseCandidates(int x, int y)
    {
        var full = _committedPrefix + _composition.FinalizedText;
        var list = _suggestions.SuggestBurmese(full, _previousWord, limit: 5);
        CandidatesUpdated?.Invoke(list, x, y);
    }
}
