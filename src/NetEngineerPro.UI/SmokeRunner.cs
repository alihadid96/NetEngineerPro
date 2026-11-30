using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Reporting;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;
using NetEngineerPro.UI.Pages;
using Serilog;

namespace NetEngineerPro.UI;

/// <summary>
/// Automated end-to-end UI check used by CI (<c>NetEngineerPro.exe --smoke result.txt --shots dir</c>) against the built-in
/// simulated demo network: opens every module, runs Diagnose Port with auto-confirmation, asks the assistant, exports reports,
/// switches to Arabic/dark, captures screenshots and writes "DONE OK" or "DONE FAIL".
/// </summary>
public static class SmokeRunner
{
    static readonly List<string> Errors = new();
    static string _file = "";
    static string? _shots;

    static void W(string line) { File.AppendAllText(_file, line + Environment.NewLine); Log.Information("SMOKE {Line}", line); }

    public static async Task RunAsync(MainWindow main, string file, string? shots)
    {
        _file = file; _shots = shots;
        if (shots != null) Directory.CreateDirectory(shots);
        Toast.Shown += (kind, m) => { if (kind == "error") Errors.Add(m); };
        var ok = true;
        try
        {
            main.WindowState = WindowState.Normal; main.Width = 1600; main.Height = 960; main.Left = 0; main.Top = 0;
            await Settle(1500);
            W($"Project: {AppHost.Project?.Name} (simulation={AppHost.Project?.IsSimulation})");
            var devices = await AppHost.Store.GetDevicesAsync(AppHost.Project!.Id);
            W($"Devices: {devices.Count}; online {devices.Count(d => d.Status == DeviceStatus.Online)}");
            if (devices.Count < 9) { ok = false; W("FAIL expected 9 demo switches"); }

            var i = 0;
            foreach (var item in MainWindow.Items)
            {
                i++;
                ok &= await Step($"page {item.Key}", async () =>
                {
                    var page = main.Open(item.Key);
                    await WaitLoaded(page);
                    await Settle(item.Key is "topology" or "dashboard" ? 1200 : 500);
                    Shot(main, $"{i:00}-{item.Key}");
                });
            }

            ok &= await Step("port monitor ACC-HW-01", async () =>
            {
                var hw = devices.First(d => d.Hostname == "ACC-HW-01");
                var ports = await AppHost.Store.GetPortsAsync(hw.Id);
                var p17 = ports.First(p => p.Name.EndsWith("0/0/17"));
                var page = main.OpenPort(hw.Id, p17.IfIndex);
                await WaitLoaded(page); await Settle(1200);
                Shot(main, "40-port-monitor-ACC-HW-01");
            });

            ok &= await Step("diagnose ACC-HW-01 Gi0/0/17 (cable fault)", async () =>
            {
                var hw = devices.First(d => d.Hostname == "ACC-HW-01");
                var p = (await AppHost.Store.GetPortsAsync(hw.Id)).First(x => x.Name.EndsWith("0/0/17"));
                var w = new DiagnoseWindow(hw, p) { AutoConfirm = true, Owner = main };
                w.Show();
                var report = await w.RunAsync();
                await Settle(800);
                Shot(w, "41-diagnose-cable-fault");
                w.Close();
                if (report == null) throw new Exception("no report");
                W($"  primary: {report.Assessment.Primary.Problem} / {report.Assessment.Primary.Confidence}");
                if (report.Assessment.Primary.Problem != ProblemType.OpenCablePair) throw new Exception($"expected OpenCablePair, got {report.Assessment.Primary.Problem}");
                var doc = ReportBuilder.PortReport(report, AppHost.Project!);
                if (_shots != null) { ExportDialog.Write(doc, Path.Combine(_shots, "diagnosis-ACC-HW-01-17.pdf")); ExportDialog.Write(doc, Path.Combine(_shots, "diagnosis-ACC-HW-01-17.html")); }
            });

            ok &= await Step("diagnose DIST-CS-01 Gi1/0/14 (suspected port)", async () =>
            {
                var cs = devices.First(d => d.Hostname == "DIST-CS-01");
                var p = (await AppHost.Store.GetPortsAsync(cs.Id)).First(x => x.Name.EndsWith("1/0/14"));
                var w = new DiagnoseWindow(cs, p) { AutoConfirm = true, Owner = main };
                w.Show();
                var report = await w.RunAsync();
                await Settle(800);
                Shot(w, "42-diagnose-suspected-port");
                w.Close();
                W($"  primary: {report?.Assessment.Primary.Problem} / {report?.Assessment.Primary.Confidence}");
            });

            ok &= await Step("assistant", async () =>
            {
                var page = (AssistantPage)main.Open("ai");
                await page.AskAsync("Which ports have cable problems?");
                await page.AskAsync("Where is 10.20.20.112 connected?");
                await Settle(800);
                Shot(main, "43-assistant");
            });

            ok &= await Step("reports export", async () =>
            {
                if (_shots == null) return;
                foreach (var k in new[] { ReportKind.NetworkHealthDaily, ReportKind.CableAndPortFaults, ReportKind.AvailablePorts, ReportKind.SwitchInventory })
                {
                    var doc = await AppHost.Get<ReportBuilder>().BuildAsync(AppHost.Project!, k, user: AppHost.User.Account);
                    var b = Path.Combine(_shots, "report-" + k);
                    ExportDialog.Write(doc, b + ".pdf"); ExportDialog.Write(doc, b + ".xlsx"); ExportDialog.Write(doc, b + ".html"); ExportDialog.Write(doc, b + ".csv");
                    foreach (var ext in new[] { ".pdf", ".xlsx", ".html", ".csv" }) if (new FileInfo(b + ext).Length < 200) throw new Exception($"{k}{ext} too small");
                }
            });

            ok &= await Step("search", async () =>
            {
                var page = main.AddTab(new SearchPage("ACC-AR") { Key = "search:ACC-AR", Singleton = false }, "🔎 ACC-AR", "");
                await WaitLoaded(page); await Settle(500);
                Shot(main, "44-search");
            });

            ok &= await Step("dark theme", async () =>
            {
                AppHost.ApplyTheme(true);
                main.Open("dashboard"); await Settle(1200);
                Shot(main, "45-dashboard-dark");
                main.Open("ports"); await Settle(1000);
                Shot(main, "46-ports-dark");
                AppHost.ApplyTheme(false);
            });

            ok &= await Step("arabic", async () =>
            {
                Loc.Set("ar");
                await Settle(1500);
                var page = main.Open("dashboard"); await WaitLoaded(page); await Settle(1200);
                Shot(main, "47-dashboard-arabic");
                page = main.Open("faults"); await WaitLoaded(page); await Settle(800);
                Shot(main, "48-faults-arabic");
                Loc.Set("en");
                await Settle(1000);
            });

            if (Errors.Count > 0)
            {
                foreach (var e in Errors.Distinct()) W("ERROR toast: " + e);
                ok = false;
            }
        }
        catch (Exception e) { ok = false; W("FAIL " + e); }
        W(ok ? "DONE OK" : "DONE FAIL");
        await Settle(300);
        Application.Current.Shutdown(ok ? 0 : 3);
    }

