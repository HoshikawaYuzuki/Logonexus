using System.Text;
using System.Text.RegularExpressions;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Workspace.Services;

public readonly record struct WorkspaceValidationResult<T>(bool Succeeded, T? Value, string? ErrorMessage)
{
    public static WorkspaceValidationResult<T> Ok(T value) => new(true, value, null);
    public static WorkspaceValidationResult<T> Fail(string errorMessage) => new(false, default, errorMessage);
}

public readonly record struct ValidatedTaskSchedule(
    DateTime? DueAtUtc,
    DateTime? ScheduledStartAtUtc,
    DateTime? ScheduledEndAtUtc,
    int? EstimatedMinutes,
    int OrderIndex);

/// <summary>
/// Centralized NFKC, surrogate, length, color, tag, enum, and schedule validation for Workspace entities.
/// </summary>
public static partial class WorkspaceValidation
{
    public const int MaxWorkspaceNameLength = 200;
    public const int MaxProjectTitleLength = 256;
    public const int MaxProjectDescriptionLength = 2000;
    public const int MaxProjectColorLength = 32;
    public const int MaxTaskTitleLength = 300;
    public const int MaxTaskDescriptionLength = 8000;
    public const int MaxChecklistTitleLength = 300;
    public const int MaxNoteTitleLength = 300;
    public const int MaxNoteContentLength = 200_000;
    public const int MaxEventTitleLength = 300;
    public const int MaxEventDescriptionLength = 2000;
    public const int MaxTagsPerItem = 20;
    public const int MaxTagLength = 48;
    public const int MaxEstimatedMinutes = 10_080; // 7 days

    public static WorkspaceValidationResult<string> ValidateRequiredTitle(
        string? raw,
        string fieldName,
        int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return WorkspaceValidationResult<string>.Fail($"{fieldName} is required.");
        }

