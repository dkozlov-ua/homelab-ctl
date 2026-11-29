using System.Globalization;

namespace HomelabCtl.Agent;

/// <summary>
/// agent.log next to agent.json, and the console: a line per event (an app connected, a power request, a failure).
/// Past 1 MB it moves to agent.log.1, so it never fills the NAS's system disk or the PC's.
/// </summary>
public sealed class AgentLog(string path, TextWriter? console = null, TimeProvider? time = null)
{
    public const long MaxBytes = 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Path { get; } = path;

    public void Info(string message)
    {
        var line = $"{_time.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}  {message}";
        lock (_lock)
        {
            console?.WriteLine(line);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
                if (File.Exists(Path) && new FileInfo(Path).Length > MaxBytes) File.Move(Path, Path + ".1", overwrite: true);
                File.AppendAllText(Path, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // A full disk mustn't stop the agent: the console still has it.
            }
            catch (UnauthorizedAccessException)
            {
                // Run by hand without the rights to the log (e.g. --show as a user): the console still has it.
            }
        }
    }
}
