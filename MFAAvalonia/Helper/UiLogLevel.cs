using System;

namespace MFAAvalonia.Helper;

/// <summary>
/// 界面日志面板的实际日志等级。
/// </summary>
public enum UiLogLevel
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Success = 3,
    Warning = 4,
    Error = 5,
    Critical = 6
}

/// <summary>
/// 用户在界面设置中选择的最低显示日志等级。
/// </summary>
public enum UiLogLevelFilterSetting
{
    FollowDefault = -1,
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warning = 4,
    Error = 5,
    Critical = 6
}

public static class UiLogLevelHelper
{
    /// <summary>
    /// 解析字符串形式的配置值（如 interface.json 中的 default_log_level）。
    /// </summary>
    public static bool TryParseLevel(string? value, out UiLogLevel level)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            level = UiLogLevel.Info;
            return false;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "trace":
            case "verbose":
                level = UiLogLevel.Trace;
                return true;
            case "debug":
                level = UiLogLevel.Debug;
                return true;
            case "info":
            case "information":
                level = UiLogLevel.Info;
                return true;
            case "success":
                level = UiLogLevel.Success;
                return true;
            case "warn":
            case "warning":
                level = UiLogLevel.Warning;
                return true;
            case "err":
            case "error":
                level = UiLogLevel.Error;
                return true;
            case "critical":
            case "fatal":
                level = UiLogLevel.Critical;
                return true;
            default:
                level = UiLogLevel.Info;
                return false;
        }
    }

    /// <summary>
    /// 判断指定等级的日志是否应显示在最低阈值 <paramref name="minLevel"/> 之下。
    /// Success 与 Info 视为同一优先级。
    /// </summary>
    public static bool ShouldDisplay(UiLogLevel level, UiLogLevel minLevel)
    {
        return NormalizeRank(level) >= NormalizeRank(minLevel);
    }

    /// <summary>
    /// 根据用户设置、资源默认值以及调试模式状态计算最终有效的最低显示等级。
    /// </summary>
    public static UiLogLevel ResolveEffectiveMinLevel(
        UiLogLevelFilterSetting userSetting,
        string? interfaceDefaultLevel,
        bool isDebugMode)
    {
        UiLogLevel baseLevel;
        if (userSetting != UiLogLevelFilterSetting.FollowDefault && Enum.IsDefined(typeof(UiLogLevel), (int)userSetting))
        {
            baseLevel = (UiLogLevel)(int)userSetting;
        }
        else if (TryParseLevel(interfaceDefaultLevel, out var parsedDefault))
        {
            baseLevel = parsedDefault;
        }
        else
        {
            baseLevel = UiLogLevel.Info;
        }

        if (isDebugMode && NormalizeRank(baseLevel) > NormalizeRank(UiLogLevel.Debug))
        {
            return UiLogLevel.Debug;
        }

        return baseLevel;
    }

    private static int NormalizeRank(UiLogLevel level)
    {
        return level == UiLogLevel.Success ? (int)UiLogLevel.Info : (int)level;
    }
}
