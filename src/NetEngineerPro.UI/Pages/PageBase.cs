using System.Windows;
using System.Windows.Controls;
using NetEngineerPro.Core.Models;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Localization;
using Serilog;

namespace NetEngineerPro.UI.Pages;

/// <summary>Base for module pages: built once, refreshed on activation, project change or F5.</summary>
public abstract class PageBase : UserControl
{
    public string Key { get; set; } = "";
    public bool Singleton { get; init; } = true;
    protected NetworkProject? Project => AppHost.Project;
    bool _loading;

    protected PageBase() { SetResourceReference(BackgroundProperty, "Bg"); }

    public async Task RefreshAsync()
    {
        if (_loading || Project == null) return;
        _loading = true;
        try { await LoadAsync(); }
        catch (Exception e) { Log.Error(e, "Page {Key} failed to load", Key); Mvvm.Toast.Error($"{Loc.T("nav." + Key)}: {e.Message}"); }
        finally { _loading = false; }
    }

    protected abstract Task LoadAsync();
    public virtual void OnClosed() { }

    /// <summary>True once the page has finished its last refresh (used by the smoke test).</summary>
    public bool IsLoading => _loading;
}

/// <summary>Honest placeholder for modules scheduled for a later phase (rule 22: no placeholder presented as complete).</summary>
public sealed class PlannedPage : PageBase
{
    public PlannedPage(string key, string phase, string description)
    {
        Key = key;
        var s = new StackPanel { Margin = new Thickness(24), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
        s.Children.Add(Ui.PageHeader(Loc.T("nav." + key), null, Ui.Badge($"{Loc.T("planned")} · {phase}", "Warn")));
        s.Children.Add(Ui.Card(Ui.Col(Ui.Text(Loc.T("planned.text"), 13, false, "Text", true), new Separator { Margin = new Thickness(0, 10, 0, 10) }, Ui.Text("Scope:", 13, true), Ui.Text(description, 13, false, "TextMuted", true))));
        Content = s;
    }
    protected override Task LoadAsync() => Task.CompletedTask;
}
