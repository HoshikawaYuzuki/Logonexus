using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Documents.Services;

public readonly record struct RawCharRange(int Start, int End);

/// <summary>
/// Maps normalized text indices back to exact UTF-16 character ranges in raw DocumentChunk.Content.
/// Mirrors TextNormalizationHelpers.NormalizeKey
/// (Trim -> full-string \s+ collapse -> NFKC -> ToLowerInvariant).
/// </summary>
public sealed partial class NormalizedSourceSpanMap
{
    public string NormalizedText { get; }
    public IReadOnlyList<RawCharRange> CharSpans { get; }

    private NormalizedSourceSpanMap(string normalizedText, IReadOnlyList<RawCharRange> charSpans)
    {
        NormalizedText = normalizedText;
        CharSpans = charSpans;
    }

    public static NormalizedSourceSpanMap Build(string? rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new NormalizedSourceSpanMap(string.Empty, Array.Empty<RawCharRange>());
        }

        var trimStart = 0;
        var trimEnd = rawContent.Length;
        while (trimStart < trimEnd && char.IsWhiteSpace(rawContent[trimStart])) trimStart++;
        while (trimEnd > trimStart && char.IsWhiteSpace(rawContent[trimEnd - 1])) trimEnd--;

        if (trimStart >= trimEnd)
        {
            return new NormalizedSourceSpanMap(string.Empty, Array.Empty<RawCharRange>());
        }

        var normalizedBuilder = new StringBuilder(trimEnd - trimStart);
        var charSpans = new List<RawCharRange>(trimEnd - trimStart);

        var cursor = trimStart;
        foreach (var match in MultiWhitespaceRegex().EnumerateMatches(rawContent.AsSpan(trimStart, trimEnd - trimStart)))
        {
            var wsStart = trimStart + match.Index;
            var wsEnd = wsStart + match.Length;
            if (wsStart > cursor)
            {
                AppendNonWhitespaceRun(rawContent, cursor, wsStart, normalizedBuilder, charSpans);
            }

            normalizedBuilder.Append(' ');
            charSpans.Add(new RawCharRange(wsStart, wsEnd));
            cursor = wsEnd;
        }

        if (cursor < trimEnd)
        {
            AppendNonWhitespaceRun(rawContent, cursor, trimEnd, normalizedBuilder, charSpans);
        }

