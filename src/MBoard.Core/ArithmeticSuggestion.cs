using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>
/// One binary expression ending at the caret, e.g. "12+7=" → 19, "၁၂×၃=" → ၃၆ (port of mboard-mac ArithmeticSuggestion).
/// </summary>
public sealed class ArithmeticSuggestion
{
    public string Expression { get; }
    public string Answer { get; }

    private const string MyanmarDigits = "၀၁၂၃၄၅၆၇၈၉";

    private static readonly Regex Pattern = new(
        @"(?:^|[\s(\[\{“‘""'])(([+-]?[0-9၀-၉]+(?:\.[0-9၀-၉]+)?)[ \t]*([+*/×÷-])[ \t]*([+-]?[0-9၀-၉]+(?:\.[0-9၀-၉]+)?)[ \t]*=)\z",
        RegexOptions.CultureInvariant);

    private ArithmeticSuggestion(string expression, string answer)
    {
        Expression = expression;
        Answer = answer;
    }

    private static int DigitValue(char c) =>
        c >= '0' && c <= '9' ? c - '0' : c >= '၀' && c <= '၉' ? c - '၀' : -1;

    private static string ToAscii(string s) => new(s.Select(c => DigitValue(c) is int d and >= 0 ? (char)('0' + d) : c).ToArray());

    private static string ToMyanmar(string s) => new(s.Select(c => c >= '0' && c <= '9' ? MyanmarDigits[c - '0'] : c).ToArray());

    /// <param name="before">Text immediately before the caret, ending with "=".</param>
    /// <param name="atStartOfDocument">True when <paramref name="before"/> is the whole text before the caret.</param>
    public static ArithmeticSuggestion? TryCreate(string before, bool atStartOfDocument)
    {
        if (string.IsNullOrEmpty(before) || before[^1] != '=') return null;
        var window = before.Length > 65 ? before[^65..] : before;
        bool windowIsWhole = window.Length == before.Length && atStartOfDocument;
        var match = Pattern.Match(window);
        if (!match.Success) return null;
        var equation = match.Groups[1];
        if (equation.Index == 0 && !windowIsWhole && window.Length < before.Length) return null;
        if (equation.Length > 64) return null;
        var first = match.Groups[2].Value;

        // Do not offer the last operation of a longer calculation or a space-grouped number such as 12 345.
        var prefix = window[..equation.Index];
        static bool HSpace(char c) => c is ' ' or '\t' or ' ';
        if (prefix.Length > 0 && HSpace(prefix[^1]))
        {
            char? preceding = null;
            for (int i = prefix.Length - 1; i >= 0; i--)
                if (!HSpace(prefix[i])) { preceding = prefix[i]; break; }
            bool startsWithSign = first[0] is '+' or '-';
            bool startsInsideGroup = prefix.Length >= 2 && DigitValue(prefix[^2]) >= 0 && prefix[^1] != '\t'
                                     && first.TakeWhile(c => DigitValue(c) >= 0).Count() == 3;
            if ((preceding is char p && "+-−*/×÷^%".Contains(p))
                || (startsWithSign && preceding is char q && DigitValue(q) >= 0)
                || startsInsideGroup
                || (preceding is null && !windowIsWhole && window.Length < before.Length))
                return null;
        }

        static decimal? Operand(string source)
        {
            if (source.Count(c => DigitValue(c) >= 0) > 12) return null;
            return decimal.TryParse(ToAscii(source), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var v) ? v : null;
        }

        if (Operand(first) is not decimal left || Operand(match.Groups[4].Value) is not decimal right) return null;
        string result;
        try
        {
            switch (match.Groups[3].Value)
            {
                case "+": result = Format(left + right); break;
                case "-": result = Format(left - right); break;
                case "*" or "×": result = Format(left * right); break;
                case "/" or "÷":
                    if (right == 0) return null;
                    result = FormatSignificant(left / right, 12);
                    break;
                default: return null;
            }
        }
        catch (OverflowException) { return null; }

        var expression = equation.Value;
        char firstDigit = first.FirstOrDefault(c => DigitValue(c) >= 0);
        var answer = firstDigit >= '၀' && firstDigit <= '၉' ? ToMyanmar(result) : result;
        return new ArithmeticSuggestion(expression, answer);
    }

    private static string Format(decimal value)
    {
        var s = value.ToString(CultureInfo.InvariantCulture);
        if (s.Contains('.')) s = s.TrimEnd('0').TrimEnd('.');
        return s == "-0" ? "0" : s;
    }

    private static string FormatSignificant(decimal value, int digits)
    {
        if (value == 0) return "0";
        int magnitude = (int)Math.Floor(Math.Log10((double)Math.Abs(value))) + 1;
        int decimals = Math.Clamp(digits - magnitude, 0, 20);
        return Format(Math.Round(value, decimals, MidpointRounding.ToEven));
    }

    /// <summary>Two rows: append the answer after "=" (Tab), or replace the whole expression with the answer.</summary>
    public List<SuggestionItem> Candidates() => new()
    {
        new SuggestionItem(Expression + Answer, Answer),
        SuggestionItem.ReplaceWith(Answer, Expression),
    };
}
