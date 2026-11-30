using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using Serilog;
using Serilog.Events;

namespace NetEngineerPro.Infrastructure;

/// <summary>Where data lives. Installed: %ProgramData%\NetEngineerPro (shared with the service). Portable: .\data next to the executable.</summary>
public static class AppPaths
{
    static string? _override;
    public static void Override(string dir) { _override = dir; }

    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));

    public static string DataDir
    {
        get
        {
            var dir = _override ?? Environment.GetEnvironmentVariable("NETENGINEERPRO_HOME")
                      ?? (IsPortable ? Path.Combine(AppContext.BaseDirectory, "data")
                          : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetEngineerPro"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Logs => Directory.CreateDirectory(Path.Combine(DataDir, "logs")).FullName;
    public static string Backups => Directory.CreateDirectory(Path.Combine(DataDir, "backups")).FullName;
    public static string Reports => Directory.CreateDirectory(Path.Combine(DataDir, "reports")).FullName;
    public static string SettingsFile => Path.Combine(DataDir, "appsettings.json");
    public static string SqlitePath => Path.Combine(DataDir, "netengineerpro.db");
}

/// <summary>Database/provider selection (appsettings.json in the data folder).</summary>
public sealed class AppConfiguration
{
    /// <summary>sqlite (default), postgresql or sqlserver.</summary>
    public string DatabaseProvider { get; set; } = "sqlite";
    public string ConnectionString { get; set; } = "";
    public bool ServiceInstalled { get; set; }

    public static AppConfiguration Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppConfiguration>(File.ReadAllText(AppPaths.SettingsFile)) ?? new();
        }
        catch (Exception e) { Log.Warning(e, "Could not read {File}; using defaults", AppPaths.SettingsFile); }
        return new();
    }

    public void Save() => File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    public string EffectiveConnectionString => DatabaseProvider == "sqlite" && string.IsNullOrWhiteSpace(ConnectionString)
        ? $"Data Source={AppPaths.SqlitePath};Cache=Shared;Default Timeout=30"
        : ConnectionString;
}

public static class AppLogging
{
    /// <summary>Serilog to rolling files in the data folder. Secrets are never passed to the logger by the application.</summary>
    public static void Configure(string appName)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.WithProperty("App", appName)
            .WriteTo.File(Path.Combine(AppPaths.Logs, $"{appName}-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30,
                          outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}

// ------------------------------------------------------------------------- notifications

public sealed class NotificationSettings
{
    public bool EmailEnabled { get; set; }
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public bool SmtpSsl { get; set; } = true;
    public string SmtpUser { get; set; } = "";
    public string SmtpPasswordProtected { get; set; } = "";
    public string EmailFrom { get; set; } = "";
    public string EmailTo { get; set; } = "";
    public bool TeamsEnabled { get; set; }
    public string TeamsWebhookUrlProtected { get; set; } = "";
    public bool TelegramEnabled { get; set; }
    public string TelegramBotTokenProtected { get; set; } = "";
    public string TelegramChatId { get; set; } = "";
    public bool WebhookEnabled { get; set; }
    public string WebhookUrl { get; set; } = "";

    public static async Task<NotificationSettings> LoadAsync(INetworkStore store)
    {
        var json = await store.GetSettingAsync("notifications").ConfigureAwait(false);
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<NotificationSettings>(json) ?? new();
    }

    public Task SaveAsync(INetworkStore store) => store.SetSettingAsync("notifications", JsonSerializer.Serialize(this));
}

/// <summary>Sends alarms to e-mail, Microsoft Teams (incoming webhook / Workflows URL), Telegram and a generic JSON webhook. Settings are re-read on each send.</summary>
public sealed class ChannelNotificationSink : INotificationSink
{
    readonly INetworkStore _store;
    readonly ICredentialProtector _protector;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    public string Name => "Channels";

    public ChannelNotificationSink(INetworkStore store, ICredentialProtector protector) { _store = store; _protector = protector; }

    string Secret(string b64) => string.IsNullOrEmpty(b64) ? "" : _protector.Unprotect(Convert.FromBase64String(b64));

    public static string Format(Alarm a, bool recovered) =>
        $"{(recovered ? "RESOLVED" : a.Severity.ToString().ToUpperInvariant())} — {a.Type}\n{a.Message}\nDevice: {a.DeviceName}{(a.PortName.Length > 0 ? $" {a.PortName}" : "")}\nFirst seen: {a.FirstSeenUtc.ToLocalTime():g}" +
        (a.Origin == DataOrigin.Simulated ? "\n[SIMULATED DATA — demonstration network]" : "");

    public async Task SendAsync(Alarm alarm, bool recovered, CancellationToken ct = default)
    {
        var s = await NotificationSettings.LoadAsync(_store).ConfigureAwait(false);
        var text = Format(alarm, recovered);
        var tasks = new List<Task>();
        if (s.EmailEnabled && s.SmtpHost.Length > 0 && s.EmailTo.Length > 0) tasks.Add(SendEmailAsync(s, $"[NetEngineer Pro] {(recovered ? "Resolved" : alarm.Severity.ToString())}: {alarm.Type} {alarm.DeviceName}", text, ct));
        if (s.TeamsEnabled && s.TeamsWebhookUrlProtected.Length > 0) tasks.Add(PostAsync(Secret(s.TeamsWebhookUrlProtected), new { text = text.Replace("\n", "<br>") }, ct));
        if (s.TelegramEnabled && s.TelegramBotTokenProtected.Length > 0 && s.TelegramChatId.Length > 0)
            tasks.Add(PostAsync($"https://api.telegram.org/bot{Secret(s.TelegramBotTokenProtected)}/sendMessage", new { chat_id = s.TelegramChatId, text }, ct));
        if (s.WebhookEnabled && s.WebhookUrl.Length > 0)
            tasks.Add(PostAsync(s.WebhookUrl, new { alarm.Id, type = alarm.Type.ToString(), severity = alarm.Severity.ToString(), alarm.Message, device = alarm.DeviceName, port = alarm.PortName, recovered, firstSeenUtc = alarm.FirstSeenUtc, simulated = alarm.Origin == DataOrigin.Simulated }, ct));
        foreach (var t in tasks)
        {
            try { await t.ConfigureAwait(false); }
            catch (Exception e) { Log.Warning("Notification delivery failed: {Error}", e.Message); }
        }
    }

    static async Task PostAsync(string url, object body, CancellationToken ct)
    {
        using var r = await Http.PostAsJsonAsync(url, body, ct).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
    }

    async Task SendEmailAsync(NotificationSettings s, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(s.SmtpHost, s.SmtpPort) { EnableSsl = s.SmtpSsl };
        if (s.SmtpUser.Length > 0) client.Credentials = new System.Net.NetworkCredential(s.SmtpUser, Secret(s.SmtpPasswordProtected));
        using var msg = new MailMessage(s.EmailFrom.Length > 0 ? s.EmailFrom : s.SmtpUser, s.EmailTo, subject, body);
        await client.SendMailAsync(msg, ct).ConfigureAwait(false);
    }

    /// <summary>Sends a test message on every enabled channel (Settings → Notifications → Test).</summary>
    public Task SendTestAsync(CancellationToken ct = default) => SendAsync(new Alarm { Type = AlarmType.SwitchRecovered, Severity = Severity.Info, Message = "Test notification from NetEngineer Pro", DeviceName = Environment.MachineName }, false, ct);
}
