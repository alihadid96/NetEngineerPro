using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using NetEngineerPro.Database;
using NetEngineerPro.Discovery;
using NetEngineerPro.Reporting;
using NetEngineerPro.Security;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace NetEngineerPro.Infrastructure;

/// <summary>PDF reports (QuestPDF, Community license) — tables, KPIs, bar charts and the simulated-data banner.</summary>
public static class PdfReportRenderer
{
    static PdfReportRenderer() { QuestPDF.Settings.License = LicenseType.Community; }

    static string ToneColor(string tone) => tone switch
    {
        "critical" => "#FDE7E7", "major" => "#FFF0E6", "minor" or "warning" => "#FFF8E1", _ => Colors.White,
    };

    public static void Render(ReportDocument d, string path)
    {
        Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(24);
                page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Segoe UI", "Arial"));
                page.Header().Column(h =>
                {
                    h.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text(d.Title).FontSize(17).Bold().FontColor("#0B5CAD");
                            c.Item().Text($"{d.CompanyName} · {d.Subtitle} · {d.Site} · Generated {d.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}{(d.GeneratedBy.Length > 0 ? " by " + d.GeneratedBy : "")}").FontColor("#5B6676");
                        });
                        if (!string.IsNullOrEmpty(d.LogoPath) && File.Exists(d.LogoPath)) r.ConstantItem(90).Height(40).Image(d.LogoPath).FitArea();
                    });
                    if (d.Simulated) h.Item().PaddingTop(4).Background("#FFF3CD").Padding(5).Text("SIMULATED DATA — produced from the built-in demonstration network, not from production devices.").Bold();
                    h.Item().PaddingTop(6).LineHorizontal(1).LineColor("#D8DEE8");
                });
                page.Content().PaddingTop(8).Column(col =>
                {
                    col.Spacing(8);
                    if (d.Kpis.Count > 0)
                        col.Item().Row(r =>
                        {
                            foreach (var (label, value, tone) in d.Kpis.Take(8))
                                r.RelativeItem().Border(1).BorderColor("#D8DEE8").Padding(5).Column(k =>
                                {
                                    k.Item().Text(label.ToUpperInvariant()).FontSize(7).FontColor("#5B6676");
                                    k.Item().Text(value).FontSize(13).Bold().FontColor(tone switch { "ok" => "#1D7A3A", "warning" => "#A86400", "critical" or "major" => "#B3261E", _ => "#1B2330" });
                                });
                        });
                    if (d.ExecutiveSummary.Count > 0)
                    {
                        col.Item().Text("Executive summary").FontSize(12).Bold();
                        foreach (var s in d.ExecutiveSummary) col.Item().Text("• " + s);
                    }
                    foreach (var s in d.Sections)
                    {
                        col.Item().PaddingTop(4).Text(s.Heading).FontSize(12).Bold().FontColor("#0B5CAD");
                        foreach (var p in s.Paragraphs) col.Item().Text(p).FontFamily(p.Contains('\n') ? "Consolas" : "Segoe UI");
                        foreach (var b in s.Bullets) col.Item().Text("• " + b);
                        if (s.Chart is { Labels.Count: > 0 } chart) Chart(col, chart);
                        if (s.Table is { } t && t.Columns.Count > 0)
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cd => { foreach (var _ in t.Columns) cd.RelativeColumn(); });
                                table.Header(h => { foreach (var c in t.Columns) h.Cell().Background("#EEF2F7").Border(0.5f).BorderColor("#D8DEE8").Padding(3).Text(c).Bold(); });
                                for (var i = 0; i < t.Rows.Count; i++)
                                    foreach (var cell in t.Rows[i])
                                        table.Cell().Background(ToneColor(t.RowTones[i])).Border(0.5f).BorderColor("#D8DEE8").Padding(3).Text(cell);
                            });
                    }
                    if (d.Recommendations.Count > 0)
                    {
                        col.Item().PaddingTop(4).Text("Recommended actions").FontSize(12).Bold();
                        var n = 1;
                        foreach (var r in d.Recommendations.Distinct()) col.Item().Text($"{n++}. {r}");
                    }
                });
                page.Footer().AlignCenter().Text(x => { x.Span("NetEngineer Pro · Page "); x.CurrentPageNumber(); x.Span(" / "); x.TotalPages(); });
            });
        }).GeneratePdf(path);
    }

    static void Chart(ColumnDescriptor col, ReportChart chart)
    {
        var max = Math.Max(1, chart.Series.SelectMany(s => s.Values).DefaultIfEmpty(1).Max());
        col.Item().Text(chart.Title).Bold();
        for (var i = 0; i < chart.Labels.Count && i < 40; i++)
        {
            var v = chart.Series[0].Values.ElementAtOrDefault(i);
            col.Item().Height(11).Row(r =>
            {
                r.ConstantItem(140).Text(chart.Labels[i]).FontSize(7);
                var w = (float)Math.Max(0.5, v / max * 100);
                r.RelativeItem(w).Background("#0B5CAD");
                r.RelativeItem((float)Math.Max(0.5, 100 - w));
                r.ConstantItem(60).AlignRight().Text($"{v:0.#}{chart.Unit}").FontSize(7);
            });
        }
    }
}

