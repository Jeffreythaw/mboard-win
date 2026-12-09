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
    // Parity with mboard-mac composition: conflicting marks replace each other, MyanSan shortcuts
    ("udD", "ကီ"),
    ("ukl", "ကူ"),
    ("ps", "ဈ"),
    ("ujkd", "ကြို"),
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

// KeyboardEngine (what MBoard.Server runs behind the named pipe) — simulated TSF host
{
    var tmp = Path.Combine(Path.GetTempPath(), "mboard-tests-" + Guid.NewGuid().ToString("N"));
    var eng = new KeyboardEngine(File.Exists(dictPath) ? dictPath : null, tmp);
    int poked = 0;
    eng.PokeFocusedApp = vk => poked = vk;
    string doc = "", marked = "";
    KeyEventResponse Send(int vk, bool shift = false, bool ctrl = false, bool sendShiftFirst = true)
    {
        if (shift && sendShiftFirst)
        {
            var m = eng.HandleRequest(new KeyEventRequest { VkCode = 0x10, Shift = true });
            Check($"modifier keeps composition [{marked}]", (m.MarkedText ?? "") == marked && !m.Handled);
        }
        var r = eng.HandleRequest(new KeyEventRequest { VkCode = vk, Shift = shift, Ctrl = ctrl });
        doc += r.CommitText ?? "";
        marked = r.MarkedText ?? "";
        if (!r.Handled && r.ActiveLanguage == "en" && vk >= 'A' && vk <= 'Z') doc += shift ? (char)vk : char.ToLowerInvariant((char)vk);
        if (!r.Handled && vk == 0x20) doc += " ";
        return r;
    }
    void TypeSeq(string keys) { foreach (char ch in keys) { var (vk, sh) = charToVk[ch]; Send(vk, sh); } }

    // Shift pressed on its own before F / : must not break kinzi stacking (old bug)
    TypeSeq("tifF:m");
    Check($"engine kinzi with separate Shift -> {doc + marked}", doc + marked == "အင်္ဂါ");
    Send(0x20);
    Check("engine space commits + types space", doc == "အင်္ဂါ " && marked == "");

    // Backspace inside composition edits the marked text only
    doc = ""; marked = "";
    TypeSeq("ujD");
    Send(0x08);
    Check($"engine backspace in composition -> [{marked}]", marked == "ကြ" && doc == "");
    Send(0x1B); // first Esc only closes the popup (same as macOS)
    Check("engine Esc closes popup but keeps composition", marked == "ကြ");
    Send(0x1B); // second Esc commits
    Check("engine second Esc commits", doc == "ကြ" && marked == "");
    doc = ""; marked = "";

    // Ctrl shortcut commits the composition and passes the key through
    TypeSeq("u");
    var rc = Send('C', ctrl: true);
    Check("engine Ctrl+C commits composition, not handled", !rc.Handled && doc == "က" && marked == "");
    doc = "";

    // Burmese Tab accepts first suggestion (dictionary / conversational list)
    TypeSeq("aus;");
    var tab = Send(0x09);
    Check($"engine Tab accepts Burmese suggestion -> {doc}", tab.Handled && doc.StartsWith("ကျေး") && doc.Length > 4 && marked == "");
    doc = "";

    // Mouse click on a popup row: engine pokes VK_F24, then the DLL's F24 request commits it
    TypeSeq("aus;");
    var shown = new List<SuggestionItem>();
    eng.CandidatesUpdated += (items, _, _, _, _) => { shown = items.ToList(); };
    Send(0x08); TypeSeq(";"); // refresh to capture the list
    if (shown.Count > 1)
    {
        var clickedTitle = shown[1].Title;
        eng.AcceptByClick(shown[1]);
        Check("engine click pokes F24", poked == IpcProtocol.VK_CANDIDATE_CLICK);
        var rClick = Send(IpcProtocol.VK_CANDIDATE_CLICK);
        Check($"engine click commits clicked row -> {doc}", rClick.Handled && doc == clickedTitle);
    }
    else Check("engine has >1 suggestion for ကျေး", false);
    doc = ""; marked = "";

    // Shift+Space toggles to English; English is observe-only with Tab completion
    var t = Send(0x20, shift: true, sendShiftFirst: false);
    Check("engine Shift+Space -> EN", t.Handled && t.ActiveLanguage == "en");
    foreach (char ch in "quo") Send(char.ToUpperInvariant(ch));
    var en = Send(0x09);
    Check($"engine EN Tab completes quo -> {doc}", en.Handled && doc == "quotation");
    Send(0x20);
    foreach (char ch in "please") Send(char.ToUpperInvariant(ch));
    Send(0x20);
    var next = Send(0x09);
    Check($"engine EN next-word after 'please' -> {doc}", next.Handled && doc.EndsWith("please let me know"));

    // Focus change / composition terminated never re-commits text
    Send(0x20, shift: true, sendShiftFirst: false); // back to MM
    doc = ""; marked = "";
    TypeSeq("u");
    var f = eng.HandleRequest(new KeyEventRequest { Action = "focus" });
    Check("engine focus clears without re-commit", string.IsNullOrEmpty(f.CommitText) && f.MarkedText == "");

    try { Directory.Delete(tmp, true); } catch { }
}

if (fails > 0)
{
    Console.Error.WriteLine($"{fails} test(s) failed.");
    return 1;
}
Console.WriteLine($"All {cases.Length} Pyidaungsu MM typing tests + suggestion + AI key rotation + KeyboardEngine tests PASSED!");
return 0;
