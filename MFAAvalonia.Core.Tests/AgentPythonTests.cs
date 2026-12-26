using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// Covers the faulthandler bootstrap for Python Agents: the pure decision rules
/// (which are unit-testable everywhere) plus a real-process tier that launches CPython,
/// proves faulthandler.is_enabled(), and that a fatal-signal traceback reaches stderr.
/// The process tier skips cleanly when no interpreter is on PATH.
/// </summary>
public class AgentPythonTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"mfa-python-{Guid.NewGuid():N}");

    public AgentPythonTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // -------------------------------------------------------------------------------------
    // Pure decision rules: the "-X faulthandler" fallback gate.
    // -------------------------------------------------------------------------------------

    [Theory]
    // The actual M9A shape: bare interpreter, -u, script, socket id. No env-suppressing option,
    // so nothing to inject — the PYTHONFAULTHANDLER environment variable already covers it.
    [InlineData("/opt/M9A/python/bin/python3", "-u|agent/main.py|4567", false)]
    // -E suppresses the environment variable, so the interpreter option is required. Forward
    // slashes keep the case meaningful on Linux CI too: Path.GetFileName* does not treat "\" as
    // a separator there, and a Linux deployment would never carry backslash paths.
    [InlineData("/opt/env/python.exe", "-E|-u|/data/mfa/agent/main.py|1234", true)]
    // -I implies -E.
    [InlineData("python", "-I|agent.py|1", true)]
    // Clustered short options carrying an uppercase E/I.
    [InlineData("python3.13", "-sE|-B|a.py|9", true)]
    [InlineData("python", "-uE|a.py", true)]
    [InlineData("python", "-IE|a.py", true)]
    // Lowercase -i means interactive, not isolated: a cluster without an uppercase E/I is a miss.
    [InlineData("python3", "-Ee|a.py", false)]
    // -E after the script is an argument for the Agent itself, not a start-up option.
    [InlineData("python", "a.py|-E|1", false)]
    // -c/-m/-- terminate start-up option parsing.
    [InlineData("python", "-c|-E|code", false)]
    [InlineData("python", "--|-E|a.py", false)]
    // A -X or -W value that happens to be next must not be mistaken for a start-up script.
    [InlineData("python", "-X|importtime|-E|a.py", true)]
    [InlineData("python", "-W|ignore|-E|a.py", true)]
    [InlineData("python", "-Wignore", false)]
    // CPython has no long-form spelling for -E/-I (verified), so these never match.
    [InlineData("python", "--ignore-environment|a.py", false)]
    [InlineData("python", "--isolated|a.py", false)]
    // Wrappers and non-interpreter executables are never targeted for -X injection.
    [InlineData("uv", "python|-E|a.py", false)]
    [InlineData("py.exe", "-3|-E|a.py", false)]
    [InlineData("python-config", "--prefix", false)]
    // Case-insensitive interpreter name, and .exe stripping.
    [InlineData("Python3", "-E|a.py", true)]
    [InlineData("python3.exe", "-E|a.py", true)]
    [InlineData("pythonw", "-E|gui.py", true)]
    public void FaulthandlerXOptionGateMatchesSpec(string executable, string argsPipe, bool expected)
    {
        var args = argsPipe.Length == 0 ? Array.Empty<string>() : argsPipe.Split('|');
        Assert.Equal(expected, AgentPython.ShouldInjectFaulthandlerXOption(executable, args));
    }

    [Theory]
    [InlineData("-X|faulthandler", true)]
    [InlineData("-X|faulthandler=0", true)]
    [InlineData("-Xfaulthandler", true)]
    [InlineData("-Xfaulthandler=1", true)]
    // Comma-packed -X is inert in CPython (verified): faulthandler never gets enabled by it,
    // so it must NOT count as an explicit request.
    [InlineData("-X|importtime,faulthandler", false)]
    // A script that merely carries the word is not an -X request.
    [InlineData("faulthandler_demo.py", false)]
    [InlineData("-E|-u|agent/main.py", false)]
    public void HasFaulthandlerOptionRecognizesOnlyWorkingXForms(string argsPipe, bool expected)
    {
        Assert.Equal(expected, AgentPython.HasFaulthandlerOption(argsPipe.Split('|')));
    }

    [Fact]
    public void InjectionPlacesXOptionBeforeEverythingElse()
    {
        var args = new List<string> { "-E", "-u", "/abs/agent/main.py", "27321" };
        Assert.True(AgentPython.TryEnableFaulthandlerViaXOption(args, "/opt/python3", isPythonProcess: true,
            faulthandlerExplicitlyDisabled: false));
        Assert.Equal(["-X", "faulthandler", "-E", "-u", "/abs/agent/main.py", "27321"], args);
    }

    [Fact]
    public void InjectionIsIdempotentSoRetryLoopsCannotDoubleIt()
    {
        // StartSingleAgentAsync retries reuse the argument list; a second pass sees the option
        // already present (via HasFaulthandlerOption) and must not add it again.
        var args = new List<string> { "-E", "a.py" };
        Assert.True(AgentPython.TryEnableFaulthandlerViaXOption(args, "python3", true, false));
        Assert.False(AgentPython.TryEnableFaulthandlerViaXOption(args, "python3", true, false));
        Assert.Equal(1, args.Count(a => a == "faulthandler"));
    }

    [Theory]
    [InlineData(false, false)]  // non-Python Agent: untouched
    [InlineData(true, true)]    // explicit user off-switch (empty value): never resurrected
    public void InjectionRespectsItsGuards(bool isPythonProcess, bool explicitlyDisabled)
    {
        var args = new List<string> { "-E", "a.py" };
        var before = args.ToArray();
        Assert.False(AgentPython.TryEnableFaulthandlerViaXOption(args, "python3", isPythonProcess, explicitlyDisabled));
        Assert.Equal(before, args);
    }

    // -------------------------------------------------------------------------------------
    // Pure decision rules: the PYTHONFAULTHANDLER environment variable.
    // -------------------------------------------------------------------------------------

    [Fact]
    public void PythonAgentReceivesFaulthandlerEnvironmentVariable()
    {
        var psi = new ProcessStartInfo();
        psi.Environment.Remove(AgentPython.FaulthandlerEnvironmentVariable);
        AgentPython.ApplyChildProcessEnvironmentVariables(psi, isPythonProcess: true, ["-u", "agent.py"]);
        Assert.Equal("1", psi.Environment[AgentPython.FaulthandlerEnvironmentVariable]);
        Assert.Equal("utf-8", psi.Environment["PYTHONIOENCODING"]);
        Assert.Equal("1", psi.Environment["PYTHONUTF8"]);
    }

    [Fact]
    public void NonPythonAgentReceivesNoPythonEnvironmentVariables()
    {
        var psi = new ProcessStartInfo();
        psi.Environment.Remove(AgentPython.FaulthandlerEnvironmentVariable);
        psi.Environment.Remove("PYTHONIOENCODING");
        psi.Environment.Remove("PYTHONUTF8");
        AgentPython.ApplyChildProcessEnvironmentVariables(psi, isPythonProcess: false, ["-E", "server"]);
        Assert.False(psi.Environment.ContainsKey(AgentPython.FaulthandlerEnvironmentVariable));
        Assert.False(psi.Environment.ContainsKey("PYTHONIOENCODING"));
        Assert.False(psi.Environment.ContainsKey("PYTHONUTF8"));
    }

    [Theory]
    [InlineData("")]      // CPython's documented off switch
    [InlineData("0")]     // every non-empty value enables; keep the user's value verbatim
    [InlineData("yes")]
    public void ExistingFaulthandlerEnvironmentValueIsNeverOverwritten(string preset)
    {
        var psi = new ProcessStartInfo();
        psi.Environment[AgentPython.FaulthandlerEnvironmentVariable] = preset;
        AgentPython.ApplyChildProcessEnvironmentVariables(psi, isPythonProcess: true, ["agent.py"]);
        Assert.Equal(preset, psi.Environment[AgentPython.FaulthandlerEnvironmentVariable]);
    }

    [Fact]
    public void AgentArgsThatAlreadyRequestFaulthandlerSkipTheEnvironmentVariable()
    {
        var psi = new ProcessStartInfo();
        psi.Environment.Remove(AgentPython.FaulthandlerEnvironmentVariable);
        AgentPython.ApplyChildProcessEnvironmentVariables(psi, isPythonProcess: true, ["-X", "faulthandler", "a.py"]);
        Assert.False(psi.Environment.ContainsKey(AgentPython.FaulthandlerEnvironmentVariable));
    }

    [Theory]
    [InlineData("python3", "/usr/bin/python3", "", true)]
    [InlineData("python3.13", "/usr/bin/python3.13", "", true)]
    [InlineData("Py", "C:\\tools\\Py", "", false)]          // conservative: only "python" substring or .py
    [InlineData("bin/start", "/opt/app/bin/start", "", false)]
    [InlineData("bin/start", "/opt/app/bin/start", "agent/main.py|1", true)] // .py fallback
    [InlineData("bin/start", "/opt/app/bin/start", "main|1", false)]
    [InlineData("uv", "/usr/bin/uv", "python|agent.py|1", true)] // wrapper: script arg decides
    public void IsPythonProcessMatchesNamesAndScriptArgs(string program, string exe, string argsPipe, bool expected)
    {
        var args = argsPipe.Length == 0 ? Array.Empty<string>() : argsPipe.Split('|');
        Assert.Equal(expected, AgentPython.IsPythonProcess(program, exe, args));
    }

    // -------------------------------------------------------------------------------------
    // Real-process tier: prove the flags we assemble actually enable faulthandler in CPython.
    // -------------------------------------------------------------------------------------

    private static (string FileName, string[] PreArgs)? FindPython()
    {
        var candidates = new List<(string File, string[] Pre)>
        {
            ("python3", []),
            ("python", []),
        };
        if (OperatingSystem.IsWindows())
            candidates.Add(("py", ["-3"]));
        foreach (var (file, pre) in candidates)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = file,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (var p in pre) psi.ArgumentList.Add(p);
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("import sys;print('OK',sys.version_info[0])");
                psi.Environment.Remove("PYTHONFAULTHANDLER");
                using var proc = Process.Start(psi);
                if (proc == null) continue;
                var output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(10000);
                if (proc.HasExited && proc.ExitCode == 0 && output.StartsWith("OK"))
                    return (file, pre);
            }
            catch (Exception) { }
        }
        return null;
    }

    private sealed record RunResult(string Stdout, string Stderr, int ExitCode);

    private RunResult RunPython(string script, string[] extraOptions, string[] scriptArgs,
        IReadOnlyDictionary<string, string?> env)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.py");
        File.WriteAllText(path, script, new UTF8Encoding(false));
        var python = FindPython();
        Assert.SkipWhen(python == null, "No CPython interpreter found on PATH");
        var psi = new ProcessStartInfo
        {
            FileName = python!.Value.FileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var p in python.Value.PreArgs) psi.ArgumentList.Add(p);
        foreach (var o in extraOptions) psi.ArgumentList.Add(o);
        psi.ArgumentList.Add(path);
        foreach (var a in scriptArgs) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env)
        {
            if (v == null) psi.Environment.Remove(k);
            else psi.Environment[k] = v;
        }
        using var proc = Process.Start(psi)!;
        var so = proc.StandardOutput.ReadToEnd();
        var se = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(30000), "Python probe did not exit in time");
        return new RunResult(so, se, proc.ExitCode);
    }

    private static Dictionary<string, string?> Env(params (string, string?)[] pairs)
        => pairs.ToDictionary(p => p.Item1, p => p.Item2);

    private const string EnabledProbe = "import faulthandler,sys;print(faulthandler.is_enabled())";

    // signal.raise_signal is the cross-platform way to deliver SIGILL to the current process:
    // on POSIX it raises the signal (exit 128+4=132), on Windows CPython routes it through the
    // same fault handler and exits nonzero. os.kill() would NOT work here — on Windows it becomes
    // TerminateProcess and bypasses faulthandler entirely.
    private const string Crasher = "import signal;signal.raise_signal(signal.SIGILL)";

    [Fact]
    public void PlainCpythonWithoutAnyFlagDoesNotEnableFaulthandler()
    {
        // Guards the premise of the whole PR: default CPython stays silent on SIGILL.
        var r = RunPython(EnabledProbe, [], [], Env(("PYTHONFAULTHANDLER", null)));
        Assert.Equal("False", r.Stdout.Trim());
    }

    [Fact]
    public void EnvironmentVariableEnablesFaulthandlerOnPlainLaunch()
    {
        var r = RunPython(EnabledProbe, [], [], Env(("PYTHONFAULTHANDLER", "1")));
        Assert.Equal("True", r.Stdout.Trim());
    }

    [Fact]
    public void DashESuppressesEnvironmentVariableWhichIsWhyTheXOptionExists()
    {
        // The exact failure mode PR 1 works around: -E makes PYTHONFAULTHANDLER=1 inert.
        var r = RunPython(EnabledProbe, ["-E"], [], Env(("PYTHONFAULTHANDLER", "1")));
        Assert.Equal("False", r.Stdout.Trim());
    }

    [Fact]
    public void XOptionEnablesFaulthandlerDespiteDashE()
    {
        var r = RunPython(EnabledProbe, ["-X", "faulthandler", "-E"], [], Env(("PYTHONFAULTHANDLER", null)));
        Assert.Equal("True", r.Stdout.Trim());
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public void SigillWithFaulthandlerWritesTracebackToStderr()
    {
        // Simulates the drop_core AVX2 crash without importing anything: raising SIGILL inside a
        // child process only, never in the test host.
        var r = RunPython(Crasher, ["-X", "faulthandler", "-E"], ["4567"], Env(("PYTHONFAULTHANDLER", null)));
        Assert.Contains("Fatal Python error", r.Stderr);
        Assert.Contains(".py", r.Stderr); // Python frame naming the crashing script
        Assert.True(r.ExitCode != 0, $"expected nonzero exit, got {r.ExitCode}");
        if (!OperatingSystem.IsWindows())
            Assert.Equal(132, r.ExitCode); // 128 + SIGILL on POSIX
    }

    [Fact]
    public void SigillWithoutFaulthandlerLeavesStderrSilent()
    {
        // The pre-fix behavior: exit code alone (132) with zero diagnostics. This is what the
        // PR prevents; kept here so the contrast is testable, not just historical.
        var r = RunPython(Crasher, ["-E"], ["4567"], Env(("PYTHONFAULTHANDLER", null)));
        Assert.DoesNotContain("Fatal Python error", r.Stderr);
        Assert.Equal("", r.Stderr.Trim());
    }

    [Fact]
    public void OrdinaryPythonExceptionsStillReachStderrUnchanged()
    {
        var r = RunPython("raise ValueError('boom')", ["-X", "faulthandler"], [],
            Env(("PYTHONFAULTHANDLER", "1")));
        Assert.Contains("Traceback", r.Stderr);
        Assert.Contains("ValueError: boom", r.Stderr);
    }

    [Fact]
    public void SocketIdStaysLastAfterInjection()
    {
        // The agent protocol hands the socket id as the final positional argument; the -X pair
        // must not displace it.
        var r = RunPython("import sys;print(len(sys.argv));print(sys.argv[-1])",
            ["-X", "faulthandler", "-E"], ["-u", "x", "SOCK42"], Env(("PYTHONFAULTHANDLER", null)));
        var lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("SOCK42", lines[^1].Trim());
    }

    [Fact]
    public void ConcurrentPythonProbesStayEnabled()
    {
        // Multi-agent equivalent: several interpreter launches racing, each must see the env
        // variable honoured independently.
        Assert.SkipWhen(FindPython() == null, "No CPython interpreter found on PATH");
        var results = new RunResult[6];
                var tasks = Enumerable.Range(0, 6).Select(i => Task.Run(() =>
        {
            results[i] = RunPython(EnabledProbe, [], [], Env(("PYTHONFAULTHANDLER", "1")));
        })).ToArray();
        Assert.True(Task.WhenAll(tasks).Wait(TimeSpan.FromSeconds(60)));
        Assert.All(results, r => Assert.Equal("True", r!.Stdout.Trim()));
    }

    [Fact]
    public void NonPythonChildNeverSeesTheFaulthandlerVariable()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "POSIX shell used as the non-Python agent");
        var script = Path.Combine(_dir, "printenv.sh");
        File.WriteAllText(script, "#!/bin/sh\nif [ -z \"${PYTHONFAULTHANDLER+set}\" ]; then echo ABSENT; else echo PRESENT=$PYTHONFAULTHANDLER; fi\n",
            new UTF8Encoding(false));
        Process.Start("chmod", $"+x \"{script}\"")!.WaitForExit(5000);
        var psi = new ProcessStartInfo
        {
            FileName = script,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        psi.Environment.Remove(AgentPython.FaulthandlerEnvironmentVariable);
        // A non-Python agent through the production helper:
        AgentPython.ApplyChildProcessEnvironmentVariables(psi, isPythonProcess: false, ["--serve"]);
        using var proc = Process.Start(psi)!;
        var output = proc.StandardOutput.ReadToEnd().Trim();
        proc.WaitForExit(10000);
        Assert.Equal("ABSENT", output);
    }

    [Fact]
    public void PythonAgentThroughHelperGetsEnabledFaulthandler()
    {
        // End-to-end through the production env-application method: plain launch (M9A shape),
        // faulthandler ends up enabled via PYTHONFAULTHANDLER=1, and SIGILL yields a traceback.
        var psi = new ProcessStartInfo();
        psi.Environment.Remove(AgentPython.FaulthandlerEnvironmentVariable);
        AgentPython.ApplyChildProcessEnvironmentVariables(psi, isPythonProcess: true,
            ["-u", "agent/main.py", "27321"]);
        Assert.Equal("1", psi.Environment[AgentPython.FaulthandlerEnvironmentVariable]);

        var r = RunPython(Crasher, ["-u"], ["27321"],
            Env(("PYTHONFAULTHANDLER", psi.Environment[AgentPython.FaulthandlerEnvironmentVariable])));
        Assert.Contains("Fatal Python error", r.Stderr);
    }

    [Fact]
    public void PythonAgentWithDashEThroughFullDecisionChainGetsXOptionAndTraceback()
    {
        // Reproduces the resource-author edge: python3 -E -u agent/main.py <sock>. The production
        // gate injects -X faulthandler at the front; the resulting command line must produce a
        // traceback on SIGILL even though the env variable is inert under -E.
        var args = new List<string> { "-E", "-u", "agent/main.py", "27321" };
        Assert.True(AgentPython.TryEnableFaulthandlerViaXOption(args, "/opt/python/bin/python3",
            isPythonProcess: true, faulthandlerExplicitlyDisabled: false));
        Assert.Equal(["-X", "faulthandler", "-E", "-u", "agent/main.py", "27321"], args);

        // Interpreter options from the rewritten command line: everything before the script token.
        var r = RunPython(Crasher, args.Take(4).ToArray(), ["27321"],
            Env(("PYTHONFAULTHANDLER", null)));
        Assert.Contains("Fatal Python error", r.Stderr);
    }
}
