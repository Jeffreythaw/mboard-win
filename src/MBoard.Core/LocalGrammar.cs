using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>
/// Local AI Writing / Local Grammar orchestration (Mac <c>LocalGrammar</c>):
/// engines Qwen helper → Ollama; every result passes <see cref="LocalEditCheck"/>.
/// Never reads the shared cloud AI provider config.
/// </summary>
public static class LocalGrammar
{
    public const string EnglishOnlyMessage = "AI Writing works on English text. For Myanmar text, use Translate.";
    public const string SelectEnglishMessage = "Select English text first.";

    public sealed record Edit(string Text, LocalRewriteEngine Engine, IReadOnlyList<string> Warnings);

    private static readonly Regex HasLatin = new(@"[A-Za-z]", RegexOptions.Compiled);

    public static async Task<Edit> EditAsync(string text, LocalWritingAction action, CancellationToken ct = default)
    {
        if (action.IsTranslation())
            throw new ArgumentException("Use LocalTranslation for translate actions", nameof(action));

        if (text.Any(c => c is >= '\u1000' and <= '\u109F'))
            throw new LocalRewriteException(EnglishOnlyMessage);
        if (!HasLatin.IsMatch(text))
            throw new LocalRewriteException(SelectEnglishMessage);

        var prompt = action.SystemPrompt();
        var jsonField = action.JsonField();
        var user = action.UserMessage(text);
        var temperature = action.Temperature();
        var forced = LocalRewrite.ParseForced(LocalRewrite.ForcedEngineOverride?.Invoke());

        Exception? lastError = null;
        Exception? firstBlock = null;
        var engines = forced is { } only
            ? new[] { only }
            : new[] { LocalRewriteEngine.Qwen, LocalRewriteEngine.Ollama };

        foreach (var engine in engines)
        {
            string raw;
            try
            {
                switch (engine)
                {
                    case LocalRewriteEngine.Qwen:
                        if (forced is null && !LocalRewrite.QwenReady) continue;
                        raw = await LocalRewrite.QwenAsync(prompt, user, jsonField, temperature, ct)
                            .ConfigureAwait(false);
                        break;
                    case LocalRewriteEngine.Ollama:
                    {
                        var reply = await LocalRewrite.OllamaAsync(prompt, user, jsonField, temperature, ct)
                            .ConfigureAwait(false);
                        if (reply is null) continue;
                        raw = reply;
                        break;
                    }
                    default:
                        throw new ArgumentOutOfRangeException(nameof(engine), engine, null);
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
                continue;
            }

            var result = raw.Trim();
            switch (LocalEditCheck.Assess(text, result, action.Check()))
            {
                case LocalEditCheck.Verdict.Ok:
                    return new Edit(result, engine, Array.Empty<string>());
                case LocalEditCheck.Verdict.Warn(var warnings):
                    return new Edit(result, engine, warnings);
                case LocalEditCheck.Verdict.Block(var message):
                    // A small model sometimes completes a fragment; try the next engine.
                    firstBlock ??= new LocalRewriteException(message);
                    continue;
                default:
                    throw new InvalidOperationException("Unexpected LocalEditCheck verdict");
            }
        }

        throw firstBlock ?? lastError ?? new LocalRewriteException(LocalRewrite.SetupMessage);
    }
}
