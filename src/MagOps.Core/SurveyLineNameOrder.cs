using System.Text.RegularExpressions;

namespace MagOps.Core;

/// <summary>Orders each numeric part of a survey line name by its value.</summary>
public static partial class SurveyLineNameOrder
{
    public static IComparer<string> Comparer { get; } =
        System.Collections.Generic.Comparer<string>.Create((left, right) => Compare(left ?? "", right ?? ""));

    public static int Compare(string left, string right)
    {
        string[] a = DigitParts().Split(left);
        string[] b = DigitParts().Split(right);
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            string x = a[i], y = b[i];
            int comparison;
            if (x.Length > 0 && y.Length > 0 && char.IsDigit(x[0]) && char.IsDigit(y[0]))
            {
                x = x.TrimStart('0');
                y = y.TrimStart('0');
                comparison = x.Length.CompareTo(y.Length);
                if (comparison == 0) comparison = StringComparer.Ordinal.Compare(x, y);
            }
            else comparison = StringComparer.OrdinalIgnoreCase.Compare(x, y);
            if (comparison != 0) return comparison;
        }
        return a.Length.CompareTo(b.Length);
    }

    [GeneratedRegex(@"(\d+)")]
    private static partial Regex DigitParts();
}
