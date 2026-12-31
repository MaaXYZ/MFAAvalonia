using System;
using System.Collections.Generic;
using System.IO;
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

    public bool Allows(string method) => Type == "webview" && !IsRemote && method switch
    {
        "task.list" or "status" => Permissions.Contains("task.read"),
        "task.start" or "task.stop" or "task.run" => Permissions.Contains("task.control"),
        "screenshot" => Permissions.Contains("screenshot"),
        _ => false
    };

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
