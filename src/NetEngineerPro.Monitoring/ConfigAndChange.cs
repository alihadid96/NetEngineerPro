using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Monitoring;

/// <summary>Configuration backup (spec §26): retrieval over SSH, encryption at rest, versioning and change detection.</summary>
public sealed class ConfigBackupService
{
    readonly INetworkStore _store;
    readonly IDeviceConnector _connector;
    readonly ICredentialProtector _protector;
    readonly AlarmEngine? _alarms;

    public ConfigBackupService(INetworkStore store, IDeviceConnector connector, ICredentialProtector protector, AlarmEngine? alarms = null)
    {
        _store = store; _connector = connector; _protector = protector; _alarms = alarms;
    }

    static readonly Regex Volatile = new(@"^(! Last configuration change at|! NVRAM config last updated at|ntp clock-period|Building configuration|Current configuration\s*:|!Time:|!Current Configuration:)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string Normalize(string config) => string.Join("\n", config.Replace("\r\n", "\n").Split('\n').Where(l => !Volatile.IsMatch(l.Trim())).Select(l => l.TrimEnd()));

    public async Task<ConfigBackup> BackupAsync(Device device, string trigger, CancellationToken ct = default)
    {
        var b = new ConfigBackup { DeviceId = device.Id, Trigger = trigger, TimestampUtc = DateTime.UtcNow };
        var adapter = _connector.AdapterFor(device);
        var steps = adapter?.ConfigBackupSteps(device);
        try
        {
            if (adapter == null || steps == null) throw new InvalidOperationException("Configuration backup is not supported for this model (no CLI access).");
            var ctx = await _connector.CreateContextAsync(device, ct).ConfigureAwait(false);
            using (ctx.Snmp)
            {
                if (ctx.OpenCli == null) throw new InvalidOperationException("SSH credentials are required for configuration backup.");
                await using var cli = await ctx.OpenCli(ct).ConfigureAwait(false);
                var raw = await cli.RunAsync(adapter.WithSessionPreamble(ctx, steps), TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
                var config = adapter.ExtractConfiguration(raw);
                if (config.Length < 20 || Regex.IsMatch(config, @"(% Invalid input|Error: Unrecognized command|not modelled in demonstration)", RegexOptions.IgnoreCase) && config.Length < 400)
                    throw new InvalidOperationException("The switch returned no configuration text.");
                var norm = Normalize(config);
                b.Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)));
                b.Lines = norm.Count(c => c == '\n') + 1;
                b.ContentProtected = _protector.ProtectBytes(Encoding.UTF8.GetBytes(config));
                b.Success = true;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            b.Success = false; b.Error = e.Message;
        }
        var previous = (await _store.GetConfigBackupsAsync(device.Id).ConfigureAwait(false)).FirstOrDefault(x => x.Success);
        await _store.AddConfigBackupAsync(b).ConfigureAwait(false);
        if (!b.Success && _alarms != null)
            await _alarms.RaiseAsync(device, AlarmType.BackupFailed, Severity.Minor, $"Configuration backup of {device} failed: {b.Error}", ct: ct).ConfigureAwait(false);
        else if (b.Success && previous != null && previous.Sha256 != b.Sha256 && _alarms != null && trigger != "Before change")
            await _alarms.RaiseAsync(device, AlarmType.ConfigurationChanged, Severity.Warning, $"Configuration of {device} changed since {previous.TimestampUtc.ToLocalTime():g} ({b.Lines} lines).", ct: ct).ConfigureAwait(false);
        return b;
    }

    public string Read(ConfigBackup b) => b.ContentProtected == null ? "" : Encoding.UTF8.GetString(_protector.UnprotectBytes(b.ContentProtected));
}

public sealed class ChangeResult
{
    public bool Success { get; init; }
    public string Output { get; init; } = "";
    public string VerifyOutput { get; init; } = "";
    public string Error { get; init; } = "";
    public Guid? BackupId { get; init; }
    public bool RolledBack { get; init; }
}

