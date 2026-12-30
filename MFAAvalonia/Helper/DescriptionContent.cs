using Avalonia.Controls;
using MFAAvalonia.Extensions;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper;

internal static class DescriptionContent
{
    internal static bool IsDeclared(string? description, List<string>? document = null) =>
        !string.IsNullOrWhiteSpace(description) || document is { Count: > 0 };

    internal static Task<string> ResolveAsync(string? description, List<string>? document = null,
        bool localizeResult = false)
    {
        if (!string.IsNullOrWhiteSpace(description))
        {
            // ResolveContentAsync probes the filesystem before its first await. Also keep
            // those probes off the dispatcher, not just the asynchronous file/HTTP reads.
            var localized = LanguageHelper.GetLocalizedString(description);
            return Task.Run(async () =>
            {
                var result = await localized.ResolveContentAsync(transform: false).ConfigureAwait(false);
                if (localizeResult)
                    return LanguageHelper.GetLocalizedString(result);
                return result == description ? description.ToLocalization() : result;
            });
        }

        if (document is { Count: > 0 })
        {
            try { return Task.FromResult(LanguageHelper.GetLocalizedString(Regex.Unescape(string.Join("\\n", document)))); }
            catch (ArgumentException) { return Task.FromResult(string.Join("\n", document)); }
        }
        return Task.FromResult(string.Empty);
    }

    // A generated control can disappear before its document is loaded. Only listen
    // while it is attached, and invalidate any pending result when it is removed.
    internal static void Bind(Control control, string? description, List<string>? document, Action<string> apply)
    {
        var load = new LatestDescription();
        var attached = false;
        void Refresh()
        {
            if (attached)
                _ = load.LoadAsync(description, document, apply);
        }
        void OnLanguageChanged(object? sender, LanguageHelper.LanguageEventArgs args) =>
            DispatcherHelper.PostOnMainThread(Refresh);

        control.AttachedToVisualTree += (_, _) =>
        {
            attached = true;
            LanguageHelper.LanguageChanged += OnLanguageChanged;
            Refresh();
        };
        control.DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            LanguageHelper.LanguageChanged -= OnLanguageChanged;
            load.Invalidate();
        };
    }
}

internal sealed class LatestDescription
{
    private long _revision;

    internal void Invalidate() => Interlocked.Increment(ref _revision);

    internal Task LoadAsync(string? description, List<string>? document, Action<string> apply,
        bool localizeResult = false) =>
        LoadAsync(() => DescriptionContent.ResolveAsync(description, document, localizeResult), apply);

    internal async Task LoadAsync(Func<Task<string>> resolve, Action<string> apply)
    {
        var revision = Interlocked.Increment(ref _revision);
        var language = LanguageHelper.CurrentLanguage;
        try
        {
            var content = await resolve().ConfigureAwait(false);
            if (revision != Interlocked.Read(ref _revision)) return;

            await DispatcherHelper.RunOnMainThreadAsync(() =>
            {
                if (revision == Interlocked.Read(ref _revision) && language == LanguageHelper.CurrentLanguage)
                    apply(content);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"加载说明失败：{ex.Message}");
        }
    }
}
