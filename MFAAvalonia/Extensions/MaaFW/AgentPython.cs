using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// Python-specific decisions for Agents launched through the MaaFramework Project Interface.
/// Deliberately BCL-only (no logging, no UI, no native bindings) so Core.Tests can compile this
/// file directly and cover the rules without loading the Avalonia application.
/// </summary>
internal static partial class AgentPython
{
    internal const string FaulthandlerEnvironmentVariable = "PYTHONFAULTHANDLER";

    /// <summary>
    /// The "-X faulthandler" interpreter option as separate argument tokens, for insertion in
    /// front of the script argument.
    /// </summary>
    internal static readonly string[] FaulthandlerXOptionArgs = ["-X", "faulthandler"];

    /// <summary>
    /// Whether an Agent executable is (most likely) CPython. Heuristic inherited from the
    /// original launch path: the configured name or the executable file name contains "python",
    /// or an argument ends with ".py". Only used to gate Python-specific environment handling,
    /// which is inert for non-Python processes, so a false positive is harmless. The stricter
    /// interpreter-name check for command-line injection lives in
    /// <see cref="ShouldInjectFaulthandlerXOption"/>.
    /// </summary>
    internal static bool IsPythonProcess(string? program, string executablePath, IReadOnlyCollection<string> args)
    {
        if (!string.IsNullOrWhiteSpace(program)
            && program.Contains("python", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(executablePath)
            && Path.GetFileName(executablePath).Contains("python", StringComparison.OrdinalIgnoreCase))
            return true;

        return args.Any(arg => arg.EndsWith(".py", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Applies the child-process environment conventions for an Agent launch.
    /// </summary>
    internal static void ApplyChildProcessEnvironmentVariables(
        ProcessStartInfo startInfo,
        bool isPythonProcess,
        IReadOnlyList<string> childArgs)
    {
        if (!OperatingSystem.IsWindows())
        {
            SetEnvironmentVariable(startInfo, "LANG", "C.UTF-8");
            SetEnvironmentVariable(startInfo, "LC_ALL", "C.UTF-8");
        }

        if (!isPythonProcess)
            return;

        // Force Python and pip to emit UTF-8 regardless of the host system locale.
        SetEnvironmentVariable(startInfo, "PYTHONIOENCODING", "utf-8");
        SetEnvironmentVariable(startInfo, "PYTHONUTF8", "1");

        // Ask CPython to install faulthandler, so that a fatal native signal inside a
        // non-portable extension module (SIGILL on a CPU without AVX2, SIGSEGV, SIGABRT, ...)
        // still produces a Python traceback on stderr instead of a silent process death.
        // Respect an explicit choice in either direction:
        //  - a PYTHONFAULTHANDLER value already on the MFA process environment (ProcessStartInfo
        //    inherits the current environment, so ContainsKey covers the user's own setting;
        //    note CPython treats every non-empty value, including "0", as enabled — an empty
        //    value is the documented off switch);
        //  - a faulthandler option written by the resource author into the Agent arguments.
        if (!startInfo.Environment.ContainsKey(FaulthandlerEnvironmentVariable)
            && !HasFaulthandlerOption(childArgs))
        {
            SetEnvironmentVariable(startInfo, FaulthandlerEnvironmentVariable, "1");
        }
    }

    /// <summary>
    /// Whether the Agent arguments already request faulthandler through a *working* -X spelling:
    /// "-X faulthandler", "-X faulthandler=0/1", or packed "-Xfaulthandler". Comma-packed forms
    /// such as "-X importtime,faulthandler" are deliberately NOT treated as a request, because
    /// CPython ignores everything after the first comma and faulthandler is never enabled by them
    /// (verified on CPython 3.13/3.14) — so those must still fall through to our enabling path.
    /// Only -X option values are inspected, so a script merely named faulthandler_demo.py is not
    /// mistaken for an explicit request.
    /// </summary>
    internal static bool HasFaulthandlerOption(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Length < 2 || arg[0] != '-' || (arg[1] != 'x' && arg[1] != 'X'))
                continue;
            if (arg.Length == 2)
            {
                if (i + 1 < args.Count && IsFaulthandlerValue(args[i + 1]))
                    return true;
            }
            else if (IsFaulthandlerValue(arg[2..]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFaulthandlerValue(string value)
        => value.Equals("faulthandler", StringComparison.OrdinalIgnoreCase)
           || value.StartsWith("faulthandler=", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Applies the "-X faulthandler" fallback in place for a Python Agent whose start-up options
    /// suppress PYTHON* environment variables. Interpreter options must precede the script token,
    /// so the option is inserted at the front. Returns true when the option was inserted, so the
    /// caller can log it; false when nothing needed changing.
    /// <paramref name="faulthandlerExplicitlyDisabled"/> must be true when the user set
    /// PYTHONFAULTHANDLER to an empty value in the MFA environment (CPython's off switch): a
    /// deliberate disable is never silently resurrected through the command line.
    /// This is the single source of truth for the injection position and guards.
    /// </summary>
    internal static bool TryEnableFaulthandlerViaXOption(
        List<string> args,
        string executablePath,
        bool isPythonProcess,
        bool faulthandlerExplicitlyDisabled)
    {
        if (faulthandlerExplicitlyDisabled
            || !isPythonProcess
            || !ShouldInjectFaulthandlerXOption(executablePath, args))
            return false;

        args.InsertRange(0, FaulthandlerXOptionArgs);
        return true;
    }

    /// <summary>
    /// Whether the "-X faulthandler" interpreter option must be injected as a fallback for the
    /// PYTHONFAULTHANDLER environment variable. That variable is ignored by CPython when started
    /// with -E, or with -I which implies -E, so a directly launched interpreter carrying such a
    /// start-up option needs the command-line form instead. Wrappers and tools whose names merely
    /// contain "python" (uv, python-config, ...) are never targeted: -X is not their option
    /// namespace and injecting it could break their startup.
    /// </summary>
    internal static bool ShouldInjectFaulthandlerXOption(
        string executablePath,
        IReadOnlyList<string> args)
    {
        if (!CPythonInterpreterNameRegex().IsMatch(Path.GetFileNameWithoutExtension(executablePath)))
            return false;

        // An explicit faulthandler option already in the interpreter arguments — on or off — is
        // the resource author's decision; never add a competing option.
        if (HasFaulthandlerOption(args))
            return false;

        // Only options that appear before the script / -c / -m token are start-up options;
        // a "-E" after the script name is just an argument for the Agent itself.
        return TakeInterpreterOptions(args).Any(IgnoreEnvironmentOptionRegex().IsMatch);
    }

    /// <summary>
    /// Matches only a directly launched CPython interpreter (python, python3, python3.13,
    /// pythonw, ...). Deliberately excludes the Windows py.exe launcher and tools such as
    /// python-config or pypy, whose option handling differs.
    /// </summary>
    [GeneratedRegex(@"^python(\d+(\.\d+)*)?w?$", RegexOptions.IgnoreCase)]
    private static partial Regex CPythonInterpreterNameRegex();

    /// <summary>
    /// Yields the leading interpreter-option tokens, stopping at the first token that ends
    /// option parsing for CPython: -c, -m, --, or the script path. ConvertPath may have quoted
    /// existing files, but options themselves are never quoted, so any token that does not
    /// start with '-' is the script and terminates the option list. Value-taking options (-X, -W)
    /// consume the following token so it cannot be mistaken for the script.
    /// </summary>
    private static IEnumerable<string> TakeInterpreterOptions(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith('-'))
                yield break;
            if (arg is "-c" or "-m" or "--")
                yield break;
            yield return arg;
            if (arg is "-X" or "-W" && i + 1 < args.Count)
                i++;
        }
    }

    // -E (ignore environment) and -I (isolated, which implies -E) suppress PYTHON* environment
    // variables. CPython has no long-form spelling for them (verified on CPython 3.13/3.14:
    // --ignore-environment/--isolated are rejected as unknown options). Short no-argument options
    // may be clustered (for example -IE, -sE), so also match a cluster drawn from the no-argument
    // option letters (enumerated empirically on CPython 3.14: B E I O P R S b d i q s t u v x) and
    // containing an uppercase E or I. Letters that consume a following value (X, W, c, m) are
    // excluded so a token cannot swallow its argument into a false match, and the trigger is
    // case-sensitive because lowercase -i means interactive, not isolated.
    [GeneratedRegex(@"^-[DEIOPSRbdiqsuvx]*[EI][DEIOPSRbdiqsuvx]*$")]
    private static partial Regex IgnoreEnvironmentOptionRegex();

    private static void SetEnvironmentVariable(ProcessStartInfo startInfo, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        startInfo.Environment[key] = value;
    }
}
