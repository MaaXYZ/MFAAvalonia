using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using MaaFramework.Binding;
using MFAAvalonia.Extensions.MaaFW;
using System;
using System.IO;

namespace MFAAvalonia.Android;

[global::Android.App.ApplicationAttribute]
public sealed class MainApplication : AvaloniaAndroidApplication<App>
{
    public MainApplication(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate()
    {
        AndroidCrashDiagnostics.Install(this);
        try
        {
            AndroidCrashDiagnostics.SetPhase("asset-bootstrap");
            AndroidAssetBootstrap.EnsureExtracted(this);
            AndroidCrashDiagnostics.SetPhase("maa-logging");
            ConfigureMaaLogging();
            // Avalonia initializes App in the application, before the first activity.
            AndroidCrashDiagnostics.SetPhase("avalonia-application");
            base.OnCreate();
        }
        catch (Exception ex)
        {
            AndroidCrashDiagnostics.Record("application-on-create", ex);
            throw;
        }
    }

    private static void ConfigureMaaLogging()
    {
        try
        {
            var logDirectory = Path.Combine(
                AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                "debug");
            Directory.CreateDirectory(logDirectory);
            MaaProcessor.Global.SetOption_LogDir(logDirectory);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("MFAAvalonia", $"Maa log initialization failed: {ex}");
        }
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
            .WithInterFont();
    }
}
