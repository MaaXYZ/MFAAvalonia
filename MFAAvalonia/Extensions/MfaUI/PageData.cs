using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MFAAvalonia.Extensions.MfaUI;

// Root declarations are trusted project configuration. Requests can only select a root by alias.
internal static class PageData
{
    private static readonly string[] Types = [".json", ".png", ".jpg", ".jpeg", ".webp", ".txt", ".md", ".log", ".html", ".htm"];
    internal sealed record HtmlReport(Uri Source);

    private static object List(string path, JsonElement request)
    {
        const int max = 500;
        var paged = request.TryGetProperty("pagination", out var options);
        int Number(string key, int fallback, int upper)
        {
            if (!paged) return fallback;
            if (options.ValueKind != JsonValueKind.Object) throw new PageError("invalid_pagination");
            if (!options.TryGetProperty(key, out var value)) return fallback;
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n > 0 && n <= upper
                ? n : throw new PageError("invalid_pagination");
        }

        var page = Number("page", 1, int.MaxValue);
        var pageSize = Number("pageSize", max, max);
        var offset = (long)(page - 1) * pageSize;
        var entries = new DirectoryInfo(path).EnumerateFileSystemInfos()
            .Where(f => Valid(f.Name)
                && (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0
                && (f is DirectoryInfo || Types.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToArray();
        var items = entries.Skip((int)Math.Min(offset, entries.Length)).Take(pageSize).Select(f => new
        {
            name = f.Name, directory = f is DirectoryInfo, size = (f as FileInfo)?.Length, modifiedAt = f.LastWriteTimeUtc
        }).ToArray();
        return paged ? new { items, page, pageSize, total = entries.Length, hasMore = offset + items.Length < entries.Length } : items;
    }

    private static bool Valid(string part) => part.Length > 0 && part.Trim() == part && !part.EndsWith('.')
        && !part.Any(char.IsControl) && !part.Contains(':') && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string Resolve(string root, string declaration, string relative)
    {
        const string project = "{PROJECT_DIR}/resource/";
        const string user = "{PI_USER_DATA_DIR}/";
        declaration = declaration.Replace('\\', '/');
        var folder = declaration.StartsWith(project, StringComparison.Ordinal) ? "resource/" + declaration[project.Length..]
            : declaration.StartsWith(user, StringComparison.Ordinal) ? declaration[user.Length..] : throw new PageError("invalid_root");
        var parts = folder.TrimEnd('/').Split('/');
        if (new[] { "config", "agent", "logs", "backup", "temp", "runtimes", ".git" }.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
            throw new PageError("invalid_root");
        var path = root;
        foreach (var part in parts) Descend(part);
        if (!Directory.Exists(path)) throw new PageError("invalid_root");
        if (relative.Length > 0)
            foreach (var part in relative.Replace('\\', '/').Split('/')) Descend(part);
        return path;

        void Descend(string part)
        {
            if (!Valid(part)) throw new PageError("invalid_path");
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new PageError("invalid_path");
        }
    }

    internal static object Read(string root, ExtensionPage page, string method, JsonElement request)
    {
        var alias = request.GetProperty("root").GetString();
        var relative = request.GetProperty("path").GetString() ?? "";
        if (alias == null || !page.DataRoots.TryGetValue(alias, out var declaration)) throw new PageError("invalid_root");
        var path = Resolve(root, declaration, relative);
        if (method == "data.list") return List(path, request);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (relative.Length == 0 || method switch
            {
                "data.readJson" => ext != ".json",
                "data.image" => ext is not (".png" or ".jpg" or ".jpeg" or ".webp"),
                "data.openReport" => ext is not (".txt" or ".md" or ".log" or ".html" or ".htm"),
                _ => true
            }) throw new PageError("unsupported_file");
        // HTML is loaded directly by a separate native WebView, never serialized into the SDK response.
        if (ext is ".html" or ".htm" && File.Exists(path)) return new HtmlReport(new Uri(path));
        var limit = method switch
        {
            "data.readJson" => 8 * 1024 * 1024,
            "data.image" => 4 * 1024 * 1024,
            _ => 512 * 1024
        };
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new PageError("file_too_large");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (method == "data.image")
        {
            var type = ext == ".jpg" ? "jpeg" : ext[1..];
            return $"data:image/{type};base64," + Convert.ToBase64String(bytes);
        }
        if (method == "data.openReport") return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var json = bytes.AsSpan();
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[Encoding.UTF8.Preamble.Length..];
        return JsonSerializer.Deserialize<JsonElement>(json, new JsonSerializerOptions { MaxDepth = 48 });
    }
}
