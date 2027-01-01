using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MFAAvalonia.Extensions.MfaUI;

internal sealed record PageIcon(string? Source, string? Light = null, string? Dark = null,
    string? Selected = null, bool? Tint = null)
{
    public string? Choose(bool dark, bool selected) =>
        (selected ? Selected : null) ?? (dark ? Dark : Light) ?? Source ?? Light ?? Dark;

    public static PageIcon Parse(JToken? token) => token is JObject obj
        ? new(obj.Value<string>("source"), obj.Value<string>("light"), obj.Value<string>("dark"),
            obj.Value<string>("selected"), obj.Value<bool?>("tint"))
        : new(token?.Value<string>());
}

internal sealed record ExtensionPage(string Name, string? Label, string? Description, PageIcon Icon,
    string Type, string Source, bool KeepAlive, string? FallbackLanguage)
{
    public bool IsHome { get; init; }
    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>();

    public IReadOnlyDictionary<string, string> DataRoots { get; init; } = new Dictionary<string, string>();
    public IReadOnlySet<string> RecognitionNodes { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> PipelineEntries { get; init; } = new HashSet<string>();

    private static HashSet<string> Names(JToken? value) => value is JArray names
        ? names.OfType<JValue>().Where(n => n.Type == JTokenType.String).Select(n => n.ToString())
            .Where(n => n.Length is > 0 and <= 256 && !n.Any(char.IsControl)).ToHashSet(StringComparer.Ordinal) : [];

    internal bool CanInvoke(string method, string? name) => name != null && Allows(method) && method switch
    {
        "recognition.run" => RecognitionNodes.Contains(name),
        "pipeline.run" => PipelineEntries.Contains(name),
        _ => false
    };

    // The host and the JS capability probe use the same allow-list. Never dispatch by reflection.
    internal static readonly IReadOnlyDictionary<string, string[]> Capabilities = new Dictionary<string, string[]>
    {
        ["preset.read"] = ["preset.list", "preset.get"],
        ["preset.apply"] = ["preset.apply"],
        ["data.read"] = ["data.list", "data.readJson", "data.image", "data.openReport"],
        ["node.read"] = ["node.subscribe"],
        ["task.read"] = ["status", "task.list", "task.get", "task.progress", "task.current"],
        ["task.control"] = ["task.start", "task.stop", "task.run", "task.runMany"],
        ["task.write"] = ["task.check", "task.checkAll", "task.reorder"],
        ["option.read"] = ["option.schema", "option.get", "option.validate"],
        ["option.write"] = ["option.setMany", "option.reset"],
        ["controller.read"] = ["controller.list", "controller.current", "controller.devices", "controller.isConnected"],
        ["controller.control"] = ["controller.select", "controller.selectDevice", "controller.refresh",
            "controller.connect", "controller.disconnect", "controller.reconnect"],
        ["resource.read"] = ["resource.list", "resource.current"],
        ["resource.control"] = ["resource.select"],
        ["instance.read"] = ["instance.list", "instance.current"],
        ["instance.control"] = ["instance.switch", "instance.create", "instance.close"],
        ["tasker.read"] = ["tasker.current"],
        ["preview"] = ["preview.start", "preview.stop", "preview.frame"],
        ["messaging"] = ["tabs.send"],
        ["badge"] = ["tabs.setBadge"],
        ["history.read"] = ["history.list", "history.stats"],
        ["recognition"] = ["recognition.run"],
        ["pipeline"] = ["pipeline.run"],
        ["log.read"] = ["log.list"],
        ["navigation"] = ["tabs.list", "tabs.open", "tabs.current", "tabs.home", "tabs.openTask"],
        ["screenshot"] = ["screenshot"],
        ["ui"] = ["ui.toast", "ui.alert", "ui.confirm"],
        ["storage"] = ["storage.get", "storage.set", "storage.remove"]
    };

    public bool Allows(string method) => Type == "webview" && !IsRemote && Capabilities.Any(group =>
        Permissions.Contains(group.Key) && Array.IndexOf(group.Value, method) >= 0);

    public static List<ExtensionPage> Load(string root, Action<string> warn)
    {
        var result = new List<ExtensionPage>();
        var file = Path.Combine(root, "mfa.json");
        if (!File.Exists(file)) return result;
        try
        {
            var manifest = JObject.Parse(File.ReadAllText(LocalFile(root, "mfa.json", "")));
            if (manifest.Value<int>("version") != 1 || manifest["pages"] is not JArray pages)
                throw new InvalidDataException("Expected version 1 and a pages array");
            var fallback = manifest.Value<string>("fallback_language");
            var home = manifest["home"]?.Type == JTokenType.String ? (string?)manifest["home"] : null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in pages)
            {
                try
                {
                    var name = item.Value<string>("name")?.Trim();
                    var source = item.Value<string>("source")?.Trim();
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(source))
                        throw new InvalidDataException("Missing name or source");
                    var remote = IsLink(source);
                    var inferred = remote ? "webview" :
                        Path.GetExtension(source).ToLowerInvariant() switch
                        {
                            ".md" or ".markdown" => "markdown",
                            ".html" or ".htm" => "webview",
                            _ => ""
                        };
                    var type = item.Value<string>("type") ?? inferred;
                    if (type.Length == 0 || (type != inferred && !(remote && type == "link")))
                        throw new InvalidDataException($"Invalid type/source: {name}");
                    PageIcon icon;
                    try { icon = PageIcon.Parse(item["icon"]); }
                    catch (Exception ex) { warn($"{name}: {ex.Message}"); icon = new(null); }
                    var page = new ExtensionPage(name, item.Value<string>("label"), item.Value<string>("description"),
                        icon, type, source, item.Value<bool>("keep_alive"), fallback)
                    {
                        IsHome = type != "link" && string.Equals(home, name, StringComparison.OrdinalIgnoreCase),
                        DataRoots = item["data_roots"] is JObject roots && !remote && type == "webview"
                            ? roots.Properties().Where(p => p.Value.Type == JTokenType.String)
                                .ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal)
                            : new Dictionary<string, string>(),
                        RecognitionNodes = Names(item["recognition_nodes"]),
                        PipelineEntries = Names(item["pipeline_entries"]),
                        Permissions = item["permissions"] is JArray permissions && !remote && type == "webview"
                            ? new HashSet<string>(permissions.Values<string>()!, StringComparer.Ordinal) : new HashSet<string>()
                    };
                    if (!names.Add(name)) throw new InvalidDataException($"Duplicate name: {name}");
                    result.Add(page);
                }
                catch (Exception ex) { warn($"{item.Path}: {ex.Message}"); }
            }
        }
        catch (Exception ex) { warn(ex.Message); }
        return result;
    }

    public bool IsRemote => IsLink(Source);

    public bool AllowsNavigation(Uri entry, Uri? target) => IsRemote
        ? target is { IsAbsoluteUri: true, Scheme: "https" or "http" }
        : target == entry;

    private static bool IsLink(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && uri.Host.Length > 0;

    public static string Text(IReadOnlyDictionary<string, string> messages, string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (!value.StartsWith('$')) return value;
        return messages.GetValueOrDefault(value[1..]) ?? messages.GetValueOrDefault(value) ?? fallback;
    }

    public string ResolveFile(string root, string source, string locale)
    {
        try { return LocalFile(root, source, locale); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException &&
            source.Contains("{locale}") && FallbackLanguage != null && locale != FallbackLanguage)
        {
            return LocalFile(root, source, FallbackLanguage);
        }
    }

    // Resolve declarations only, never follow a link/junction out of the project.
    public static string LocalFile(string root, string source, string locale)
    {
        source = source.Replace("{locale}", locale).Replace('\\', '/');
        const string prefix = "{PROJECT_DIR}/";
        if (source.StartsWith(prefix, StringComparison.Ordinal)) source = source[prefix.Length..];
        if (Path.IsPathRooted(source) || source.Contains(':')) throw new InvalidDataException(source);
        var path = root;
        foreach (var part in source.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == ".." || part.Trim() != part) throw new InvalidDataException(source);
            path = Path.Combine(path, part);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException(source);
        }
        if (!File.Exists(path)) throw new FileNotFoundException(source);
        return path;
    }
}
