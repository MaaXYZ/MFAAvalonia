using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MFAAvalonia.Helper;

public sealed record TaskRunSummaryItem(string Name, string? ErrorMessage = null);

public sealed record TaskRunSummary(
    bool IsSuccess,
    IReadOnlyList<TaskRunSummaryItem> SucceededTasks,
    IReadOnlyList<TaskRunSummaryItem> FailedTasks,
    IReadOnlyList<TaskRunSummaryItem> SkippedTasks,
    TimeSpan? Elapsed = null,
    string? InstanceName = null);

public sealed record ExternalNotificationMessageOptions(
    bool IncludeTaskList,
    bool EnabledCustom,
    string CustomSuccessText,
    string CustomFailureText);

public sealed record ExternalNotificationLabels(
    string DefaultSuccessHeader,
    string DefaultFailureHeader,
    string SucceededLabel,
    string FailedLabel,
    string SkippedLabel,
    Func<int, string>? MoreTasksFormatter = null,
    Func<TimeSpan, string>? DurationFormatter = null);

public static class ExternalNotificationMessageBuilder
{
    public const int MaxItemsPerSection = 20;
    public const int MaxErrorLength = 80;

    private static readonly string[] SupportedPlaceholders =
    [
        "{success_list}",
        "{fail_list}",
        "{skipped_list}",
        "{success_count}",
        "{fail_count}",
        "{skipped_count}",
        "{duration}",
        "{instance}"
    ];

    public static string Build(
        TaskRunSummary? summary,
        ExternalNotificationMessageOptions options,
        ExternalNotificationLabels labels)
    {
        var isSuccess = summary?.IsSuccess ?? true;
        var baseText = options.EnabledCustom
            ? (isSuccess ? options.CustomSuccessText : options.CustomFailureText) ?? string.Empty
            : (isSuccess ? labels.DefaultSuccessHeader : labels.DefaultFailureHeader);

        if (summary == null || !options.IncludeTaskList)
            return baseText;

        var detailsBlock = BuildDetailsBlock(summary, labels);

        if (options.EnabledCustom)
        {
            if (ContainsAnyPlaceholder(baseText))
            {
                return ReplacePlaceholders(baseText, summary, labels);
            }

            var headerWithInstance = PrependInstanceName(baseText, summary.InstanceName);
            return string.IsNullOrEmpty(detailsBlock)
                ? headerWithInstance
                : string.IsNullOrEmpty(headerWithInstance)
                    ? detailsBlock
                    : $"{headerWithInstance}\n\n{detailsBlock}";
        }

        var header = PrependInstanceName(baseText, summary.InstanceName);
        return string.IsNullOrEmpty(detailsBlock)
            ? header
            : $"{header}\n{detailsBlock}";
    }

    private static bool ContainsAnyPlaceholder(string text)
        => !string.IsNullOrEmpty(text)
           && SupportedPlaceholders.Any(p => text.Contains(p, StringComparison.Ordinal));

    private static string ReplacePlaceholders(
        string template,
        TaskRunSummary summary,
        ExternalNotificationLabels labels)
    {
        var durationText = summary.Elapsed is { } elapsed
            ? FormatDuration(elapsed, labels.DurationFormatter)
            : string.Empty;

        return template
            .Replace("{success_list}", FormatItemLines(summary.SucceededTasks, includeError: false, labels.MoreTasksFormatter), StringComparison.Ordinal)
            .Replace("{fail_list}", FormatItemLines(summary.FailedTasks, includeError: true, labels.MoreTasksFormatter), StringComparison.Ordinal)
            .Replace("{skipped_list}", FormatItemLines(summary.SkippedTasks, includeError: false, labels.MoreTasksFormatter), StringComparison.Ordinal)
            .Replace("{success_count}", summary.SucceededTasks.Count.ToString(), StringComparison.Ordinal)
            .Replace("{fail_count}", summary.FailedTasks.Count.ToString(), StringComparison.Ordinal)
            .Replace("{skipped_count}", summary.SkippedTasks.Count.ToString(), StringComparison.Ordinal)
            .Replace("{duration}", durationText, StringComparison.Ordinal)
            .Replace("{instance}", summary.InstanceName ?? string.Empty, StringComparison.Ordinal);
    }

    private static string BuildDetailsBlock(TaskRunSummary summary, ExternalNotificationLabels labels)
    {
        var sections = new List<string>();

        if (!summary.IsSuccess)
        {
            AppendSection(sections, labels.FailedLabel, summary.FailedTasks, includeError: true, labels.MoreTasksFormatter);
            AppendSection(sections, labels.SucceededLabel, summary.SucceededTasks, includeError: false, labels.MoreTasksFormatter);
            AppendSection(sections, labels.SkippedLabel, summary.SkippedTasks, includeError: false, labels.MoreTasksFormatter);
        }
        else
        {
            AppendSection(sections, labels.SucceededLabel, summary.SucceededTasks, includeError: false, labels.MoreTasksFormatter);
            AppendSection(sections, labels.SkippedLabel, summary.SkippedTasks, includeError: false, labels.MoreTasksFormatter);
        }

        return string.Join("\n", sections);
    }

    private static void AppendSection(
        List<string> sections,
        string sectionLabel,
        IReadOnlyList<TaskRunSummaryItem> items,
        bool includeError,
        Func<int, string>? moreTasksFormatter)
    {
        if (items.Count == 0)
            return;

        var sb = new StringBuilder();
        sb.Append($"{sectionLabel} ({items.Count}):");
        var lines = FormatItemLines(items, includeError, moreTasksFormatter);
        if (!string.IsNullOrEmpty(lines))
        {
            sb.Append('\n').Append(lines);
        }
        sections.Add(sb.ToString());
    }

    private static string FormatItemLines(
        IReadOnlyList<TaskRunSummaryItem> items,
        bool includeError,
        Func<int, string>? moreTasksFormatter)
    {
        if (items.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        var limit = Math.Min(items.Count, MaxItemsPerSection);
        for (var i = 0; i < limit; i++)
        {
            if (i > 0)
                sb.Append('\n');

            var item = items[i];
            var name = string.IsNullOrWhiteSpace(item.Name) ? "Unknown" : item.Name.Trim();
            sb.Append("- ").Append(name);

            if (includeError)
            {
                var errorSummary = SummarizeError(item.ErrorMessage);
                if (!string.IsNullOrEmpty(errorSummary))
                    sb.Append(" (").Append(errorSummary).Append(')');
            }
        }

        if (items.Count > MaxItemsPerSection)
        {
            var moreText = moreTasksFormatter?.Invoke(items.Count) ?? $"... ({items.Count} total)";
            sb.Append('\n').Append(moreText);
        }

        return sb.ToString();
    }

    public static string? SummarizeError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
            return null;

        var firstLine = errorMessage
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => !string.IsNullOrEmpty(line));

        if (string.IsNullOrEmpty(firstLine))
            return null;

        return firstLine.Length <= MaxErrorLength
            ? firstLine
            : string.Concat(firstLine.AsSpan(0, MaxErrorLength - 3), "...");
    }

    private static string PrependInstanceName(string text, string? instanceName)
    {
        if (string.IsNullOrWhiteSpace(instanceName))
            return text;

        var trimmedInstance = instanceName.Trim();
        return string.IsNullOrEmpty(text)
            ? $"[{trimmedInstance}]"
            : $"[{trimmedInstance}] {text}";
    }

    private static string FormatDuration(TimeSpan elapsed, Func<TimeSpan, string>? formatter)
    {
        if (formatter != null)
            return formatter(elapsed);

        return $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s";
    }
}
