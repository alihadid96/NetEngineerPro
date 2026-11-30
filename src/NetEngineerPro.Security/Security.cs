using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;

namespace NetEngineerPro.Security;

/// <summary>
/// Windows DPAPI (CryptProtectData) protector. Machine scope is used so the monitoring service (LocalSystem) and the desktop app
/// can both read the credentials on this computer; an application-specific entropy value is added, and the data folder is ACL-restricted.
/// Credentials therefore do not travel when the database is copied to another computer (re-enter them after migration).
/// </summary>
public sealed class DpapiProtector : ICredentialProtector
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NetEngineerPro/credentials/v1");
    readonly bool _machineScope;
    public DpapiProtector(bool machineScope = true) { _machineScope = machineScope; }

    public byte[] Protect(string plaintext) => ProtectBytes(Encoding.UTF8.GetBytes(plaintext ?? ""));
    public string Unprotect(byte[] protectedData) => Encoding.UTF8.GetString(UnprotectBytes(protectedData));

    public byte[] ProtectBytes(byte[] data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI is only available on Windows.");
        return Native.Protect(data, Entropy, _machineScope);
    }

    public byte[] UnprotectBytes(byte[] protectedData)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI is only available on Windows.");
        return Native.Unprotect(protectedData, Entropy);
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DataBlob { public int cbData; public IntPtr pbData; }
        const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
        const int CRYPTPROTECT_LOCAL_MACHINE = 0x4;

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, ref DataBlob pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DataBlob pDataOut);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr hMem);

        static DataBlob Blob(byte[] b)
        {
            var p = Marshal.AllocHGlobal(Math.Max(1, b.Length));
            Marshal.Copy(b, 0, p, b.Length);
            return new DataBlob { cbData = b.Length, pbData = p };
        }

        public static byte[] Protect(byte[] data, byte[] entropy, bool machine)
        {
            var din = Blob(data); var ent = Blob(entropy); var dout = new DataBlob();
            try
            {
                var flags = CRYPTPROTECT_UI_FORBIDDEN | (machine ? CRYPTPROTECT_LOCAL_MACHINE : 0);
                if (!CryptProtectData(ref din, "NetEngineerPro", ref ent, IntPtr.Zero, IntPtr.Zero, flags, ref dout)) throw new Win32Exception(Marshal.GetLastWin32Error());
                var r = new byte[dout.cbData]; Marshal.Copy(dout.pbData, r, 0, dout.cbData); return r;
            }
            finally { Marshal.FreeHGlobal(din.pbData); Marshal.FreeHGlobal(ent.pbData); if (dout.pbData != IntPtr.Zero) LocalFree(dout.pbData); }
        }

        public static byte[] Unprotect(byte[] data, byte[] entropy)
        {
            var din = Blob(data); var ent = Blob(entropy); var dout = new DataBlob();
            try
            {
                if (!CryptUnprotectData(ref din, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dout))
                    throw new CryptographicException($"Credential could not be decrypted on this computer/account (DPAPI error {Marshal.GetLastWin32Error()}). Re-enter the credential.");
                var r = new byte[dout.cbData]; Marshal.Copy(dout.pbData, r, 0, dout.cbData); return r;
            }
            finally { Marshal.FreeHGlobal(din.pbData); Marshal.FreeHGlobal(ent.pbData); if (dout.pbData != IntPtr.Zero) LocalFree(dout.pbData); }
        }
    }
}

/// <summary>AES-256-GCM with a key derived from a password (PBKDF2-SHA256). Used for encrypted application backups and in tests.</summary>
public sealed class AesGcmProtector : ICredentialProtector
{
    readonly byte[] _key;
    public AesGcmProtector(byte[] key) { if (key.Length != 32) throw new ArgumentException("256-bit key required"); _key = key; }

    public static AesGcmProtector FromPassword(string password, byte[] salt) => new(Rfc2898DeriveBytes.Pbkdf2(password, salt, 200_000, HashAlgorithmName.SHA256, 32));

    public byte[] Protect(string plaintext) => ProtectBytes(Encoding.UTF8.GetBytes(plaintext ?? ""));
    public string Unprotect(byte[] protectedData) => Encoding.UTF8.GetString(UnprotectBytes(protectedData));

    public byte[] ProtectBytes(byte[] data)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[data.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, data, cipher, tag);
        return nonce.Concat(tag).Concat(cipher).ToArray();
    }

    public byte[] UnprotectBytes(byte[] p)
    {
        if (p.Length < 28) throw new CryptographicException("Invalid protected data.");
        var plain = new byte[p.Length - 28];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(p.AsSpan(0, 12), p.AsSpan(28), p.AsSpan(12, 16), plain);
        return plain;
    }
}

