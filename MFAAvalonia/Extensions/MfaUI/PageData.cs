using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MFAAvalonia.Extensions.MfaUI;

// Root declarations are trusted project configuration. Requests can only select a root by alias.
internal static class PageData
{
    private static readonly string[] Types = [".json", ".png", ".jpg", ".jpeg", ".webp", ".txt", ".md", ".log"];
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
        if (method == "data.list")
            return new DirectoryInfo(path).EnumerateFileSystemInfos().Where(f => Valid(f.Name)
                    && (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0
                    && (f is DirectoryInfo || Types.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)))
                .Take(500).Select(f => new { name = f.Name, directory = f is DirectoryInfo }).ToArray();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (relative.Length == 0 || method switch
            {
                "data.readJson" => ext != ".json",
                "data.image" => ext is not (".png" or ".jpg" or ".jpeg" or ".webp"),
                "data.openReport" => ext is not (".txt" or ".md" or ".log"),
                _ => true
            }) throw new PageError("unsupported_file");
        var limit = method == "data.image" ? 4 * 1024 * 1024 : 512 * 1024;
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new PageError("file_too_large");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (method == "data.image")
        {
            var type = ext == ".jpg" ? "jpeg" : ext[1..];
            return $"data:image/{type};base64," + Convert.ToBase64String(bytes);
        }
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        if (method == "data.openReport") return text;
        return JsonSerializer.Deserialize<JsonElement>(text, new JsonSerializerOptions { MaxDepth = 48 });
    }
}
