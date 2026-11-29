using System.Diagnostics;
using System.ComponentModel;

namespace HomelabCtl.Agent;

/// <summary>What a command printed and how it exited.</summary>
public sealed record CommandResult(int ExitCode, string Output)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs the system's commands (shutdown.exe, sc.exe, poweroff, getsysinfo): faked in the tests.</summary>
public interface ICommandRunner
{
    /// <exception cref="InvalidOperationException">It can't be started (e.g. it isn't there).</exception>
    Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    /// <summary>Starts it and lets it run on its own: an update's installer, which stops the agent.</summary>
    /// <exception cref="InvalidOperationException">It can't be started.</exception>
    void Start(string file, IReadOnlyList<string> arguments);
}

/// <summary>Real processes, without a window, with their output (stdout and stderr) read whole.</summary>
public sealed class ProcessRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var process = Launch(file, arguments, redirect: true);
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return new CommandResult(process.ExitCode, (await output + await error).Trim());
    }

    public void Start(string file, IReadOnlyList<string> arguments) => Launch(file, arguments, redirect: false).Dispose();

    private static Process Launch(string file, IReadOnlyList<string> arguments, bool redirect)
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        // On the NAS the agent runs on its own C runtime (LD_LIBRARY_PATH): QTS's tools need theirs.
        info.Environment.Remove("LD_LIBRARY_PATH");
        try
        {
            return Process.Start(info)!;
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Can't run {file}: {ex.Message}", ex);
        }
    }
}
