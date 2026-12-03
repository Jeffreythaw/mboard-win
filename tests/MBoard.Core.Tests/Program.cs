using MBoard.Core;

var charToVk = new Dictionary<char, (int Vk, bool Shift)>
{
    ['`'] = (PyidaungsuKeyMap.VK_OEM_3, false), ['~'] = (PyidaungsuKeyMap.VK_OEM_3, true),
    ['1'] = (0x31, false), ['!'] = (0x31, true),
    ['2'] = (0x32, false), ['@'] = (0x32, true),
    ['3'] = (0x33, false), ['#'] = (0x33, true),
    ['4'] = (0x34, false), ['$'] = (0x34, true),
    ['5'] = (0x35, false), ['%'] = (0x35, true),
    ['6'] = (0x36, false), ['^'] = (0x36, true),
    ['7'] = (0x37, false), ['&'] = (0x37, true),
    ['8'] = (0x38, false), ['*'] = (0x38, true),
    ['9'] = (0x39, false), ['('] = (0x39, true),
    ['0'] = (0x30, false), [')'] = (0x30, true),
    ['-'] = (PyidaungsuKeyMap.VK_OEM_MINUS, false), ['_'] = (PyidaungsuKeyMap.VK_OEM_MINUS, true),
    ['='] = (PyidaungsuKeyMap.VK_OEM_PLUS, false), ['+'] = (PyidaungsuKeyMap.VK_OEM_PLUS, true),
    ['['] = (PyidaungsuKeyMap.VK_OEM_4, false), ['{'] = (PyidaungsuKeyMap.VK_OEM_4, true),
    [']'] = (PyidaungsuKeyMap.VK_OEM_6, false), ['}'] = (PyidaungsuKeyMap.VK_OEM_6, true),
    ['\\'] = (PyidaungsuKeyMap.VK_OEM_5, false), ['|'] = (PyidaungsuKeyMap.VK_OEM_5, true),
    [';'] = (PyidaungsuKeyMap.VK_OEM_1, false), [':'] = (PyidaungsuKeyMap.VK_OEM_1, true),
    ['\''] = (PyidaungsuKeyMap.VK_OEM_7, false), ['"'] = (PyidaungsuKeyMap.VK_OEM_7, true),
    [','] = (PyidaungsuKeyMap.VK_OEM_COMMA, false), ['<'] = (PyidaungsuKeyMap.VK_OEM_COMMA, true),
    ['.'] = (PyidaungsuKeyMap.VK_OEM_PERIOD, false), ['>'] = (PyidaungsuKeyMap.VK_OEM_PERIOD, true),
    ['/'] = (PyidaungsuKeyMap.VK_OEM_2, false), ['?'] = (PyidaungsuKeyMap.VK_OEM_2, true),
};
for (char c = 'a'; c <= 'z'; c++)
{
    charToVk[c] = (char.ToUpperInvariant(c), false);
    charToVk[char.ToUpperInvariant(c)] = (char.ToUpperInvariant(c), true);
}

string TypeKeys(string seq)
{
    var comp = new BurmeseComposition();
    var output = string.Empty;
    void Flush()
    {
        output += comp.FinalizedText;
        comp.Clear();
    }
    foreach (char ch in seq)
    {
        var (vk, shift) = charToVk[ch];
        var mapped = PyidaungsuKeyMap.Map(vk, shift)!.Value;
        switch (mapped.Kind)
        {
            case KeyOutputKind.Composable:
                if (comp.StartsNewSegment(mapped.Value)) Flush();
                comp.Append(mapped.Value);
                break;
            case KeyOutputKind.DesktopM:
                comp.AppendDesktopM();
                break;
            case KeyOutputKind.Literal:
                Flush();
                output += mapped.Value;
                break;
        }
    }
    Flush();
    return output;
}

var cases = new (string Keys, string Expected)[]
{
    ("rifF:vmym", "မင်္ဂလာပါ"),
    ("rifF:vmyg", "မင်္ဂလာပါ"),
    ("ausmif;", "ကျောင်း"),
    ("ukd", "ကို"),
    ("udk", "ကို"),
    ("usGrf;", "ကျွမ်း"),
    ("ujD;", "ကြီး"),
    ("rjdkh", "မြို့"),
    ("puFul", "စက္ကူ"),
    ("vdrFarmf", "လိမ္မော်"),
    ("vdarFrmf", "လိမ္မော်"),
    ("tifF:m", "အင်္ဂါ"),
    ("tifF:g", "အင်္ဂါ"),
    ("oifFabm", "သင်္ဘော"),
    ("EeFaKj", "ဣန္ဒြေ"),
    ("EaeFKj", "ဣန္ဒြေ"),
    ("UuFu#FX", "ဥက္ကဋ္ဌ"),
    ("oifF:jdk[f", "သင်္ဂြိုဟ်"),
    ("oduFcm", "သိက္ခာ"),
    ("ym", "ပါ"),
    ("yjm", "ပြာ"),
    ("aym", "ပေါ"),
    ("ayjm", "ပြော"),
    ("aeaumif;vm;>", "နေကောင်းလား။"),
};

