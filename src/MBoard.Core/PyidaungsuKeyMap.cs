namespace MBoard.Core;

public enum KeyOutputKind
{
    Composable,
    DesktopM,
    Literal
}

public readonly record struct KeyOutput(KeyOutputKind Kind, string Value = "");

/// <summary>
/// Standard US-QWERTY physical key mapping matching Pyidaungsu MM using Windows Virtual-Key codes (VK_*).
/// Ported from mboard-mac PyidaungsuKeyMap.swift.
/// </summary>
public static class PyidaungsuKeyMap
{
    public const int VK_OEM_3 = 0xC0;       // ` ~
    public const int VK_OEM_MINUS = 0xBD;   // - _
    public const int VK_OEM_PLUS = 0xBB;    // = +
    public const int VK_OEM_4 = 0xDB;       // [ {
    public const int VK_OEM_6 = 0xDD;       // ] }
    public const int VK_OEM_5 = 0xDC;       // \ |
    public const int VK_OEM_1 = 0xBA;       // ; :
    public const int VK_OEM_7 = 0xDE;       // ' "
    public const int VK_OEM_COMMA = 0xBC;   // , <
    public const int VK_OEM_PERIOD = 0xBE;  // . >
    public const int VK_OEM_2 = 0xBF;       // / ?

    public static KeyOutput? Map(int vkCode, bool shift) => vkCode switch
    {
        VK_OEM_3      => new(KeyOutputKind.Composable, shift ? "ဎ" : "ၐ"),
        0x31          => shift ? new(KeyOutputKind.Composable, "ဍ") : new(KeyOutputKind.Literal, "၁"),
        0x32          => shift ? new(KeyOutputKind.Composable, "ၒ") : new(KeyOutputKind.Literal, "၂"),
        0x33          => shift ? new(KeyOutputKind.Composable, "ဋ") : new(KeyOutputKind.Literal, "၃"),
        0x34          => shift ? new(KeyOutputKind.Composable, "ၓ") : new(KeyOutputKind.Literal, "၄"),
        0x35          => shift ? new(KeyOutputKind.Composable, "ၔ") : new(KeyOutputKind.Literal, "၅"),
        0x36          => shift ? new(KeyOutputKind.Composable, "ၕ") : new(KeyOutputKind.Literal, "၆"),
        0x37          => shift ? new(KeyOutputKind.Composable, "ရ") : new(KeyOutputKind.Literal, "၇"),
        0x38          => new(KeyOutputKind.Literal, shift ? "*" : "၈"),
        0x39          => new(KeyOutputKind.Literal, shift ? "(" : "၉"),
        0x30          => new(KeyOutputKind.Literal, shift ? ")" : "၀"),
        VK_OEM_MINUS  => new(KeyOutputKind.Literal, shift ? "_" : "-"),
        VK_OEM_PLUS   => new(KeyOutputKind.Literal, shift ? "+" : "="),

        'Q'           => new(KeyOutputKind.Composable, shift ? "ဈ" : "ဆ"),
        'W'           => new(KeyOutputKind.Composable, shift ? "ဝ" : "တ"),
        'E'           => new(KeyOutputKind.Composable, shift ? "ဣ" : "န"),
        'R'           => shift ? new(KeyOutputKind.Literal, "၎င်း") : new(KeyOutputKind.Composable, "မ"),
        'T'           => new(KeyOutputKind.Composable, shift ? "ဤ" : "အ"),
        'Y'           => shift ? new(KeyOutputKind.Literal, "၌") : new(KeyOutputKind.Composable, "ပ"),
        'U'           => new(KeyOutputKind.Composable, shift ? "ဥ" : "က"),
        'I'           => shift ? new(KeyOutputKind.Literal, "၍") : new(KeyOutputKind.Composable, "င"),
        'O'           => new(KeyOutputKind.Composable, shift ? "ဿ" : "သ"),
        'P'           => new(KeyOutputKind.Composable, shift ? "ဏ" : "စ"),
        VK_OEM_4      => new(KeyOutputKind.Composable, shift ? "ဧ" : "ဟ"),
        VK_OEM_6      => new(KeyOutputKind.Composable, shift ? "ဪ" : "ဩ"),
        VK_OEM_5      => shift ? new(KeyOutputKind.Composable, "ၑ") : new(KeyOutputKind.Literal, "၏"),

        'A'           => new(KeyOutputKind.Composable, shift ? "ဗ" : "ေ"),
        'S'           => new(KeyOutputKind.Composable, shift ? "ှ" : "ျ"),
        'D'           => new(KeyOutputKind.Composable, shift ? "ီ" : "ိ"),
        'F'           => new(KeyOutputKind.Composable, shift ? "္" : "်"),
        'G'           => new(KeyOutputKind.Composable, shift ? "ွ" : "ါ"),
        'H'           => new(KeyOutputKind.Composable, shift ? "ံ" : "့"),
        'J'           => new(KeyOutputKind.Composable, shift ? "ဲ" : "ြ"),
        'K'           => new(KeyOutputKind.Composable, shift ? "ဒ" : "ု"),
        'L'           => new(KeyOutputKind.Composable, shift ? "ဓ" : "ူ"),
        VK_OEM_1      => new(KeyOutputKind.Composable, shift ? "ဂ" : "း"),
        VK_OEM_7      => new(KeyOutputKind.Literal, shift ? "\"" : "'"),

        'Z'           => new(KeyOutputKind.Composable, shift ? "ဇ" : "ဖ"),
        'X'           => new(KeyOutputKind.Composable, shift ? "ဌ" : "ထ"),
        'C'           => new(KeyOutputKind.Composable, shift ? "ဃ" : "ခ"),
        'V'           => new(KeyOutputKind.Composable, shift ? "ဠ" : "လ"),
        'B'           => new(KeyOutputKind.Composable, shift ? "ယ" : "ဘ"),
        'N'           => new(KeyOutputKind.Composable, shift ? "ဉ" : "ည"),
        'M'           => shift ? new(KeyOutputKind.Composable, "ဦ") : new(KeyOutputKind.DesktopM),
        VK_OEM_COMMA  => new(KeyOutputKind.Literal, shift ? "၊" : ","),
        VK_OEM_PERIOD => new(KeyOutputKind.Literal, shift ? "။" : "."),
        VK_OEM_2      => new(KeyOutputKind.Literal, shift ? "?" : "/"),

        _ => null
    };
}
