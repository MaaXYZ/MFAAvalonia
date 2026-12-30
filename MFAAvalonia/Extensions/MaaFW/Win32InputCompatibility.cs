using MaaFramework.Binding;
using MFAAvalonia.Configuration;
using MFAAvalonia.Helper.Converters;
using System;

namespace MFAAvalonia.Extensions.MaaFW;

internal static class Win32InputCompatibility
{
    internal static Win32InputMethod? Parse(object? value, bool keyboard)
    {
        if (!Enum.TryParse<Win32InputMethod>(value?.ToString(), ignoreCase: true, out var method) || !Enum.IsDefined(method))
            return null;
        if (keyboard && method == Win32InputMethod.AnchoredTouch) return null;
        // The legacy PostThreadMessage value is still parsed by the binding, but the native implementation was removed.
        return method == (Win32InputMethod)16 ? Win32InputMethod.PostMessage : method;
    }

    internal static Win32InputMethod Read(InstanceConfiguration config, bool keyboard)
    {
        var key = keyboard ? ConfigurationKeys.Win32ControlKeyboardType : ConfigurationKeys.Win32ControlMouseType;
        var stored = config.GetValue(key, Win32InputMethod.SendMessage, Win32InputMethod.None,
            new UniversalEnumConverter<Win32InputMethod>());
        return Parse(stored, keyboard) ?? Win32InputMethod.SendMessage;
    }
}