int fails = 0;
foreach (var (keys, expected) in cases)
{
    var actual = TypeKeys(keys);
    if (actual != expected)
    {
        Console.WriteLine($"FAIL [{keys}]: expected {expected}, got {actual}");
        fails++;
    }
    else
    {
        Console.WriteLine($"PASS [{keys}] -> {actual}");
    }
}

// Suggestion tests
var engine = new SuggestionEngine();
var dictPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "resources", "BurmeseWords.txt");
if (File.Exists(dictPath)) engine.LoadBurmeseDictionary(dictPath);

var mmSug = engine.SuggestBurmese("ကျေး").Select(x => x.Title).ToList();
if (!mmSug.Contains("ကျေးဇူးတင်ပါတယ်")) { Console.WriteLine("FAIL mm ကျေး"); fails++; }
else Console.WriteLine($"PASS mm ကျေး -> [{string.Join(", ", mmSug)}]");

var enSug = engine.SuggestEnglish("quo").Select(x => x.Title).ToList();
if (!enSug.Contains("quotation")) { Console.WriteLine("FAIL en quo"); fails++; }
else Console.WriteLine($"PASS en quo -> [{string.Join(", ", enSug)}]");

var nextEn = engine.SuggestNextWord("please", isBurmese: false).Select(x => x.Title).ToList();
if (!nextEn.Contains("let me know")) { Console.WriteLine("FAIL en next please"); fails++; }
else Console.WriteLine($"PASS en next please -> [{string.Join(", ", nextEn)}]");

// AIKeyPool & AIKeyRotator tests
void Check(string name, bool cond)
{
    if (!cond) { Console.WriteLine($"FAIL {name}"); fails++; }
    else Console.WriteLine($"PASS {name}");
}
Check("resolveKeys legacy single", AIKeyPool.ResolveKeys(" k1 ", null).SequenceEqual(new[] { "k1" }));
Check("resolveKeys 3-key pool", AIKeyPool.ResolveKeys("", new[] { "k1", " ", "k2", "k3" }).SequenceEqual(new[] { "k1", "k2", "k3" }));
Check("resolveKeys dedupe", AIKeyPool.ResolveKeys("k1", new[] { "k1", "k2", "k3", "k2" }).SequenceEqual(new[] { "k1", "k2", "k3" }));
var gemUrl = AIKeyPool.BuildGeminiGenerateContentUrl("gemini-3.5-flash-lite");
Check("gemini URL has no query key", gemUrl.StartsWith("https://generativelanguage.googleapis.com/") && !gemUrl.Contains("key="));
Check("gemini header name", AIKeyPool.GeminiHeaderName == "x-goog-api-key");
Check("rotate on HTTP 429", AIKeyPool.ShouldRotateOnResponse((System.Net.HttpStatusCode)429, null));
Check("rotate on RESOURCE_EXHAUSTED", AIKeyPool.ShouldRotateOnResponse(System.Net.HttpStatusCode.BadRequest, "{\"error\":{\"status\":\"RESOURCE_EXHAUSTED\"}}"));
Check("no rotate on HTTP 500", !AIKeyPool.ShouldRotateOnResponse(System.Net.HttpStatusCode.InternalServerError, "server error"));

var rot = new AIKeyRotator();
Check("rotator start 0", rot.OrderedIndices(3).SequenceEqual(new[] { 0, 1, 2 }));
rot.AdvanceAfterFailure(0, 3);
Check("rotator advance 1", rot.OrderedIndices(3).SequenceEqual(new[] { 1, 2, 0 }));
rot.RecordSuccess(1, 3);
Check("rotator keep 1", rot.OrderedIndices(3).SequenceEqual(new[] { 1, 2, 0 }));
rot.AdvanceAfterFailure(2, 3);
Check("rotator wrap 0", rot.OrderedIndices(3).SequenceEqual(new[] { 0, 1, 2 }));

if (fails > 0)
{
    Console.Error.WriteLine($"{fails} test(s) failed.");
    return 1;
}
Console.WriteLine($"All {cases.Length} Pyidaungsu MM typing tests + suggestion + AI key rotation tests PASSED!");
return 0;
