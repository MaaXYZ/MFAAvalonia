using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests
{
    public class UiLogFilterTests
    {
        [Theory]
        [InlineData("trace", true, UiLogLevel.Trace)]
        [InlineData("VERBOSE", true, UiLogLevel.Trace)]
        [InlineData("debug", true, UiLogLevel.Debug)]
        [InlineData("info", true, UiLogLevel.Info)]
        [InlineData("information", true, UiLogLevel.Info)]
        [InlineData("success", true, UiLogLevel.Success)]
        [InlineData("warn", true, UiLogLevel.Warning)]
        [InlineData("warning", true, UiLogLevel.Warning)]
        [InlineData("err", true, UiLogLevel.Error)]
        [InlineData("error", true, UiLogLevel.Error)]
        [InlineData("critical", true, UiLogLevel.Critical)]
        [InlineData("fatal", true, UiLogLevel.Critical)]
        [InlineData("unknown", false, UiLogLevel.Info)]
        [InlineData("", false, UiLogLevel.Info)]
        [InlineData(null, false, UiLogLevel.Info)]
        public void TryParseLevelParsesExpectedValues(string? input, bool expectedSuccess, UiLogLevel expectedLevel)
        {
            var ok = UiLogLevelHelper.TryParseLevel(input, out var level);
            Assert.Equal(expectedSuccess, ok);
            Assert.Equal(expectedLevel, level);
        }

        [Fact]
        public void ResolveEffectiveMinLevelUsesPriorityOrder()
        {
            // 用户显式设置优先级最高，覆盖资源默认值
            Assert.Equal(
                UiLogLevel.Warning,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.Warning, "debug", isDebugMode: false));

            // FollowDefault 时回退到资源默认值
            Assert.Equal(
                UiLogLevel.Debug,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.FollowDefault, "debug", isDebugMode: false));

            // 资源默认值无效或未设置时兜底为 Info
            Assert.Equal(
                UiLogLevel.Info,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.FollowDefault, null, isDebugMode: false));
            Assert.Equal(
                UiLogLevel.Info,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.FollowDefault, "invalid", isDebugMode: false));
        }

        [Fact]
        public void ResolveEffectiveMinLevelRelaxesToDebugWhenDebugModeEnabled()
        {
            // 默认 Info 在调试模式下放宽到 Debug
            Assert.Equal(
                UiLogLevel.Debug,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.FollowDefault, null, isDebugMode: true));

            // 用户设置为 Trace 时保持更细的 Trace
            Assert.Equal(
                UiLogLevel.Trace,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.Trace, null, isDebugMode: true));

            // 关闭调试模式后恢复用户/资源设定
            Assert.Equal(
                UiLogLevel.Warning,
                UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.Warning, null, isDebugMode: true) == UiLogLevel.Debug
                    ? UiLogLevelHelper.ResolveEffectiveMinLevel(UiLogLevelFilterSetting.Warning, null, isDebugMode: false)
                    : UiLogLevel.Error);
        }

        [Fact]
        public void ShouldDisplayTreatsSuccessSameAsInfo()
        {
            Assert.False(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Trace, UiLogLevel.Info));
            Assert.False(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Debug, UiLogLevel.Info));
            Assert.True(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Info, UiLogLevel.Info));
            Assert.True(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Success, UiLogLevel.Info));
            Assert.False(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Success, UiLogLevel.Warning));
            Assert.True(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Warning, UiLogLevel.Warning));
            Assert.True(UiLogLevelHelper.ShouldDisplay(UiLogLevel.Critical, UiLogLevel.Error));
        }
    }
}
