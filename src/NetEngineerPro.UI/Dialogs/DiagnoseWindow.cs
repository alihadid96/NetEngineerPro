using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Dialogs;

public sealed class StepRow : ObservableObject
{
    StepStatus _status; string _detail = "";
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public StepStatus Status { get => _status; set { Set(ref _status, value); Raise(nameof(Symbol)); Raise(nameof(Brush)); } }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string Symbol => Status switch { StepStatus.Ok => "✓", StepStatus.Warning => "!", StepStatus.Failed => "✕", StepStatus.Skipped => "–", StepStatus.Running => "…", _ => "○" };
    public string Brush => Status switch { StepStatus.Ok => "Ok", StepStatus.Warning => "Warn", StepStatus.Failed => "Error", StepStatus.Running => "Accent", _ => "TextMuted" };
}

/// <summary>One-click "Diagnose Port" (spec §12): 14 steps with live progress, explicit authorization for active tests, evidence-based result.</summary>
public sealed class DiagnoseWindow : DialogBase
{
    readonly Device _device;
    readonly Port _port;
    readonly ObservableCollection<StepRow> _steps = new();
    readonly CheckBox _kgCable = new() { Content = "A known-good patch cable was tried on this port" };
    readonly CheckBox _kgEndpoint = new() { Content = "A known-good endpoint (e.g. laptop) was tried on this port and got no link" };
    readonly CheckBox _kgWorks = new() { Content = "The same endpoint/cable works on another port" };
    readonly StackPanel _result = new();
    readonly Button _start;
    readonly Button _export;
    DiagnosticReport? _report;
    public bool AutoConfirm { get; set; }

    public DiagnoseWindow(Device d, Port p) : base($"{Loc.T("diagnose")} — {d} {p.Name}", 980, 760)
    {
        _device = d; _port = p;
        foreach (var (t, i) in DiagnosePortWorkflow.StepTitles.Select((t, i) => (t, i))) _steps.Add(new StepRow { Number = i + 1, Title = t });
        _start = Ui.Button("Start diagnosis", async () => await RunAsync(), "", accent: true);
        _export = Ui.Button("Export report…", () => { if (_report != null) ExportDialog.Export(ReportBuilder.PortReport(_report, AppHost.Project!), $"diagnosis-{d.Hostname}-{p.Name.Replace('/', '-')}"); }, "");
        _export.IsEnabled = false;
        var steps = new ItemsControl { ItemsSource = _steps, ItemTemplate = StepTemplate() };
        var left = new StackPanel { Width = 380, Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(Ui.Text("Optional: results of manual swap tests (raise confidence)", 12.5, true));
        left.Children.Add(_kgCable); left.Children.Add(_kgEndpoint); left.Children.Add(_kgWorks);
        left.Children.Add(Ui.Muted("A switch port is only classified as confirmed defective when a known-good cable and endpoint fail on it and work elsewhere. A disconnected port is never assumed defective."));
        left.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });
        left.Children.Add(steps);
        var grid = new Grid { Margin = new Thickness(18) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        var header = Ui.Row(_start, _export, Ui.Button(Loc.T("close"), Close), d.Origin == DataOrigin.Simulated ? Ui.Badge("SIMULATED SWITCH", "Warn") : new TextBlock());
        Grid.SetColumnSpan(header, 2); grid.Children.Add(header);
        var ls = new ScrollViewer { Content = left }; Grid.SetRow(ls, 1); grid.Children.Add(ls);
        var rs = new ScrollViewer { Content = _result }; Grid.SetRow(rs, 1); Grid.SetColumn(rs, 1); grid.Children.Add(rs);
        _result.Children.Add(Ui.Muted("Press Start. Passive checks run first; an active cable test is only proposed when the port is down or erroring and the switch supports it — you will be asked to confirm because it can interrupt the link."));
        Content = grid;
    }