        if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(raw))
        {
            return WorkspaceValidationResult<string>.Fail($"{fieldName} contains invalid UTF-16 characters.");
        }

        if (ContainsDisallowedControlChars(raw, allowNewlinesAndTabs: false))
        {
            return WorkspaceValidationResult<string>.Fail($"{fieldName} cannot contain control characters or line breaks.");
        }

        var normalized = TextNormalizationHelpers.CollapseWhitespace(raw).Normalize(NormalizationForm.FormKC);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return WorkspaceValidationResult<string>.Fail($"{fieldName} is required.");
        }

        if (normalized.Length > maxLength)
        {
            return WorkspaceValidationResult<string>.Fail($"{fieldName} must not exceed {maxLength} characters.");
        }

        return WorkspaceValidationResult<string>.Ok(normalized);
    }

    public static WorkspaceValidationResult<string?> ValidateOptionalDescription(
        string? raw,
        string fieldName,
        int maxLength)
    {
        if (raw is null)
        {
            return WorkspaceValidationResult<string?>.Ok(null);
        }

        if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(raw))
        {
            return WorkspaceValidationResult<string?>.Fail($"{fieldName} contains invalid UTF-16 characters.");
        }

        if (ContainsDisallowedControlChars(raw, allowNewlinesAndTabs: true))
        {
            return WorkspaceValidationResult<string?>.Fail($"{fieldName} contains invalid control characters.");
        }

        var trimmed = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (trimmed.Length == 0)
        {
            return WorkspaceValidationResult<string?>.Ok(null);
        }

        if (trimmed.Length > maxLength)
        {
            return WorkspaceValidationResult<string?>.Fail($"{fieldName} must not exceed {maxLength} characters.");
        }

        return WorkspaceValidationResult<string?>.Ok(trimmed);
    }

    public static WorkspaceValidationResult<string> ValidateNoteContent(string? raw)
    {
        if (raw is null)
        {
            return WorkspaceValidationResult<string>.Ok(string.Empty);
        }

        if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(raw))
        {
            return WorkspaceValidationResult<string>.Fail("Note content contains invalid UTF-16 characters.");
        }

        if (ContainsDisallowedControlChars(raw, allowNewlinesAndTabs: true))
        {
            return WorkspaceValidationResult<string>.Fail("Note content contains invalid control characters.");
        }

        var normalizedLineEndings = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalizedLineEndings.Length > MaxNoteContentLength)
        {
            return WorkspaceValidationResult<string>.Fail(
                $"Note content must not exceed {MaxNoteContentLength} characters.");
        }

        return WorkspaceValidationResult<string>.Ok(normalizedLineEndings);
    }

    public static WorkspaceValidationResult<string?> ValidateProjectColor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return WorkspaceValidationResult<string?>.Ok(null);
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > MaxProjectColorLength)
        {
            return WorkspaceValidationResult<string?>.Fail(
                $"Project color must not exceed {MaxProjectColorLength} characters.");
        }

        if (!SafeHexColorRegex().IsMatch(trimmed) && !SafeColorSlugRegex().IsMatch(trimmed))
        {
            return WorkspaceValidationResult<string?>.Fail(
                "Project color must be a hex code (e.g. #2563EB) or simple color token.");
        }

        return WorkspaceValidationResult<string?>.Ok(trimmed);
    }

    public static WorkspaceValidationResult<List<string>> NormalizeTags(IEnumerable<string>? rawTags)
    {
        if (rawTags is null)
        {
            return WorkspaceValidationResult<List<string>>.Ok([]);
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawTag in rawTags)
        {
            if (rawTag is null || string.IsNullOrWhiteSpace(rawTag))
            {
                return WorkspaceValidationResult<List<string>>.Fail("Tags cannot contain empty values.");
            }

            if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(rawTag))
            {
                return WorkspaceValidationResult<List<string>>.Fail("Tag contains invalid UTF-16 characters.");
            }

            if (ContainsDisallowedControlChars(rawTag, allowNewlinesAndTabs: false))
            {
                return WorkspaceValidationResult<List<string>>.Fail("Tag cannot contain control characters or line breaks.");
            }

            var normalized = TextNormalizationHelpers.CollapseWhitespace(rawTag).Normalize(NormalizationForm.FormKC);
            if (normalized.Length == 0)
            {
                return WorkspaceValidationResult<List<string>>.Fail("Tags cannot contain empty values.");
            }

            if (normalized.Length > MaxTagLength)
            {
                return WorkspaceValidationResult<List<string>>.Fail($"Each tag must not exceed {MaxTagLength} characters.");
            }

            if (seen.Add(normalized))
            {
                if (result.Count >= MaxTagsPerItem)
                {
                    return WorkspaceValidationResult<List<string>>.Fail($"No more than {MaxTagsPerItem} unique tags are allowed.");
                }
                result.Add(normalized);
            }
        }

        return WorkspaceValidationResult<List<string>>.Ok(result);
    }

    public static string? NormalizeSearchQuery(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(raw)) return null;
        return TextNormalizationHelpers.CollapseWhitespace(raw).Normalize(NormalizationForm.FormKC);
    }

    public static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    public static DateTime? NormalizeOptionalUtc(DateTime? value) =>
        value.HasValue ? NormalizeUtc(value.Value) : null;

    public static WorkspaceValidationResult<(DateTime StartAtUtc, DateTime EndAtUtc)> ValidateCalendarRange(
        DateTime startAt,
        DateTime endAt)
    {
        var startUtc = NormalizeUtc(startAt);
        var endUtc = NormalizeUtc(endAt);

        if (endUtc < startUtc)
        {
            return WorkspaceValidationResult<(DateTime, DateTime)>.Fail(
                "Calendar event EndAt must be greater than or equal to StartAt.");
        }

        return WorkspaceValidationResult<(DateTime, DateTime)>.Ok((startUtc, endUtc));
    }

    public static WorkspaceValidationResult<ValidatedTaskSchedule> ValidateTaskSchedule(
        DateTime? dueAt,
        DateTime? scheduledStartAt,
        DateTime? scheduledEndAt,
        int? estimatedMinutes,
        int orderIndex = 0)
    {
        var dueUtc = NormalizeOptionalUtc(dueAt);
        var startUtc = NormalizeOptionalUtc(scheduledStartAt);
        var endUtc = NormalizeOptionalUtc(scheduledEndAt);

        if (endUtc.HasValue && !startUtc.HasValue)
        {
            return WorkspaceValidationResult<ValidatedTaskSchedule>.Fail(
                "ScheduledStartAt is required when ScheduledEndAt is provided.");
        }

        if (startUtc.HasValue && endUtc.HasValue && endUtc.Value < startUtc.Value)
        {
            return WorkspaceValidationResult<ValidatedTaskSchedule>.Fail(
                "ScheduledEndAt must be greater than or equal to ScheduledStartAt.");
        }

        if (estimatedMinutes.HasValue && (estimatedMinutes.Value < 1 || estimatedMinutes.Value > MaxEstimatedMinutes))
        {
            return WorkspaceValidationResult<ValidatedTaskSchedule>.Fail(
                $"EstimatedMinutes must be between 1 and {MaxEstimatedMinutes}.");
        }

        if (orderIndex < 0)
        {
            return WorkspaceValidationResult<ValidatedTaskSchedule>.Fail("OrderIndex cannot be negative.");
        }

        return WorkspaceValidationResult<ValidatedTaskSchedule>.Ok(
            new ValidatedTaskSchedule(dueUtc, startUtc, endUtc, estimatedMinutes, orderIndex));
    }

    public static bool TryParseProjectStatus(string? value, out ProjectStatus status)
        => TryParseDefinedEnum(value, out status);

    public static bool TryParseTaskStatus(string? value, out TaskItemStatus status)
        => TryParseDefinedEnum(value, out status);

    public static bool TryParseTaskPriority(string? value, out TaskPriority priority)
        => TryParseDefinedEnum(value, out priority);

    private static bool TryParseDefinedEnum<TEnum>(string? value, out TEnum parsed)
        where TEnum : struct, Enum
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var trimmed = value.Trim();
        // Reject raw integer strings so only named enum values pass API boundary validation.
        if (int.TryParse(trimmed, out _)) return false;

        return Enum.TryParse(trimmed, ignoreCase: true, out parsed) && Enum.IsDefined(parsed);
    }

    private static bool ContainsDisallowedControlChars(string value, bool allowNewlinesAndTabs)
    {
        foreach (var ch in value)
        {
            if (ch == '\0') return true;
            if (!char.IsControl(ch)) continue;
            if (allowNewlinesAndTabs && (ch is '\n' or '\r' or '\t')) continue;
            return true;
        }
        return false;
    }

    [GeneratedRegex(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex SafeHexColorRegex();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_-]{0,31}$")]
    private static partial Regex SafeColorSlugRegex();
}