/// <summary>
/// Executes an approved <see cref="ChangePlan"/>: permission check, protection of management/uplink ports, configuration backup first,
/// execution, error detection, verification, optional rollback, and a tamper-evident audit record. Never runs unapproved commands.
/// </summary>
public sealed class ChangeService
{
    readonly INetworkStore _store;
    readonly IDeviceConnector _connector;
    readonly ConfigBackupService _backup;
    static readonly Regex CliError = new(@"(% ?Invalid input|% ?Incomplete command|% ?Ambiguous command|Error: |Unrecognized command|Invalid input detected|% ?Unknown command)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public ChangeService(INetworkStore store, IDeviceConnector connector, ConfigBackupService backup) { _store = store; _connector = connector; _backup = backup; }

    public static Permission RequiredPermission(ChangePlan plan) => plan.Title switch
    {
        "Restart PoE" => Permission.RestartPoe,
        "Enable port" or "Disable port" => Permission.ChangePortState,
        _ => Permission.ChangeConfiguration,
    };

    public async Task<ChangeResult> ExecuteAsync(Device device, Port? port, ChangePlan plan, ICurrentUser user, string approval, bool overrideProtection, bool rollbackOnError, CancellationToken ct = default)
    {
        var perm = RequiredPermission(plan);
        if (!user.Can(perm)) return await Audit(device, plan, user, approval, new ChangeResult { Error = $"Your role ({user.Role}) is not allowed to perform '{plan.Title}'." }).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(approval)) return await Audit(device, plan, user, approval, new ChangeResult { Error = "Explicit approval is required." }).ConfigureAwait(false);
        if (port != null && (port.IsUplink || port.MediaType == PortMediaType.Management) && !overrideProtection && plan.Disruptive)
            return await Audit(device, plan, user, approval, new ChangeResult { Error = $"{port.Name} is a protected {(port.IsUplink ? "uplink" : "management")} interface. Confirm the protection override to continue." }).ConfigureAwait(false);

        var adapter = _connector.AdapterFor(device);
        if (adapter == null) return await Audit(device, plan, user, approval, new ChangeResult { Error = "No adapter for this device." }).ConfigureAwait(false);

        Guid? backupId = null;
        if (adapter.ConfigBackupSteps(device) != null)
        {
            var b = await _backup.BackupAsync(device, "Before change", ct).ConfigureAwait(false);
            if (!b.Success) return await Audit(device, plan, user, approval, new ChangeResult { Error = $"Pre-change configuration backup failed ({b.Error}); change not executed (change policy)." }).ConfigureAwait(false);
            backupId = b.Id;
        }
        try
        {
            var ctx = await _connector.CreateContextAsync(device, ct).ConfigureAwait(false);
            using (ctx.Snmp)
            {
                if (ctx.OpenCli == null) return await Audit(device, plan, user, approval, new ChangeResult { Error = "SSH credentials are required.", BackupId = backupId }).ConfigureAwait(false);
                await using var cli = await ctx.OpenCli(ct).ConfigureAwait(false);
                var output = await cli.RunAsync(adapter.WithSessionPreamble(ctx, plan.Steps), TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
                if (CliError.IsMatch(output))
                {
                    var rb = "";
                    if (rollbackOnError && plan.RollbackSteps.Count > 0) rb = await cli.RunAsync(adapter.WithSessionPreamble(ctx, plan.RollbackSteps), TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
                    return await Audit(device, plan, user, approval, new ChangeResult { Error = "The switch rejected a command; see output.", Output = CliText.Clean(output), BackupId = backupId, RolledBack = rb.Length > 0 }, rb).ConfigureAwait(false);
                }
                var verify = plan.VerifySteps.Count > 0 ? await cli.RunAsync(adapter.WithSessionPreamble(ctx, plan.VerifySteps), TimeSpan.FromSeconds(30), ct).ConfigureAwait(false) : "";
                return await Audit(device, plan, user, approval, new ChangeResult { Success = true, Output = CliText.Clean(output), VerifyOutput = CliText.Clean(verify), BackupId = backupId }).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await Audit(device, plan, user, approval, new ChangeResult { Error = e.Message, BackupId = backupId }).ConfigureAwait(false);
        }
    }

    public async Task<ChangeResult> RollbackAsync(Device device, ChangePlan plan, ICurrentUser user, string approval, CancellationToken ct = default)
    {
        var rollback = new ChangePlan { Title = plan.Title + " (rollback)", Device = plan.Device, Interface = plan.Interface, Steps = plan.RollbackSteps, VerifySteps = plan.VerifySteps, Disruptive = plan.Disruptive };
        return await ExecuteAsync(device, null, rollback, user, approval, true, false, ct).ConfigureAwait(false);
    }

    async Task<ChangeResult> Audit(Device d, ChangePlan plan, ICurrentUser user, string approval, ChangeResult r, string rollbackOutput = "")
    {
        await _store.AppendAuditAsync(new AuditEntry
        {
            User = user.Account, ProjectId = d.ProjectId, DeviceId = d.Id, DeviceName = d.ToString(), Interface = plan.Interface, Operation = plan.Title,
            PreviousConfiguration = string.Join("\n", plan.RollbackSteps.Select(s => s.Command)), ProposedConfiguration = plan.Preview,
            Result = r.Success ? "Success" : $"Failed: {r.Error}", Approval = approval, RollbackResult = rollbackOutput.Length > 0 ? CliText.Clean(rollbackOutput) : r.RolledBack ? "Rolled back" : "",
        }).ConfigureAwait(false);
        return r;
    }
}
