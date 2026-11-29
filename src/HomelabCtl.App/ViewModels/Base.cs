using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace HomelabCtl.App.ViewModels;

/// <summary>Drives the colour of an indicator; App.axaml maps it to the palette, as UPS Tools does.</summary>
public enum Tone
{
    Neutral,
    Good,
    Warning,
    Bad,
}

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// A button's action. Async ones can't run twice at once (a second click while the first runs does nothing), and
/// the tests await them (<see cref="ExecuteAsync"/>). What goes wrong is the action's to report.
/// </summary>
public sealed class Command(Func<object?, Task> run, Func<object?, bool>? canRun = null) : ICommand
{
    private bool _running;

    public Command(Action run, Func<bool>? canRun = null)
        : this(_ => { run(); return Task.CompletedTask; }, canRun is null ? null : _ => canRun())
    {
    }

    public static Command Async(Func<Task> run, Func<bool>? canRun = null) => new(_ => run(), canRun is null ? null : _ => canRun());

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running && (canRun?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter) => await ExecuteAsync(parameter);

    public async Task ExecuteAsync(object? parameter = null)
    {
        if (!CanExecute(parameter)) return;
        _running = true;
        Refresh();
        try
        {
            await run(parameter);
        }
        finally
        {
            _running = false;
            Refresh();
        }
    }

    /// <summary>What it can do changed: the button is enabled or not again.</summary>
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