/// <summary>Excel import/export with ClosedXML (MIT).</summary>
public static class ExcelIO
{
    public static void Export(ReportDocument d, string path)
    {
        using var wb = new XLWorkbook();
        var summary = wb.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = d.Title; summary.Cell(1, 1).Style.Font.Bold = true; summary.Cell(1, 1).Style.Font.FontSize = 16;
        summary.Cell(2, 1).Value = $"{d.CompanyName} · {d.Subtitle} · {d.Site} · {d.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
        var row = 4;
        if (d.Simulated) { summary.Cell(3, 1).Value = "SIMULATED DATA"; summary.Cell(3, 1).Style.Fill.BackgroundColor = XLColor.LightYellow; }
        foreach (var (l, v, _) in d.Kpis) { summary.Cell(row, 1).Value = l; summary.Cell(row, 2).Value = v; row++; }
        row++;
        foreach (var s in d.ExecutiveSummary) summary.Cell(row++, 1).Value = s;
        summary.Columns().AdjustToContents(5, 80);
        var used = new HashSet<string> { "Summary" };
        foreach (var s in d.Sections.Where(s => s.Table != null))
        {
            var name = new string(s.Heading.Where(c => !"[]*?/\\:".Contains(c)).ToArray());
            name = name.Length > 28 ? name[..28] : name.Length == 0 ? "Data" : name;
            var unique = name; var n = 2; while (!used.Add(unique)) unique = $"{name[..Math.Min(name.Length, 25)]} {n++}";
            var ws = wb.Worksheets.Add(unique);
            var t = s.Table!;
            for (var c = 0; c < t.Columns.Count; c++) ws.Cell(1, c + 1).Value = t.Columns[c];
            for (var r = 0; r < t.Rows.Count; r++)
                for (var c = 0; c < t.Rows[r].Count; c++)
                {
                    var text = t.Rows[r][c];
                    var cell = ws.Cell(r + 2, c + 1);
                    if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num) && !text.StartsWith('0') || text == "0") cell.Value = num;
                    else cell.Value = text;
                    if (t.RowTones[r] is "critical") cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#FDE7E7");
                    else if (t.RowTones[r] is "major") cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF0E6");
                    else if (t.RowTones[r] is "minor" or "warning") cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF8E1");
                }
            var header = ws.Range(1, 1, 1, Math.Max(1, t.Columns.Count));
            header.Style.Font.Bold = true; header.Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF2F7");
            if (t.Rows.Count > 0) ws.Range(1, 1, t.Rows.Count + 1, t.Columns.Count).SetAutoFilter();
            ws.SheetView.FreezeRows(1);
            ws.Columns().AdjustToContents(5, 60);
        }
        wb.SaveAs(path);
    }

    /// <summary>Reads the first worksheet into header→value rows (used for device and IPAM import).</summary>
    public static List<Dictionary<string, string>> ReadRows(string path)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        var rows = ws.RowsUsed().ToList();
        if (rows.Count == 0) return new();
        var headers = rows[0].CellsUsed().Select(c => (c.Address.ColumnNumber, Name: c.GetString().Trim().ToLowerInvariant().Replace(" ", "_"))).ToList();
        var result = new List<Dictionary<string, string>>();
        foreach (var r in rows.Skip(1))
        {
            var d = new Dictionary<string, string>();
            foreach (var (col, name) in headers) d[name] = r.Cell(col).GetString().Trim();
            if (d.Values.Any(v => v.Length > 0)) result.Add(d);
        }
        return result;
    }

    /// <summary>Converts an Excel device list to the CSV import form understood by discovery.</summary>
    public static List<ImportRow> ReadDeviceImport(string path, out List<string> errors)
    {
        var rows = ReadRows(path);
        var sb = new StringBuilder();
        var cols = rows.SelectMany(r => r.Keys).Distinct().ToList();
        sb.AppendLine(string.Join(",", cols));
        foreach (var r in rows) sb.AppendLine(string.Join(",", cols.Select(c => "\"" + (r.GetValueOrDefault(c) ?? "").Replace("\"", "\"\"") + "\"")));
        return DiscoveryService.ParseCsv(sb.ToString(), out errors);
    }
}

