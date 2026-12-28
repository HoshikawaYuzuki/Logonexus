using System.Text;
using Logonexus.Core.Models;

namespace Logonexus.Module.Documents.Services;

/// <summary>
/// Result of parsing a raw text document, including preserved normalized raw text and ordered DocumentChunks.
/// </summary>
public sealed record TxtParseResult(string RawContent, IReadOnlyList<DocumentChunk> Chunks);

/// <summary>
/// Parses a raw TXT/MD file into preserved raw text and an ordered list of <see cref="DocumentChunk"/> records.
/// Enforces strict character validation (no silent U+FFFD replacement, no NUL characters, no unprintable control characters).
/// </summary>
public sealed class TxtParser
{
    public const int MaxFileSizeBytes = 10 * 1024 * 1024; // 10 MB

    static TxtParser()
    {
        // Register CJK and other international code pages (Shift-JIS, GB18030, EUC-KR, Big5)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public TxtParseResult ParseFull(byte[] bytes, Guid documentCollectionId, string? languageHint = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length > MaxFileSizeBytes)
            throw new ArgumentException(
                $"File size {bytes.Length} bytes exceeds the {MaxFileSizeBytes / (1024 * 1024)} MB limit.");

        if (bytes.Length == 0)
            throw new InvalidOperationException("The uploaded file is empty.");

        var text = DetectAndDecode(bytes, languageHint);

        if (text.Contains('\0'))
            throw new ArgumentException("The file contains invalid null characters (NUL).");

        if (text.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
            throw new ArgumentException("The file contains invalid control characters.");

        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var chunks = SplitIntoChunks(normalized, documentCollectionId);

        return new TxtParseResult(normalized, chunks);
    }

    public IReadOnlyList<DocumentChunk> Parse(byte[] bytes, Guid documentCollectionId, string? languageHint = null)
    {
        return ParseFull(bytes, documentCollectionId, languageHint).Chunks;
    }

    internal static string DetectAndDecode(byte[] bytes, string? languageHint = null)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            try
            {
                return strictUtf8.GetString(bytes, 3, bytes.Length - 3);
            }
            catch (DecoderFallbackException)
            {
                throw new ArgumentException("The file contains malformed UTF-8 byte sequences.");
            }
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            var remaining = bytes.Length - 2;
            if (remaining % 2 != 0)
                throw new ArgumentException("Invalid UTF-16 LE stream: payload byte count must be even.");

            var strictLe = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
            try
            {
                return strictLe.GetString(bytes, 2, remaining);
            }
            catch (DecoderFallbackException)
            {
                throw new ArgumentException("The file contains malformed UTF-16 LE byte sequences.");
            }
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            var remaining = bytes.Length - 2;
            if (remaining % 2 != 0)
                throw new ArgumentException("Invalid UTF-16 BE stream: payload byte count must be even.");

            var strictBe = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
            try
            {
                return strictBe.GetString(bytes, 2, remaining);
            }
            catch (DecoderFallbackException)
            {
                throw new ArgumentException("The file contains malformed UTF-16 BE byte sequences.");
            }
        }

        var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            return utf8Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Fall through to legacy code-page candidates
        }

        var candidates = GetEncodingCandidates(languageHint);

        foreach (var name in candidates)
        {
            try
            {
                var enc = Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                var decoded = enc.GetString(bytes);

                if (decoded.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
                    continue;

                var reEncoded = enc.GetBytes(decoded);
                if (reEncoded.SequenceEqual(bytes))
                    return decoded;
            }
            catch
            {
                // Try next candidate
            }
        }

        throw new ArgumentException("Unable to decode file. Unsupported encoding or malformed byte sequences.");
    }

    private static string[] GetEncodingCandidates(string? languageHint)
    {
        if (!string.IsNullOrEmpty(languageHint))
        {
            var hint = languageHint.Trim().ToLowerInvariant();
            if (hint.StartsWith("zh"))
            {
                if (hint.Contains("tw") || hint.Contains("hk"))
                    return ["big5", "gb18030", "shift_jis", "euc-kr"];
                return ["gb18030", "big5", "shift_jis", "euc-kr"];
            }
            if (hint.StartsWith("ja"))
            {
                return ["shift_jis", "gb18030", "euc-kr", "big5"];
            }
            if (hint.StartsWith("ko"))
            {
                return ["euc-kr", "shift_jis", "gb18030", "big5"];
            }
        }

        return ["shift_jis", "gb18030", "euc-kr", "big5"];
    }

    internal static IReadOnlyList<DocumentChunk> SplitIntoChunks(string normalizedText, Guid documentCollectionId)
    {
        var paragraphs = normalizedText
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (paragraphs.Count == 0)
            throw new InvalidOperationException("The uploaded file contains no non-empty paragraphs.");

        var docIdStr = documentCollectionId.ToString("N");
        return paragraphs
            .Select((content, index) => new DocumentChunk
            {
                Id = Guid.NewGuid(),
                DocumentCollectionId = documentCollectionId,
                StableId = $"{docIdStr}:{index:D6}",
                Order = index,
                Content = content,
            })
            .ToList();
    }
}
