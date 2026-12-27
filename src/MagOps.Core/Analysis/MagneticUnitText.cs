using System.Text.RegularExpressions;

namespace MagOps.Core.Analysis;

/// <summary>Normalize width only for parsing the suffix. Keep original channel identifiers and audit labels.</summary>
public static class MagneticUnitText
{
    // A free suffix such as "_A" can identify a probe. Only recognize a bare
    // suffix as a unit when it has known notation. Brackets and slash are explicit.
    private static readonly Regex Bare = new(
        @"[\s_-]+(?<unit>(?:[nμµumpf]?T|纳特|微特|毫特|皮特|纳特斯拉|微特斯拉)(?:\s*(?:[·⋅*_/]|每|per\b|[mk]m?[-⁻^]).*)?|m?G|高斯|γ|gamma|[mμµu]?V|counts?|Hz|deg|degrees|rad|弧度|度|°)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    public static bool HasBareUnit(string text) => Bare.IsMatch(text);

    public static (string Stem, bool ExplicitNt, bool WrongUnit) FieldSuffix(string text)
    {
        int start = text.IndexOfAny(['(', '[', '【', '/']);
        string stem = start < 0 ? text : text[..start].TrimEnd();
        var bare = Bare.Match(stem);
        if (start < 0 && !bare.Success) return (text, false, false);
        string suffix = start < 0 ? bare.Groups["unit"].Value : text[start..];
        if (bare.Success) stem = stem[..bare.Index].TrimEnd();
        if (start >= 0)
        {
            if (bare.Success) return (stem, false, true);
            if (suffix[0]=='/') suffix=suffix[1..].Trim();
            else if (suffix.Length>1 && (suffix[0],suffix[^1]) is ('(',')') or ('[',']') or ('【','】'))
                suffix=suffix[1..^1].Trim();
            else return (stem, false, true);
        }
        bool nt = suffix.Equals("nT", StringComparison.OrdinalIgnoreCase) || suffix=="纳特";
        return (stem, nt, !nt);
    }

    public static string ForParsing(string header)
    {
        int index=header.IndexOfAny(['(', '（', '[', '［', '【', '/', '／', '_', '＿', ' ', '　', '-', '－']);
        if(index<1)return header;
        char[]? buffer=null;
        for(int i=index;i<header.Length;i++)
        {
            char c=header[i];
            if(c is >= '！' and <= '～' or '　')
            {
                buffer??=header.ToCharArray();
                buffer[i]=c=='　'?' ':(char)(c-0xFEE0);
            }
        }
        return buffer==null?header:new string(buffer);
    }
}
