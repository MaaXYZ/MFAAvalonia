using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MFAAvalonia.Helper;

namespace MFAAvalonia.Extensions.MfaUI;

// Page names and keys are data, never path components. No access to MFA settings.
internal static class PageStorage
{
    private const int Quota = 256 * 1024;

    internal static object Execute(string root, string page, string method, JsonElement request)
    {
        var key = request.GetProperty("key").GetString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128) throw new PageError("invalid_key");
        var scope = request.TryGetProperty("scope", out var field) ? field.GetString() : "page";
        var owner = scope switch
        {
            "page" => page.ToUpperInvariant(),
            "project" => "",
            "instance" => Instances.InstanceTabBarViewModel.ActiveTab?.InstanceId ?? throw new PageError("no_instance"),
            _ => throw new PageError("invalid_scope")
        };
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{MaaFW.MaaProcessor.Interface?.Name}\0{scope}:{owner}")));
        var folder = Path.Combine(root, "pages");
        var file = Path.Combine(folder, id + ".json");
        if (File.Exists(file) && new FileInfo(file).Length > Quota) throw new PageError("quota_exceeded");
        var data = File.Exists(file)
            ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllBytes(file)) ?? []
            : new Dictionary<string, JsonElement>();
        switch (method)
        {
            case "storage.get": return data.TryGetValue(key, out var value) ? value : null!;
            case "storage.set": data[key] = request.GetProperty("value"); break;
            case "storage.remove": if (!data.Remove(key)) return false; break;
            default: throw new PageError("invalid_method");
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(data);
        if (json.Length > Quota) throw new PageError("quota_exceeded");
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temp, json);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
        return true;
    }
}
