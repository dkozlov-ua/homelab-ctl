using HomelabCtl.Updates;

namespace HomelabCtl.Agent;

/// <summary>Which of the agent's release files updates it here.</summary>
public enum UpdateKind
{
    /// <summary>A device the releases have no agent for (Linux other than QTS): it is updated by hand.</summary>
    None,

    /// <summary>HomelabCtl-Agent-X.Y.Z-setup.exe, run silently.</summary>
    Windows,

    /// <summary>HomelabCtl-Agent-X.Y.Z-qnap-arm64.tar.gz, unpacked, and its install.sh run.</summary>
    Qnap,
}

/// <summary>
/// The agent updating itself, when an app asks (<see cref="Protocol.AgentRequest.Update"/>): the latest release's
/// file for this device, downloaded into a folder next to the configuration (administrators or root only, so nobody
/// else can swap what is run) and checked against GitHub's SHA-256, and then its installer, started on its own: it
/// stops this agent, replaces it and starts the new one, keeping the configuration. Only a newer version is
/// installed, and nothing the app sends is: it only asks.
/// </summary>
/// <param name="folder">Where the update goes, e.g. C:\ProgramData\HomelabCtl\update, or .homelab-ctl/update on the NAS.</param>
public sealed class AgentUpdater(Releases releases, ICommandRunner runner, string folder, UpdateKind kind, Version current)
{
    private readonly Lock _lock = new();
    private bool _busy;
    private string? _installer;

    public UpdateKind Kind => kind;

    /// <summary>Finds, downloads and checks the latest release; returns its version.</summary>
    /// <exception cref="InvalidOperationException">There's none newer, or it can't be had: the message says why.</exception>
    public async Task<string> PrepareAsync(CancellationToken cancellationToken)
    {
        if (kind == UpdateKind.None)
            throw new InvalidOperationException("This agent can't update itself here: the releases have no agent for this device");
        lock (_lock)
        {
            if (_busy) throw new InvalidOperationException("The agent is updating already");
            _busy = true;
        }
        try
        {
            ReleaseFile latest;
            string file;
            try
            {
                latest = await releases.LatestAsync(kind == UpdateKind.Windows ? Releases.AgentSetup : Releases.AgentQnap, cancellationToken);
                if (latest.Version <= current)
                    throw new InvalidOperationException($"The agent is up to date ({current.ToString(3)})");
                file = await releases.DownloadAsync(latest, folder, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException($"Couldn't get the update: {Releases.Reason(ex)}", ex);
            }
            _installer = kind == UpdateKind.Windows ? file : await UnpackAsync(file, cancellationToken);
            return latest.Version.ToString(3);
        }
        catch
        {
            lock (_lock) _busy = false;
            throw;
        }
    }

    /// <summary>The NAS bundle, unpacked next to it: its install.sh.</summary>
    private async Task<string> UnpackAsync(string archive, CancellationToken cancellationToken)
    {
        var unpacked = Path.Combine(folder, "homelab-ctl-agent");
        if (Directory.Exists(unpacked)) Directory.Delete(unpacked, recursive: true);
        var result = await runner.RunAsync("/bin/tar", ["-xzf", archive, "-C", folder], cancellationToken);
        var script = Path.Combine(unpacked, "install.sh");
        if (!result.Succeeded || !File.Exists(script))
            throw new InvalidOperationException($"Couldn't unpack the update: {(result.Succeeded ? "it has no install.sh" : result.Output)}");
        return script;
    }

    /// <summary>
    /// Starts what <see cref="PrepareAsync"/> got ready, on its own: the setup (Windows), or install.sh in a session
    /// of its own (the NAS), so that it carries on as it stops this agent. Its log goes next to it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing is ready, or it can't be started.</exception>
    public void Install()
    {
        try
        {
            var installer = _installer ?? throw new InvalidOperationException("No update is ready");
            if (kind == UpdateKind.Windows)
                runner.Start(installer, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", $"/LOG={Path.Combine(folder, "setup.log")}"]);
            else
                runner.Start("/bin/sh", ["-c", "exec setsid /bin/sh \"$0\" </dev/null >\"$1\" 2>&1", installer, Path.Combine(folder, "install.log")]);
        }
        catch
        {
            lock (_lock) (_busy, _installer) = (false, null);
            throw;
        }
    }
}
