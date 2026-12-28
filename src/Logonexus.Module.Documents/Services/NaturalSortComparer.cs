using System.Text;

namespace Logonexus.Module.Documents.Services;

/// <summary>
/// Deterministic natural filename sorting over NFKC-normalized display names (e.g. doc1 &lt; doc2 &lt; doc10)
/// with original ingestion order tie-breaking and zero integer-overflow risk.
/// </summary>
public sealed class NaturalSortComparer : IComparer<string?>
{
    public static NaturalSortComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        var a = (x ?? string.Empty).Normalize(NormalizationForm.FormKC);
        var b = (y ?? string.Empty).Normalize(NormalizationForm.FormKC);

        if (ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.Ordinal))
        {
            return 0;
        }

        var ia = 0;
        var ib = 0;

        while (ia < a.Length && ib < b.Length)
        {
            var aIsDigit = IsAsciiDigit(a[ia]);
            var bIsDigit = IsAsciiDigit(b[ib]);

            if (aIsDigit && bIsDigit)
            {
                var nextA = ScanDigitsEnd(a, ia);
                var nextB = ScanDigitsEnd(b, ib);
                var cmp = CompareDigitTokens(a.AsSpan(ia, nextA - ia), b.AsSpan(ib, nextB - ib));
                if (cmp != 0) return cmp;
                ia = nextA;
                ib = nextB;
            }
            else if (aIsDigit != bIsDigit)
            {
                return aIsDigit ? -1 : 1;
            }
            else
            {
                var nextA = ScanNonDigitsEnd(a, ia);
                var nextB = ScanNonDigitsEnd(b, ib);
                var spanA = a.AsSpan(ia, nextA - ia);
                var spanB = b.AsSpan(ib, nextB - ib);

                var ignoreCaseCmp = spanA.CompareTo(spanB, StringComparison.OrdinalIgnoreCase);
                if (ignoreCaseCmp != 0) return ignoreCaseCmp;

                ia = nextA;
                ib = nextB;
            }
        }

        if (ia < a.Length || ib < b.Length)
        {
            return (ia < a.Length) ? 1 : -1;
        }

        return string.Compare(a, b, StringComparison.Ordinal);
    }

    public static int CompareFileEntries(
        string? displayNameA,
        int originalOrderA,
        string? displayNameB,
        int originalOrderB,
        bool descending = false)
    {
        var nameCmp = Instance.Compare(displayNameA, displayNameB);
        if (nameCmp != 0)
        {
            return descending ? -nameCmp : nameCmp;
        }

        return originalOrderA.CompareTo(originalOrderB);
    }

    private static int CompareDigitTokens(ReadOnlySpan<char> tokenA, ReadOnlySpan<char> tokenB)
    {
        var sigA = TrimLeadingZeros(tokenA);
        var sigB = TrimLeadingZeros(tokenB);

        var lenCmp = sigA.Length.CompareTo(sigB.Length);
        if (lenCmp != 0) return lenCmp;

        var sigCmp = sigA.CompareTo(sigB, StringComparison.Ordinal);
        if (sigCmp != 0) return sigCmp;

        var rawLenCmp = tokenA.Length.CompareTo(tokenB.Length);
        if (rawLenCmp != 0) return rawLenCmp;

        return tokenA.CompareTo(tokenB, StringComparison.Ordinal);
    }

    private static ReadOnlySpan<char> TrimLeadingZeros(ReadOnlySpan<char> digits)
    {
        var idx = 0;
        while (idx < digits.Length - 1 && digits[idx] == '0')
        {
            idx++;
        }
        return digits[idx..];
    }

    private static int ScanDigitsEnd(string s, int start)
    {
        var i = start;
        while (i < s.Length && IsAsciiDigit(s[i])) i++;
        return i;
    }

    private static int ScanNonDigitsEnd(string s, int start)
    {
        var i = start;
        while (i < s.Length && !IsAsciiDigit(s[i])) i++;
        return i;
    }

    private static bool IsAsciiDigit(char ch) => ch is >= '0' and <= '9';
}
