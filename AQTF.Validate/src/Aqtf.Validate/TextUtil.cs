using System.Globalization;
using System.Text;

namespace Aqtf.Validate;

public static class TextUtil
{
    /// <summary>Python universal-newline behaviour: CRLF and lone CR both become LF.</summary>
    public static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// Accent-insensitive, case-insensitive fold: NFKD, drop combining marks, casefold.
    /// Known deviations from Python's unicodedata.combining/str.casefold are confined to scripts the
    /// framework does not contain (marks with combining class 0; exotic multi-character case mappings).
    /// The two that matter for Latin/Greek names are handled explicitly (ß, final sigma).
    /// </summary>
    public static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c);
        }
        return sb.ToString().ToLowerInvariant().Replace("ß", "ss").Replace('ς', 'σ');
    }

    /// <summary>Parses \d+ the way Python int() does, including non-ASCII decimal digits.</summary>
    public static int ParseInt(string s)
    {
        long n = 0;
        foreach (var ch in s)
        {
            n = n * 10 + (long)char.GetNumericValue(ch);
            if (n > 1_000_000_000) n = 1_000_000_000;
        }
        return (int)n;
    }

    /// <summary>Python repr() of a str (used in messages so output matches the reference implementation).</summary>
    public static string PyRepr(string s)
    {
        var q = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder().Append(q);
        foreach (var c in s)
        {
            if (c == q || c == '\\') sb.Append('\\').Append(c);
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (c < 0x20 || c == 0x7f) sb.Append("\\x").Append(((int)c).ToString("x2"));
            else sb.Append(c);
        }
        return sb.Append(q).ToString();
    }

    /// <summary>Python list repr of ints, e.g. "[3, 9]".</summary>
    public static string PyList(IEnumerable<int> xs) => "[" + string.Join(", ", xs) + "]";
}
