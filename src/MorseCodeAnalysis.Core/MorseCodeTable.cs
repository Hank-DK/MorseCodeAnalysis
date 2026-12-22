using System.Text;

namespace MorseCodeAnalysis.Core;

/// <summary>國際摩斯電碼對照表（ITU-R M.1677-1 字元，加上常用標點）。</summary>
public static class MorseCodeTable
{
    /// <summary>查不到對應字元時顯示的符號。只標示「無法辨識」，不猜字。</summary>
    public const string Unknown = "□";

    private static readonly (string Text, string Code)[] Entries =
    [
        ("A", ".-"), ("B", "-..."), ("C", "-.-."), ("D", "-.."), ("E", "."), ("F", "..-."),
        ("G", "--."), ("H", "...."), ("I", ".."), ("J", ".---"), ("K", "-.-"), ("L", ".-.."),
        ("M", "--"), ("N", "-."), ("O", "---"), ("P", ".--."), ("Q", "--.-"), ("R", ".-."),
        ("S", "..."), ("T", "-"), ("U", "..-"), ("V", "...-"), ("W", ".--"), ("X", "-..-"),
        ("Y", "-.--"), ("Z", "--.."),
        ("0", "-----"), ("1", ".----"), ("2", "..---"), ("3", "...--"), ("4", "....-"),
        ("5", "....."), ("6", "-...."), ("7", "--..."), ("8", "---.."), ("9", "----."),
        (".", ".-.-.-"), (",", "--..--"), ("?", "..--.."), ("'", ".----."), ("!", "-.-.--"),
        ("/", "-..-."), ("(", "-.--."), (")", "-.--.-"), ("&", ".-..."), (":", "---..."),
        (";", "-.-.-."), ("=", "-...-"), ("+", ".-.-."), ("-", "-....-"), ("_", "..--.-"),
        ("\"", ".-..-."), ("$", "...-..-"), ("@", ".--.-."),
        // 沒有對應單一字元的通訊用符號，以角括號表示
        ("<SK>", "...-.-"), ("<SOS>", "...---..."), ("<HH>", "........"), ("<CT>", "-.-.-"),
    ];

    private static readonly Dictionary<string, string> CodeToText = Entries.ToDictionary(e => e.Code, e => e.Text);
    private static readonly Dictionary<string, string> TextToCode = Entries.ToDictionary(e => e.Text, e => e.Code);

    /// <summary>點劃（例如 ".-"）轉文字；查不到時回傳 <see cref="Unknown"/>。</summary>
    public static string Decode(string code) => CodeToText.GetValueOrDefault(code, Unknown);

    public static bool IsKnown(string code) => CodeToText.ContainsKey(code);

    /// <summary>單一字元轉點劃；不支援的字元回傳 null。</summary>
    public static string? Encode(char c) => TextToCode.GetValueOrDefault(char.ToUpperInvariant(c).ToString());

    /// <summary>整段文字轉成以空白分隔的點劃，單字之間用 " / "。</summary>
    public static string EncodeText(string text)
    {
        var sb = new StringBuilder();
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (sb.Length > 0) sb.Append(" / ");
            sb.AppendJoin(' ', word.Select(Encode).Where(c => c is not null));
        }
        return sb.ToString();
    }
}
