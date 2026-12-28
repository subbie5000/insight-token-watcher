namespace InsightTokenWatcher.Core;

/// <summary>Order of account names: "Anthropic 2" before "Anthropic 10".</summary>
public static class AccountSort
{
    public static readonly IComparer<string> NaturalOrder = new NaturalComparer();

    /// <summary>Digit runs compare by value, text runs culture-aware and case-insensitive.</summary>
    private sealed class NaturalComparer : IComparer<string>
    {
        public int Compare(string? a, string? b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a is null) return -1;
            if (b is null) return 1;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                int si = i, sj = j;
                int c;
                if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
                {
                    while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                    while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                    var na = a[si..i].TrimStart('0');
                    var nb = b[sj..j].TrimStart('0');
                    c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                }
                else
                {
                    while (i < a.Length && !char.IsAsciiDigit(a[i])) i++;
                    while (j < b.Length && !char.IsAsciiDigit(b[j])) j++;
                    c = string.Compare(a[si..i], b[sj..j], StringComparison.CurrentCultureIgnoreCase);
                }
                if (c != 0) return c;
            }
            var rest = (a.Length - i).CompareTo(b.Length - j);
            return rest != 0 ? rest : string.CompareOrdinal(a, b);
        }
    }
}
