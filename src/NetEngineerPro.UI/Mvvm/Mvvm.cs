using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Serilog;

namespace NetEngineerPro.UI.Mvvm;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(name); return true;
    }
}

public sealed class RelayCommand : ICommand
{
    readonly Action<object?> _run;
    readonly Func<object?, bool>? _can;
    public RelayCommand(Action<object?> run, Func<object?, bool>? can = null) { _run = run; _can = can; }
    public RelayCommand(Action run, Func<bool>? can = null) : this(_ => run(), can == null ? null : _ => can()) { }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => _can?.Invoke(p) ?? true;
    public void Execute(object? p) => _run(p);
}

/// <summary>Async command: disables itself while running and reports failures to the user instead of crashing.</summary>
public sealed class AsyncCommand : ICommand
{
    readonly Func<object?, Task> _run;
    readonly Func<object?, bool>? _can;
    bool _busy;
    public AsyncCommand(Func<object?, Task> run, Func<object?, bool>? can = null) { _run = run; _can = can; }
    public AsyncCommand(Func<Task> run, Func<bool>? can = null) : this(_ => run(), can == null ? null : _ => can()) { }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => !_busy && (_can?.Invoke(p) ?? true);
    public async void Execute(object? p)
    {
        _busy = true; CommandManager.InvalidateRequerySuggested();
        try { await _run(p); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Error(e, "Command failed"); Toast.Error(e.Message); }
        finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
    }
}

public class ViewModelBase : ObservableObject
{
    bool _busy; string _status = "";
    public bool IsBusy { get => _busy; set => Set(ref _busy, value); }
    public string Status { get => _status; set => Set(ref _status, value); }

    /// <summary>Called when the page becomes visible or the project changes.</summary>
    public virtual Task LoadAsync() => Task.CompletedTask;

    protected async Task Busy(string status, Func<Task> work)
    {
        IsBusy = true; Status = status;
        try { await work(); }
        finally { IsBusy = false; if (Status == status) Status = ""; }
    }
}

public static class Extensions
{
    public static void ReplaceWith<T>(this ObservableCollection<T> c, IEnumerable<T> items)
    {
        c.Clear();
        foreach (var i in items) c.Add(i);
    }
}

/// <summary>Non-blocking notifications shown in the main window status area and as tray balloons.</summary>
public static class Toast
{
    public static event Action<string, string>? Shown;
    public static void Info(string m) => Show("info", m);
    public static void Error(string m) => Show("error", m);
    public static void Ok(string m) => Show("ok", m);
    static void Show(string kind, string m)
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) { d.BeginInvoke(() => Shown?.Invoke(kind, m)); return; }
        Shown?.Invoke(kind, m);
    }
}
