using System;
using System.Collections.Generic;
using MaaFramework.Binding;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// ADB 扫描子进程与主进程之间传输设备列表的格式。
/// </summary>
internal static class AdbDeviceWire
{
    // AdbScreencapMethods / AdbInputMethods 是 ulong 枚举，MaaFramework 对普通设备返回的 Default 高位为 1。
    // 按数字传输时 Newtonsoft 读到的是 BigInteger，还原不了枚举；两端统一按枚举名传输。
    private static readonly JsonConverter[] Converters = [new StringEnumConverter()];

    public static string Serialize(IReadOnlyList<AdbDeviceInfo> devices) =>
        JsonConvert.SerializeObject(devices, Converters);

    public static List<AdbDeviceInfo> Deserialize(string json) =>
        JsonConvert.DeserializeObject<List<AdbDeviceInfo>>(json, Converters)
            ?? throw new InvalidOperationException("ADB 扫描进程返回了无效结果。");
}
