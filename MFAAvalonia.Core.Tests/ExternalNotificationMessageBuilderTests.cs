using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class ExternalNotificationMessageBuilderTests
{
    private static readonly ExternalNotificationLabels DefaultLabels = new(
        DefaultSuccessHeader: "任务已全部完成！",
        DefaultFailureHeader: "任务失败！",
        SucceededLabel: "成功",
        FailedLabel: "失败",
        SkippedLabel: "未执行",
        MoreTasksFormatter: total => $"... 等共 {total} 项");

    [Theory]
    [InlineData(false, false, "任务失败！")]
    [InlineData(false, true, "custom fail")]
    [InlineData(true, false, "任务已全部完成！")]
    [InlineData(true, true, "custom success")]
    public void MissingSummaryPreservesResult(bool success, bool custom, string expected)
    {
        var options = new ExternalNotificationMessageOptions(true, custom, "custom success", "custom fail");
        Assert.Equal(expected, ExternalNotificationMessageBuilder.Build(success, null, options, DefaultLabels));
    }

    [Fact]
    public void Build_AllSucceeded_IncludesInstanceAndSucceededList()
    {
        var summary = new TaskRunSummary(
            IsSuccess: true,
            SucceededTasks:
            [
                new TaskRunSummaryItem("日常签到"),
                new TaskRunSummaryItem("体力清理")
            ],
            FailedTasks: [],
            SkippedTasks: [],
            Elapsed: TimeSpan.FromMinutes(3).Add(TimeSpan.FromSeconds(12)),
            InstanceName: "主账号");

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: true,
            EnabledCustom: false,
            CustomSuccessText: string.Empty,
            CustomFailureText: string.Empty);

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        Assert.Equal(
            "[主账号] 任务已全部完成！\n成功 (2):\n- 日常签到\n- 体力清理",
            result);
    }

    [Fact]
    public void Build_WithFailures_PlacesFailedBeforeSucceededAndSkipped()
    {
        var summary = new TaskRunSummary(
            IsSuccess: false,
            SucceededTasks: [new TaskRunSummaryItem("日常签到")],
            FailedTasks: [new TaskRunSummaryItem("肉鸽", "Line 1 error\nLine 2 stacktrace")],
            SkippedTasks: [new TaskRunSummaryItem("领取奖励")],
            InstanceName: "小号1");

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: true,
            EnabledCustom: false,
            CustomSuccessText: string.Empty,
            CustomFailureText: string.Empty);

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        var expected =
            "[小号1] 任务失败！\n" +
            "失败 (1):\n" +
            "- 肉鸽 (Line 1 error)\n" +
            "成功 (1):\n" +
            "- 日常签到\n" +
            "未执行 (1):\n" +
            "- 领取奖励";

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Build_IncludeTaskListDisabled_FallsBackToLegacyBehavior()
    {
        var summary = new TaskRunSummary(
            IsSuccess: false,
            SucceededTasks: [new TaskRunSummaryItem("A")],
            FailedTasks: [new TaskRunSummaryItem("B", "err")],
            SkippedTasks: [],
            InstanceName: "主账号");

        var defaultOptions = new ExternalNotificationMessageOptions(
            IncludeTaskList: false,
            EnabledCustom: false,
            CustomSuccessText: "ok",
            CustomFailureText: "fail");
        Assert.Equal("任务失败！", ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, defaultOptions, DefaultLabels));

        var customOptions = new ExternalNotificationMessageOptions(
            IncludeTaskList: false,
            EnabledCustom: true,
            CustomSuccessText: "ok",
            CustomFailureText: "custom fail");
        Assert.Equal("custom fail", ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, customOptions, DefaultLabels));
    }

    [Fact]
    public void Build_CustomMessageWithPlaceholders_ReplacesAllPlaceholders()
    {
        var summary = new TaskRunSummary(
            IsSuccess: false,
            SucceededTasks: [new TaskRunSummaryItem("签到")],
            FailedTasks: [new TaskRunSummaryItem("刷图", "Timeout")],
            SkippedTasks: [new TaskRunSummaryItem("领奖")],
            Elapsed: new TimeSpan(1, 2, 3),
            InstanceName: "官服");

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: true,
            EnabledCustom: true,
            CustomSuccessText: string.Empty,
            CustomFailureText: "[{instance}] 失败{fail_count}/成功{success_count}/跳过{skipped_count} ({duration})\n失败:\n{fail_list}\n成功:\n{success_list}\n跳过:\n{skipped_list}");

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        var expected =
            "[官服] 失败1/成功1/跳过1 (1h 2m 3s)\n" +
            "失败:\n- 刷图 (Timeout)\n" +
            "成功:\n- 签到\n" +
            "跳过:\n- 领奖";

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Build_CustomMessageWithoutPlaceholders_AppendsDetailsBlock()
    {
        var summary = new TaskRunSummary(
            IsSuccess: true,
            SucceededTasks: [new TaskRunSummaryItem("签到")],
            FailedTasks: [],
            SkippedTasks: [],
            InstanceName: "B服");

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: true,
            EnabledCustom: true,
            CustomSuccessText: "跑完啦",
            CustomFailureText: string.Empty);

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        Assert.Equal("[B服] 跑完啦\n\n成功 (1):\n- 签到", result);
    }

    [Fact]
    public void Build_TruncatesLongErrorAndExcessItems()
    {
        var longError = new string('x', ExternalNotificationMessageBuilder.MaxErrorLength + 20);
        var failedTasks = Enumerable.Range(1, ExternalNotificationMessageBuilder.MaxItemsPerSection + 5)
            .Select(i => new TaskRunSummaryItem($"任务{i}", i == 1 ? longError : null))
            .ToList();

        var summary = new TaskRunSummary(
            IsSuccess: false,
            SucceededTasks: [],
            FailedTasks: failedTasks,
            SkippedTasks: []);

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: true,
            EnabledCustom: false,
            CustomSuccessText: string.Empty,
            CustomFailureText: string.Empty);

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        Assert.Contains($"... 等共 {failedTasks.Count} 项", result);
        Assert.DoesNotContain($"- 任务{ExternalNotificationMessageBuilder.MaxItemsPerSection + 1}", result);
        Assert.Contains(new string('x', ExternalNotificationMessageBuilder.MaxErrorLength - 3) + "...", result);
    }

    [Fact]
    public void Build_IncludeTaskListDisabled_StillReplacesCustomPlaceholders()
    {
        var summary = new TaskRunSummary(
            IsSuccess: true,
            SucceededTasks: [new TaskRunSummaryItem("签到")],
            FailedTasks: [],
            SkippedTasks: [],
            Elapsed: new TimeSpan(0, 1, 5),
            InstanceName: "主账号");

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: false,
            EnabledCustom: true,
            CustomSuccessText: "[{instance}] 完成 {success_count} 项 ({duration})",
            CustomFailureText: string.Empty);

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        Assert.Equal("[主账号] 完成 1 项 (0h 1m 5s)", result);
    }

    [Fact]
    public void Build_TruncatesLongTaskNameAndTotalMessageLength()
    {
        var longName = new string('A', ExternalNotificationMessageBuilder.MaxTaskNameLength + 30);
        var manyTasks = Enumerable.Range(1, ExternalNotificationMessageBuilder.MaxItemsPerSection)
            .Select(i => new TaskRunSummaryItem($"{i}-{longName}", new string('E', ExternalNotificationMessageBuilder.MaxErrorLength)))
            .ToList();

        var summary = new TaskRunSummary(
            IsSuccess: false,
            SucceededTasks: [],
            FailedTasks: manyTasks,
            SkippedTasks: []);

        var options = new ExternalNotificationMessageOptions(
            IncludeTaskList: true,
            EnabledCustom: false,
            CustomSuccessText: string.Empty,
            CustomFailureText: string.Empty);

        var result = ExternalNotificationMessageBuilder.Build(summary.IsSuccess, summary, options, DefaultLabels);

        Assert.True(result.Length <= ExternalNotificationMessageBuilder.MaxTotalMessageLength);
        Assert.EndsWith("\n...", result);
        Assert.DoesNotContain(longName, result);
    }

    [Fact]
    public void BuildCustomWebhookPayload_JsonContentType_EscapesNewlinesAndQuotes()
    {
        var info = "[主账号] 任务失败！\n失败 (1):\n- \"肉鸽\" (path\\to\\file)";
        var payload = ExternalNotificationMessageBuilder.BuildCustomWebhookPayload(
            "{\"message\": \"{message}\"}",
            info,
            "application/json");

        using var doc = JsonDocument.Parse(payload);
        Assert.Equal(info, doc.RootElement.GetProperty("message").GetString());
    }
}