    static async Task<bool> Step(string name, Func<Task> body)
    {
        var before = Errors.Count;
        try
        {
            var t = body();
            if (await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(90))) != t) { W($"FAIL {name}: timeout"); return false; }
            await t;
            if (Errors.Count > before) { W($"FAIL {name}: {string.Join(" | ", Errors.Skip(before))}"); return false; }
            W($"OK {name}");
            return true;
        }
        catch (Exception e) { W($"FAIL {name}: {e.Message}"); Log.Error(e, "Smoke step {Name}", name); return false; }
    }

    static async Task WaitLoaded(PageBase page)
    {
        await Settle(150);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (page.IsLoading && DateTime.UtcNow < until) await Task.Delay(100);
    }

    static async Task Settle(int ms)
    {
        await Task.Delay(ms);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    static void Shot(Window w, string name)
    {
        if (_shots == null) return;
        try
        {
            var el = (FrameworkElement)w.Content;
            el.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(w);
            var width = (int)Math.Max(1, el.ActualWidth * dpi.DpiScaleX); var height = (int)Math.Max(1, el.ActualHeight * dpi.DpiScaleY);
            var rtb = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                // The window applies the right-to-left mirror; a VisualBrush of its content does not, so mirror it here.
                if (w.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, el.ActualWidth, 0));
                var bg = w.Background ?? Brushes.White;
                dc.DrawRectangle(bg, null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            }
            rtb.Render(dv);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(_shots, name + ".png"));
            enc.Save(fs);
        }
        catch (Exception e) { W($"WARN screenshot {name}: {e.Message}"); }
    }
}
