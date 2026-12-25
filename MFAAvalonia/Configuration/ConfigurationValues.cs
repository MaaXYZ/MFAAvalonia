using System.Collections.Generic;

namespace MFAAvalonia.Configuration;

internal static class ConfigurationValues
{
    // Lists, JSON tokens and models may be mutated in place. Reference equality is
    // not evidence that their serialized representation is unchanged.
    internal static bool Apply(Dictionary<string, object> target, string key, object value)
    {
        if (value is string or bool or byte or sbyte or short or ushort or int or uint or long or ulong
            or float or double or decimal or System.Enum && target.TryGetValue(key, out var old) && Equals(old, value))
            return false;
        target[key] = value;
        return true;
    }

    internal static bool Apply(Dictionary<string, object> target, IReadOnlyDictionary<string, object> changes)
    {
        var changed = false;
        foreach (var (key, value) in changes) changed |= Apply(target, key, value);
        return changed;
    }
}