        return new NormalizedSourceSpanMap(normalizedBuilder.ToString(), charSpans);
    }

    /// <summary>
    /// Resolves source file IDs touched by any occurrence of quote in chunkContent.
    /// Returns ("ChunkSpans" or "QuoteSpan") precision marker alongside distinct ordered SourceFileIds.
    /// </summary>
    public static (IReadOnlyList<Guid> FileIds, string MatchPrecision) ResolveQuoteSourceFiles(
        string chunkContent,
        string? quote,
        IReadOnlyList<SegmentSourceSpan> orderedSpans)
    {
        if (orderedSpans.Count == 0)
        {
            return (Array.Empty<Guid>(), "ChunkSpans");
        }

        List<Guid> FallbackFileIds() => orderedSpans.Select(s => s.SourceFileId).Distinct().ToList();
        if (string.IsNullOrWhiteSpace(quote))
        {
            return (FallbackFileIds(), "ChunkSpans");
        }

        var normQuote = TextNormalizationHelpers.NormalizeKey(quote);
        if (string.IsNullOrEmpty(normQuote))
        {
            return (FallbackFileIds(), "ChunkSpans");
        }

        var map = Build(chunkContent);
        if (string.IsNullOrEmpty(map.NormalizedText))
        {
            return (FallbackFileIds(), "ChunkSpans");
        }

        // Character ranges are monotonic and cover each normalized occurrence.
        // Merge overlapping occurrences once, then intersect source spans by binary search.
        var matches = new List<RawCharRange>();
        var searchStart = 0;
        while (searchStart <= map.NormalizedText.Length - normQuote.Length)
        {
            var foundAt = map.NormalizedText.IndexOf(normQuote, searchStart, StringComparison.Ordinal);
            if (foundAt < 0) break;

            var range = new RawCharRange(map.CharSpans[foundAt].Start,
                map.CharSpans[foundAt + normQuote.Length - 1].End);
            if (matches.Count > 0 && range.Start <= matches[^1].End)
            {
                matches[^1] = new RawCharRange(matches[^1].Start, Math.Max(matches[^1].End, range.End));
            }
            else
            {
                matches.Add(range);
            }
            searchStart = foundAt + 1;
        }

        if (matches.Count == 0)
        {
            return (FallbackFileIds(), "ChunkSpans");
        }

        var matchedFileIds = new List<Guid>();
        var seenFileIds = new HashSet<Guid>();
        foreach (var span in orderedSpans)
        {
            var low = 0;
            var high = matches.Count;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (matches[mid].End <= span.ChunkStartOffset) low = mid + 1;
                else high = mid;
            }

            if (low < matches.Count
                && matches[low].Start < (long)span.ChunkStartOffset + span.ChunkLength
                && seenFileIds.Add(span.SourceFileId))
            {
                matchedFileIds.Add(span.SourceFileId);
            }
        }

        if (matchedFileIds.Count == 0)
        {
            return (FallbackFileIds(), "ChunkSpans");
        }

        return (matchedFileIds, "QuoteSpan");
    }

    private static void AppendNonWhitespaceRun(
        string rawContent,
        int runStart,
        int runEnd,
        StringBuilder normalizedBuilder,
        List<RawCharRange> charSpans)
    {
        var run = rawContent.Substring(runStart, runEnd - runStart);
        var fullRunNormalized = run.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

        // ASCII normalization preserves one UTF-16 character per source position.
        // Avoid constructing and normalizing a list of individual graphemes.
        if (System.Text.Ascii.IsValid(run))
        {
            normalizedBuilder.Append(fullRunNormalized);
            for (var i = runStart; i < runEnd; i++)
                charSpans.Add(new RawCharRange(i, i + 1));
            return;
        }

        // A single grapheme (including ligatures, combining sequences and emoji)
        // already has exactly the same raw range for every normalized character.
        if (StringInfo.GetNextTextElementLength(run) == run.Length)
        {
            AppendNormalizedCluster(runStart, runEnd, fullRunNormalized, normalizedBuilder, charSpans);
            return;
        }

        var elements = new List<(int Start, int End, string Norm)>();
        var enumerator = StringInfo.GetTextElementEnumerator(run);
        while (enumerator.MoveNext())
        {
            var elemStartRel = enumerator.ElementIndex;
            var elemText = enumerator.GetTextElement();
            var elemEndRel = elemStartRel + elemText.Length;
            var elemNorm = elemText.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            elements.Add((runStart + elemStartRel, runStart + elemEndRel, elemNorm));
        }

        if (MatchesConcatenation(elements, fullRunNormalized))
        {
            foreach (var elem in elements)
            {
                AppendNormalizedCluster(elem.Start, elem.End, elem.Norm, normalizedBuilder, charSpans);
            }
            return;
        }

        var coalesced = CoalesceToMatchFullRun(rawContent, elements, fullRunNormalized);
        foreach (var group in coalesced)
        {
            AppendNormalizedCluster(group.Start, group.End, group.Norm, normalizedBuilder, charSpans);
        }
    }

    private static List<(int Start, int End, string Norm)> CoalesceToMatchFullRun(
        string rawContent,
        List<(int Start, int End, string Norm)> elements,
        string fullRunNormalized)
    {
        var groups = new List<(int Start, int End, string Norm)>();
        var currentIndex = 0;
        var normOffset = 0;

        while (currentIndex < elements.Count)
        {
            var matched = false;
            for (var endIdx = currentIndex; endIdx < elements.Count; endIdx++)
            {
                var startOff = elements[currentIndex].Start;
                var endOff = elements[endIdx].End;
                var combinedRaw = rawContent.Substring(startOff, endOff - startOff);
                var combinedNorm = combinedRaw.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

                if (normOffset + combinedNorm.Length <= fullRunNormalized.Length
                    && fullRunNormalized.AsSpan(normOffset, combinedNorm.Length).SequenceEqual(combinedNorm))
                {
                    var restRawStart = endOff;
                    var restRawEnd = elements[^1].End;
                    var restExpected = fullRunNormalized.AsSpan(normOffset + combinedNorm.Length);
                    if (restRawStart == restRawEnd
                        || rawContent.Substring(restRawStart, restRawEnd - restRawStart)
                            .Normalize(NormalizationForm.FormKC)
                            .ToLowerInvariant()
                            .AsSpan()
                            .SequenceEqual(restExpected))
                    {
                        groups.Add((startOff, endOff, combinedNorm));
                        normOffset += combinedNorm.Length;
                        currentIndex = endIdx + 1;
                        matched = true;
                        break;
                    }
                }
            }

            if (!matched)
            {
                groups.Add((elements[currentIndex].Start, elements[^1].End, fullRunNormalized[normOffset..]));
                break;
            }
        }

        return groups;
    }

    private static bool MatchesConcatenation(List<(int Start, int End, string Norm)> elements, string fullRunNormalized)
    {
        var totalLen = 0;
        foreach (var e in elements) totalLen += e.Norm.Length;
        if (totalLen != fullRunNormalized.Length) return false;

        var offset = 0;
        foreach (var e in elements)
        {
            if (!fullRunNormalized.AsSpan(offset, e.Norm.Length).SequenceEqual(e.Norm)) return false;
            offset += e.Norm.Length;
        }
        return true;
    }

    private static void AppendNormalizedCluster(
        int rawStart,
        int rawEnd,
        string normCluster,
        StringBuilder normalizedBuilder,
        List<RawCharRange> charSpans)
    {
        if (normCluster.Length == 0) return;
        normalizedBuilder.Append(normCluster);
        for (var i = 0; i < normCluster.Length; i++)
        {
            charSpans.Add(new RawCharRange(rawStart, rawEnd));
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}
