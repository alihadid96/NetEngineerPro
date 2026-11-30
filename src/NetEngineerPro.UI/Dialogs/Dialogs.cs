using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Controls;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;

namespace NetEngineerPro.UI.Dialogs;

public abstract class DialogBase : Window
{
    protected DialogBase(string title, double width = 640, double height = 520)
    {
        Title = title; Width = width; Height = height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = Application.Current?.MainWindow is { IsVisible: true } m && m != this ? m : null;
        SetResourceReference(BackgroundProperty, "Bg");
        FlowDirection = Loc.Flow;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResizeWithGrip;
    }
}

public sealed class SplashWindow : Window
{
    readonly TextBlock _status = Ui.Text("Starting…", 12, false, "TextMuted");
    public SplashWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Width = 420; Height = 220; WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = true; Title = "NetEngineer Pro";
        SetResourceReference(BackgroundProperty, "Surface");
        var s = new StackPanel { Margin = new Thickness(28), VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/NetEngineerPro;component/Assets/app.png")), Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Left });
        s.Children.Add(Ui.Text("NetEngineer Pro", 22, true));
        s.Children.Add(Ui.Muted("Network engineering & switch management — Huawei · Cisco · Aruba · NETGEAR"));
        _status.Margin = new Thickness(0, 14, 0, 0);
        s.Children.Add(_status);
        Content = s;
    }
    public void Status(string s) => Dispatcher.Invoke(() => _status.Text = s);
}

public static class Prompt
{
    public static string? Show(string title, string message, string initial)
    {
        var w = new DialogBase2(title, 460, 200);
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 12) };
        string? result = null;
        var ok = Ui.Button("OK", () => { result = box.Text; w.DialogResult = true; }, accent: true); ok.IsDefault = true;
        var cancel = Ui.Button(Loc.T("cancel"), () => w.DialogResult = false); cancel.IsCancel = true;
        w.Content = new StackPanel { Margin = new Thickness(18), Children = { Ui.Text(message, 13, false, "Text", true), box, Ui.Row(ok, cancel) } };
        box.Focus();
        return w.ShowDialog() == true ? result : null;
    }

    sealed class DialogBase2 : DialogBase { public DialogBase2(string t, double w, double h) : base(t, w, h) { ResizeMode = ResizeMode.NoResize; } }
}

