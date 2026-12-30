namespace MFAAvalonia.Extensions.MaaFW;

public sealed record MacOSWindowInfo(uint WindowId, string Name)
{
    public override string ToString() => Name;
}

public sealed record WlRootsSocketInfo(string SocketPath)
{
    public override string ToString() => SocketPath;
}

internal sealed record IOSDeviceInfo(string Udid, string Name)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Udid : $"{Name} ({Udid})";
}

internal sealed record LinuxTargetInfo(string? SocketPath, uint? GamescopeDisplay)
{
    public override string ToString() => GamescopeDisplay == null ? SocketPath ?? string.Empty
        : string.IsNullOrWhiteSpace(SocketPath) ? $"Gamescope :{GamescopeDisplay}"
        : $"Gamescope :{GamescopeDisplay} ({SocketPath})";
}
