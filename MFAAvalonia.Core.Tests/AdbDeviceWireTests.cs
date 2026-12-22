using MFAAvalonia.Extensions.MaaFW;
using MaaFramework.Binding;
using System;
using Xunit;

namespace MFAAvalonia.Core.Tests
{
    public class AdbDeviceWireTests
    {
        private static AdbDeviceInfo Device(AdbScreencapMethods screencapMethods, AdbInputMethods inputMethods) => new(
            "MuMu安卓设备-MuMuPlayer v5+", "/usr/bin/adb", "127.0.0.1:16384", screencapMethods, inputMethods, null!, null!);

        // 回归：MaaFramework 给普通设备填的 Default 高位为 1，按数字传输后无法反序列化，扫到设备即失败。
        [Theory]
        [InlineData(AdbScreencapMethods.Default, AdbInputMethods.Default)]
        [InlineData(AdbScreencapMethods.EmulatorExtras, AdbInputMethods.Default)]
        [InlineData(AdbScreencapMethods.EmulatorExtras, AdbInputMethods.All)]
        [InlineData(AdbScreencapMethods.None, AdbInputMethods.None)]
        [InlineData(AdbScreencapMethods.Encode | AdbScreencapMethods.RawByNetcat, AdbInputMethods.AdbShell | AdbInputMethods.Maatouch)]
        public void RoundTripsEveryEmittedMethodFlag(AdbScreencapMethods screencapMethods, AdbInputMethods inputMethods)
        {
            var original = Device(screencapMethods, inputMethods);

            var restored = Assert.Single(AdbDeviceWire.Deserialize(AdbDeviceWire.Serialize([original])));

            Assert.Equal(original.Name, restored.Name);
            Assert.Equal(original.AdbPath, restored.AdbPath);
            Assert.Equal(original.AdbSerial, restored.AdbSerial);
            Assert.Equal(screencapMethods, restored.ScreencapMethods);
            Assert.Equal(inputMethods, restored.InputMethods);
            Assert.Equal(original.Config, restored.Config);
            Assert.Equal(original.AgentPath, restored.AgentPath);
        }

        [Fact]
        public void RoundTripsAnEmptyList()
        {
            Assert.Empty(AdbDeviceWire.Deserialize(AdbDeviceWire.Serialize([])));
        }
    }
}