/// <summary>Exports a report document as PDF, Excel, HTML or CSV.</summary>
public static class ExportDialog
{
    public static void Export(ReportDocument doc, string baseName)
    {
        var dlg = new SaveFileDialog { FileName = $"{baseName}-{DateTime.Now:yyyyMMdd-HHmm}", Filter = "PDF document (*.pdf)|*.pdf|Excel workbook (*.xlsx)|*.xlsx|HTML page (*.html)|*.html|CSV (*.csv)|*.csv", InitialDirectory = AppPaths.Reports };
        if (dlg.ShowDialog() != true) return;
        try
        {
            Write(doc, dlg.FileName);
            Toast.Ok($"Saved {dlg.FileName}");
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    public static void Write(ReportDocument doc, string path)
    {
        var logo = Path.Combine(AppPaths.DataDir, "logo.png");
        if (File.Exists(logo)) doc.LogoPath = logo;
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".pdf": PdfReportRenderer.Render(doc, path); break;
            case ".xlsx": ExcelIO.Export(doc, path); break;
            case ".csv": File.WriteAllText(path, ReportRenderers.Csv(doc)); break;
            default: File.WriteAllText(path, ReportRenderers.Html(doc)); break;
        }
    }
}

/// <summary>
/// Change preview and execution (spec §9, §27, §41): shows the generated vendor commands, impact and verification level; requires an
/// approval note and explicit confirmation; protects uplink/management interfaces; backs up first; shows the switch output and offers rollback.
/// </summary>
public sealed class ChangeDialog : DialogBase
{
    public static void Run(Device d, Port p, ChangePlan? plan, Func<Task>? after = null)
    {
        if (plan == null) { MessageBox.Show("This operation is not supported for this switch model/firmware in this release (no verified command).", "NetEngineer Pro", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (!AppHost.RequirePermission(ChangeService.RequiredPermission(plan))) return;
        var w = new ChangeDialog(d, p, plan, after);
        w.ShowDialog();
    }

    ChangeDialog(Device d, Port p, ChangePlan plan, Func<Task>? after) : base($"{plan.Title} — {d} {p.Name}", 720, 640)
    {
        var approval = new TextBox { Height = 60, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
        var understand = new CheckBox { Content = "I reviewed the commands and the service impact, and I am authorized to change this switch." };
        var protect = new CheckBox { Content = $"{p.Name} is a protected {(p.IsUplink ? "uplink" : "management")} interface — override the protection", Visibility = p.IsUplink || p.MediaType == PortMediaType.Management ? Visibility.Visible : Visibility.Collapsed };
        protect.SetResourceReference(ForegroundProperty, "Error");
        var output = new TextBox { IsReadOnly = true, Height = 150, FontFamily = new System.Windows.Media.FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap };
        Button? rollback = null;
        var exec = Ui.Button("Execute", async () =>
        {
            if (understand.IsChecked != true) { MessageBox.Show("Confirm that you reviewed the change."); return; }
            var svc = AppHost.Get<ChangeService>();
            output.Text = "Backing up configuration and executing…";
            var r = await svc.ExecuteAsync(d, p, plan, AppHost.User, approval.Text.Trim(), protect.IsChecked == true, rollbackOnError: true);
            output.Text = (r.Success ? "SUCCESS" : "FAILED: " + r.Error) + (r.BackupId != null ? $"\nPre-change backup saved ({r.BackupId})." : "") + (r.RolledBack ? "\nRollback executed." : "") + "\n\n" + r.Output + (r.VerifyOutput.Length > 0 ? "\n--- verification ---\n" + r.VerifyOutput : "");
            if (r.Success && rollback != null) rollback.IsEnabled = plan.RollbackSteps.Count > 0;
            if (r.Success) { Toast.Ok($"{plan.Title} on {d} {p.Name}: done"); await AppHost.Get<PollingEngine>().PollAsync(d, CollectionScope.Fast); if (after != null) await after(); }
        }, "", accent: true);
        rollback = Ui.Button("Rollback", async () =>
        {
            var r = await AppHost.Get<ChangeService>().RollbackAsync(d, plan, AppHost.User, "Rollback: " + approval.Text.Trim());
            output.Text += "\n\n--- rollback ---\n" + (r.Success ? "SUCCESS\n" : "FAILED: " + r.Error + "\n") + r.Output;
        }, "");
        rollback.IsEnabled = false;
        var s = new StackPanel { Margin = new Thickness(18) };
        s.Children.Add(Ui.Row(Ui.Badge(plan.Disruptive ? "Disruptive" : "Non-disruptive", plan.Disruptive ? "Error" : "Ok"), Ui.Badge($"Commands: {plan.Verification}", plan.Verification == CapabilityLevel.FullySupported ? "Ok" : "Warn"), d.Origin == DataOrigin.Simulated ? Ui.Badge("Simulated switch — no real change", "Warn") : new TextBlock()));
        s.Children.Add(Ui.Text("Service impact", 13, true)); s.Children.Add(Ui.Text(plan.ServiceImpact, 12.5, false, "Text", true));
        s.Children.Add(Ui.Text("Commands that will be sent", 13, true));
        s.Children.Add(new TextBox { Text = plan.Preview, IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Height = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        s.Children.Add(Ui.Muted("Rollback: " + string.Join(" ; ", plan.RollbackSteps.Select(x => x.Command)) + ". A configuration backup is taken before execution when the switch supports it."));
        if (plan.Verification != CapabilityLevel.FullySupported) s.Children.Add(Ui.Text("⚠ These commands are documented by the manufacturer but have not been verified on hardware for this model in this release.", 12.5, true, "Warn", true));
        s.Children.Add(Ui.Text("Approval / change reference (recorded in the audit log)", 13, true)); s.Children.Add(approval);
        s.Children.Add(understand); s.Children.Add(protect);
        s.Children.Add(Ui.Row(exec, rollback, Ui.Button(Loc.T("close"), Close)));
        s.Children.Add(output);
        Content = new ScrollViewer { Content = s };
    }
}