    static DataTemplate StepTemplate()
    {
        var f = new FrameworkElementFactory(typeof(DockPanel));
        f.SetValue(MarginProperty, new Thickness(0, 0, 0, 6));
        var sym = new FrameworkElementFactory(typeof(TextBlock));
        sym.SetBinding(TextBlock.TextProperty, new Binding("Symbol"));
        sym.SetValue(WidthProperty, 22.0); sym.SetValue(TextBlock.FontSizeProperty, 14.0); sym.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        sym.SetBinding(TextBlock.ForegroundProperty, new Binding("Brush") { Converter = ResourceBrushConverter.Instance });
        sym.SetValue(DockPanel.DockProperty, Dock.Left);
        f.AppendChild(sym);
        var col = new FrameworkElementFactory(typeof(StackPanel));
        var t = new FrameworkElementFactory(typeof(TextBlock)); t.SetBinding(TextBlock.TextProperty, new Binding("Title")); t.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var dtl = new FrameworkElementFactory(typeof(TextBlock)); dtl.SetBinding(TextBlock.TextProperty, new Binding("Detail")); dtl.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); dtl.SetValue(TextBlock.FontSizeProperty, 11.5); dtl.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        col.AppendChild(t); col.AppendChild(dtl);
        f.AppendChild(col);
        return new DataTemplate { VisualTree = f };
    }

    public async Task<DiagnosticReport?> RunAsync()
    {
        if (!AppHost.RequirePermission(Permission.RunPassiveDiagnostics)) return null;
        _start.IsEnabled = false;
        foreach (var s in _steps) { s.Status = StepStatus.Pending; s.Detail = ""; }
        _result.Children.Clear();
        _result.Children.Add(Ui.Muted("Running…"));
        var progress = new Progress<DiagnosticStep>(st => { var row = _steps[st.Number - 1]; row.Status = st.Status; row.Detail = st.Detail; });
        var wf = AppHost.Get<DiagnosePortWorkflow>();
        var opts = new DiagnoseOptions
        {
            KnownGoodCableTried = _kgCable.IsChecked == true, KnownGoodEndpointTried = _kgEndpoint.IsChecked == true, KnownGoodEndpointWorksElsewhere = _kgWorks.IsChecked == true,
            AllowActiveCableTest = AppHost.Can(Permission.RunDisruptiveDiagnostics) || AppHost.Smoke,
        };
        try
        {
            _report = await Task.Run(() => wf.RunAsync(_device, _port, opts, ConfirmAsync, progress, AppHost.User.Account));
            ShowResult(_report);
            _export.IsEnabled = true;
            return _report;
        }
        catch (Exception e)
        {
            _result.Children.Clear();
            _result.Children.Add(Ui.Text("The diagnosis could not complete: " + e.Message, 13, true, "Error", true));
            return null;
        }
        finally { _start.IsEnabled = true; }
    }

    Task<bool> ConfirmAsync(CableTestSupport support, Port p) => Dispatcher.InvokeAsync(() =>
    {
        if (AutoConfirm) return true;
        var msg = $"Run an active cable test on {_device} {p.Name}?\n\nMethod: {support.Method}\nVerification: {support.Level}\n\n{support.Explanation}\n\n" +
                  (support.Disruptive ? "⚠ This test can interrupt the link and any connected device for several seconds.\n\n" : "") +
                  "Commands:\n" + string.Join("\n", support.Steps.Select(s => "  " + s.Command)) +
                  (p.IsUplink ? "\n\n⚠ THIS IS AN UPLINK — testing it can disconnect everything behind this switch." : "");
        var ok = MessageBox.Show(this, msg, Loc.T("confirm.title"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (ok && p.IsUplink) ok = MessageBox.Show(this, "Confirm again: test an UPLINK port?", Loc.T("confirm.title"), MessageBoxButton.YesNo, MessageBoxImage.Stop, MessageBoxResult.No) == MessageBoxResult.Yes;
        return ok;
    }).Task;

    void ShowResult(DiagnosticReport r)
    {
        _result.Children.Clear();
        var a = r.Assessment; var prim = a.Primary;
        var head = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12) };
        head.SetResourceReference(Border.BackgroundProperty, "Surface");
        var hs = new StackPanel();
        hs.Children.Add(Ui.Text($"Device: {r.Device}   ·   Manufacturer: {r.Device.Vendor}   ·   Interface: {r.Port.Name}", 13));
        hs.Children.Add(Ui.Text($"Administrative status: {r.Port.AdminStatus}   ·   Operational status: {r.Port.OperStatus}", 13));
        if (r.CableTest != null) hs.Children.Add(Ui.Text($"Cable diagnostic: {string.Join(", ", r.CableTest.Pairs.Select(p => $"Pair {p.Pair} {p.Status}{(p.FaultDistanceMeters is { } f ? $" at {f:0} m" : p.LengthMeters is { } l ? $" {l:0} m" : "")}"))}", 13));
        else hs.Children.Add(Ui.Text($"Cable diagnostic: {(r.CableSupport?.CanRun == true ? "not run" : "not available")} — {r.CableSupport?.Explanation}", 13, false, "TextMuted", true));
        if (prim.FaultDistanceMeters is { } fd) hs.Children.Add(Ui.Text($"Estimated fault distance: {fd:0} meters from switch", 14, true, "Warn"));
        var problem = prim.Problem is not (ProblemType.Healthy or ProblemType.UnknownCause);
        hs.Children.Add(Ui.Text(problem ? $"Verdict: {Labels.Problem(prim.Problem)} — {Labels.Confidence(prim.Confidence)} (port state: {a.StatusLabel})" : $"Verdict: {a.StatusLabel}", 15, true,
            a.VisualState is PortVisualState.ConfirmedFault || problem && prim.Severity <= Severity.Major ? "Error" : problem && prim.Severity == Severity.Minor ? "Warn" : a.VisualState is PortVisualState.SuspectedFault or PortVisualState.HighErrors ? "Warn" : "Ok", true));
        head.Child = hs;
        _result.Children.Add(head);
        foreach (var d in a.Diagnoses)
        {
            var c = new StackPanel();
            c.Children.Add(Ui.Row(Ui.Badge(d.Severity.ToString(), Ui.SeverityBrush(d.Severity)), Ui.Badge("Confidence: " + Labels.Confidence(d.Confidence), "Surface2", "Text"), d.PhysicalInterventionRequired ? Ui.Badge("Physical intervention", "Warn") : new TextBlock(), Ui.Text(Labels.Problem(d.Problem), 15, true)));
            c.Children.Add(Ui.Text("Probable cause: " + d.ProbableCause, 13, false, "Text", true));
            if (d.Evidence.Count > 0) { c.Children.Add(Ui.Text("Supporting evidence", 12.5, true)); foreach (var e in d.Evidence) c.Children.Add(Ui.Text("• " + e, 12.5, false, "TextMuted", true)); }
            if (d.Recommendations.Count > 0) { c.Children.Add(Ui.Text("Recommended actions", 12.5, true)); foreach (var e in d.Recommendations) c.Children.Add(Ui.Text("→ " + e, 12.5, false, "Text", true)); }
            if (d.AdditionalTests.Count > 0) c.Children.Add(Ui.Text("Additional tests: " + string.Join("; ", d.AdditionalTests), 12.5, false, "TextMuted", true));
            _result.Children.Add(Ui.Card(c));
        }
        if (r.HistoryNotes.Count > 0) _result.Children.Add(Ui.Card(Ui.Col(r.HistoryNotes.Select(h => (UIElement)Ui.Text(h, 12.5, false, "Text", true)).ToArray()), "History"));
        if (r.Limitations.Count > 0) _result.Children.Add(Ui.Card(Ui.Col(r.Limitations.Select(h => (UIElement)Ui.Text(h, 12.5, false, "Warn", true)).ToArray()), "Limitations"));
        if (r.Cli?.Transcript.Count > 0 || r.CableTest != null)
        {
            var t = string.Join("\n\n", (r.Cli?.Transcript ?? new()).Select(x => $"> {x.Command}\n{x.Output}")) + (r.CableTest != null ? $"\n\n--- cable test raw output ---\n{r.CableTest.RawOutput}" : "");
            var exp = new Expander { Header = "Command transcript (read-only commands sent)", Content = new TextBox { Text = t, IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
            exp.SetResourceReference(ForegroundProperty, "Text");
            _result.Children.Add(exp);
        }
    }
}
