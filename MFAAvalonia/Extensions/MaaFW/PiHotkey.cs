using System;
using System.IO;

namespace MFAAvalonia.Extensions.MaaFW;

internal static class PiHotkey
{
    // Win32 VK, Android KeyEvent, Linux evdev (KEY_*).
    private static (int Win, int Android, int Linux) Codes(string key)
    {
        if (key.Length == 1 && char.IsAsciiLetterUpper(key[0]))
        {
            // evdev is organized by physical keyboard row, not alphabetically.
            ReadOnlySpan<byte> letters = [30, 48, 46, 32, 18, 33, 34, 35, 23, 36, 37, 38, 50,
                49, 24, 25, 16, 19, 31, 20, 22, 47, 17, 45, 21, 44];
            return (key[0], 29 + key[0] - 'A', letters[key[0] - 'A']);
        }
        if (key.Length == 1 && char.IsAsciiDigit(key[0]))
            return (key[0], 7 + key[0] - '0', key == "0" ? 11 : key[0] - '0' + 1);
        if (key.StartsWith('F') && int.TryParse(key.AsSpan(1), out var f) && f is >= 1 and <= 24)
            return (0x6F + f, f <= 12 ? 130 + f : 0, f <= 10 ? 58 + f : f <= 12 ? 76 + f : 170 + f);
        return key switch
        {
            "CTRL" or "CONTROL" => (17, 113, 29), "SHIFT" => (16, 59, 42), "ALT" => (18, 57, 56),
            "WIN" or "META" => (91, 117, 125), "ENTER" or "RETURN" => (13, 66, 28),
            "ESC" or "ESCAPE" => (27, 111, 1), "SPACE" => (32, 62, 57), "TAB" => (9, 61, 15),
            "BACK" or "BACKSPACE" => (8, 67, 14), "DELETE" => (46, 112, 111),
            "UP" => (38, 19, 103), "DOWN" => (40, 20, 108), "LEFT" => (37, 21, 105), "RIGHT" => (39, 22, 106),
            "HOME" => (36, 122, 102), "END" => (35, 123, 107), "INSERT" => (45, 124, 110),
            "PAGEUP" or "PRIOR" => (33, 92, 104), "PAGEDOWN" or "NEXT" => (34, 93, 109),
            _ => default
        };
    }

    internal static int KeyCode(string key, MaaControllerTypes controller, bool useWin32VkCode)
    {
        var codes = Codes(key.ToUpperInvariant());
        var code = controller switch
        {
            MaaControllerTypes.Win32 or MaaControllerTypes.Browser or MaaControllerTypes.Win32ChildSession => codes.Win,
            MaaControllerTypes.Adb => codes.Android,
            MaaControllerTypes.Linux or MaaControllerTypes.WlRoots => useWin32VkCode ? codes.Win : codes.Linux,
            // TODO(binding): additional backends need their own key tables, not a Win32 fallback.
            _ => 0
        };
        return code > 0 ? code : throw new InvalidDataException($"{controller} 不支持快捷键：{key}。");
    }
}