/// <summary>
/// Complete application backup (spec §48): consistent database snapshot + settings, SHA-256 manifest, AES-256-GCM encrypted with a
/// backup password. Credentials inside are additionally DPAPI-protected and therefore only usable on the original computer; after a
/// migration to another computer the credential profiles must be re-entered (secrets are never exported in clear text).
/// </summary>
public static class AppBackupService
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("NEPBAK1");

    public static async Task<string> CreateAsync(AppConfiguration cfg, string password, string? destinationFolder = null)
    {
        if (cfg.DatabaseProvider != "sqlite") throw new InvalidOperationException("Enterprise databases are backed up with the database server's own tools (pg_dump / SQL Server backup).");
        var tmp = Directory.CreateTempSubdirectory("nepbak").FullName;
        try
        {
            var dbCopy = Path.Combine(tmp, "netengineerpro.db");
            DatabaseInitializer.BackupSqlite(cfg.EffectiveConnectionString, dbCopy);
            if (File.Exists(AppPaths.SettingsFile)) File.Copy(AppPaths.SettingsFile, Path.Combine(tmp, "appsettings.json"));
            var manifest = new Dictionary<string, string> { ["created"] = DateTime.UtcNow.ToString("O"), ["version"] = typeof(AppBackupService).Assembly.GetName().Version?.ToString() ?? "", ["machine"] = Environment.MachineName };
            foreach (var f in Directory.GetFiles(tmp)) manifest["sha256:" + Path.GetFileName(f)] = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(f).ConfigureAwait(false)));
            await File.WriteAllTextAsync(Path.Combine(tmp, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
            var zip = Path.Combine(Path.GetTempPath(), $"nep-{Guid.NewGuid():N}.zip");
            ZipFile.CreateFromDirectory(tmp, zip);
            var salt = RandomNumberGenerator.GetBytes(16);
            var enc = AesGcmProtector.FromPassword(password, salt).ProtectBytes(await File.ReadAllBytesAsync(zip).ConfigureAwait(false));
            File.Delete(zip);
            var dest = Path.Combine(destinationFolder ?? AppPaths.Backups, $"NetEngineerPro-backup-{DateTime.Now:yyyyMMdd-HHmmss}.nepbak");
            await using (var fs = File.Create(dest)) { await fs.WriteAsync(Magic).ConfigureAwait(false); await fs.WriteAsync(salt).ConfigureAwait(false); await fs.WriteAsync(enc).ConfigureAwait(false); }
            return dest;
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    /// <summary>Decrypts and validates a backup, then stages it; the database is replaced at the next application start (service stopped).</summary>
    public static async Task<string> VerifyAndStageAsync(string file, string password)
    {
        var all = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
        if (all.Length < 40 || !all.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException("Not a NetEngineer Pro backup file.");
        var salt = all.AsSpan(Magic.Length, 16).ToArray();
        byte[] zip;
        try { zip = AesGcmProtector.FromPassword(password, salt).UnprotectBytes(all.AsSpan(Magic.Length + 16).ToArray()); }
        catch (CryptographicException) { throw new InvalidDataException("Wrong backup password or corrupted backup file."); }
        var stage = Path.Combine(AppPaths.DataDir, "restore-pending");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        using (var ms = new MemoryStream(zip)) ZipFile.ExtractToDirectory(ms, stage);
        var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(Path.Combine(stage, "manifest.json")).ConfigureAwait(false))!;
        foreach (var (k, v) in manifest.Where(kv => kv.Key.StartsWith("sha256:")))
        {
            var f = Path.Combine(stage, k["sha256:".Length..]);
            if (!File.Exists(f) || Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(f).ConfigureAwait(false))) != v) throw new InvalidDataException($"Integrity check failed for {Path.GetFileName(f)}.");
        }
        if (!DatabaseInitializer.CheckIntegrity(Path.Combine(stage, "netengineerpro.db"), out var r)) throw new InvalidDataException($"SQLite integrity check failed: {r}");
        return $"Backup from {manifest.GetValueOrDefault("created")} ({manifest.GetValueOrDefault("machine")}) verified. It will be restored the next time NetEngineer Pro starts.";
    }

    /// <summary>Applies a staged restore before the database is opened. Returns true if a restore was applied.</summary>
    public static bool ApplyPendingRestore()
    {
        var stage = Path.Combine(AppPaths.DataDir, "restore-pending");
        var db = Path.Combine(stage, "netengineerpro.db");
        if (!File.Exists(db)) return false;
        var target = AppPaths.SqlitePath;
        if (File.Exists(target)) File.Copy(target, target + $".before-restore-{DateTime.Now:yyyyMMddHHmmss}", true);
        foreach (var ext in new[] { "-wal", "-shm" }) if (File.Exists(target + ext)) File.Delete(target + ext);
        File.Copy(db, target, true);
        var settings = Path.Combine(stage, "appsettings.json");
        if (File.Exists(settings)) File.Copy(settings, AppPaths.SettingsFile, true);
        Directory.Delete(stage, true);
        return true;
    }
}