/// <summary>Role → permission matrix (spec §41). Read-only monitoring is the default for every role below Network Engineer.</summary>
public static class RolePolicy
{
    static readonly Dictionary<UserRole, HashSet<Permission>> Matrix = new()
    {
        [UserRole.Administrator] = Enum.GetValues<Permission>().ToHashSet(),
        [UserRole.NetworkEngineer] = new() { Permission.View, Permission.RunPassiveDiagnostics, Permission.RunDisruptiveDiagnostics, Permission.ChangePortState, Permission.RestartPoe, Permission.ChangeConfiguration, Permission.RestoreConfiguration, Permission.ManageDevices, Permission.ManageCredentials, Permission.AcknowledgeAlarms },
        [UserRole.NetworkOperator] = new() { Permission.View, Permission.RunPassiveDiagnostics, Permission.AcknowledgeAlarms },
        [UserRole.ReadOnlyViewer] = new() { Permission.View },
        [UserRole.Auditor] = new() { Permission.View, Permission.ViewAudit },
    };

    public static bool Can(UserRole role, Permission p) => Matrix.TryGetValue(role, out var s) && s.Contains(p);
    public static IReadOnlyCollection<Permission> PermissionsOf(UserRole role) => Matrix[role];
}

/// <summary>The signed-in Windows account mapped to an application role. The first account to start the application becomes Administrator.</summary>
public sealed class WindowsCurrentUser : ICurrentUser
{
    public string Account { get; }
    public UserRole Role { get; private set; }
    /// <summary>When false (default) the application runs in read-only monitoring mode even for engineers until they switch to change mode.</summary>
    public bool ChangeModeEnabled { get; set; }

    public WindowsCurrentUser(string account, UserRole role) { Account = account; Role = role; }

    public bool Can(Permission p)
    {
        if (!RolePolicy.Can(Role, p)) return false;
        var isChange = p is Permission.ChangePortState or Permission.RestartPoe or Permission.ChangeConfiguration or Permission.RestoreConfiguration or Permission.RunDisruptiveDiagnostics;
        return !isChange || ChangeModeEnabled;
    }

    public static async Task<WindowsCurrentUser> ResolveAsync(INetworkStore store, string account)
    {
        var users = await store.GetUsersAsync().ConfigureAwait(false);
        var u = users.FirstOrDefault(x => x.WindowsAccount.Equals(account, StringComparison.OrdinalIgnoreCase));
        if (u == null)
        {
            u = new AppUser { WindowsAccount = account, DisplayName = account, Role = users.Count == 0 ? UserRole.Administrator : UserRole.ReadOnlyViewer };
            await store.SaveUserAsync(u).ConfigureAwait(false);
        }
        if (!u.Enabled) return new WindowsCurrentUser(account, UserRole.ReadOnlyViewer);
        return new WindowsCurrentUser(account, u.Role);
    }
}

/// <summary>Removes secrets from configuration text, logs and anything sent to an AI provider or exported (spec §35, §41).</summary>
public static class Redactor
{
    static readonly (Regex Rx, string Replacement)[] Rules =
    {
        (new Regex(@"(?im)^(\s*(?:enable\s+)?(?:secret|password)\s+(?:\d\s+)?)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(\busername\s+\S+.*?\b(?:secret|password)\s+(?:\d\s+)?)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(snmp-server\s+community\s+)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(snmp-server\s+user\s+\S+\s+\S+\s+v3\s+auth\s+\S+\s+)\S+(\s+priv\s+\S+(?:\s+\d+)?\s+)\S+"), "$1<redacted>$2<redacted>"),
        (new Regex(@"(?im)(snmp-agent\s+community\s+(?:read|write)\s+(?:cipher\s+)?)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(\b(?:cipher|irreversible-cipher)\s+)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(\b(?:key|key-string|pre-shared-key|psk)\s+(?:\d\s+)?)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(radius-server\s+.*?\bkey\s+(?:\d\s+)?)\S+"), "$1<redacted>"),
        (new Regex(@"(?im)(tacacs-server\s+.*?\bkey\s+(?:\d\s+)?)\S+"), "$1<redacted>"),
        (new Regex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]+?-----END [A-Z ]*PRIVATE KEY-----"), "<redacted private key>"),
    };

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        foreach (var (rx, rep) in Rules) text = rx.Replace(text, rep);
        return text;
    }
}
