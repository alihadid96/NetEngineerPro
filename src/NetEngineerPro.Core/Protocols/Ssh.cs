using System.Text.RegularExpressions;

namespace NetEngineerPro.Core.Protocols;

/// <summary>
/// One line sent to an interactive CLI. If the device answers with <see cref="ExpectPrompt"/> (for example
/// Huawei's "Continue? [Y/N]"), <see cref="Answer"/> is sent. Answers are only present in plans the engineer confirmed.
/// </summary>
public sealed record CliStep(string Command, string? ExpectPrompt = null, string? Answer = null, int WaitAfterMs = 0, bool CaptureOutput = true);

public sealed class SshException : Exception
{
    public SshErrorKind Kind { get; }
    public SshException(SshErrorKind kind, string message, Exception? inner = null) : base(message, inner) { Kind = kind; }
}

public enum SshErrorKind { Timeout, AuthenticationFailed, HostKeyMismatch, HostKeyUnknown, ConnectionRefused, NetworkError, CommandFailed }

/// <summary>An open interactive CLI session on a switch.</summary>
public interface ICliSession : IAsyncDisposable
{
    string Host { get; }
    string HostKeyFingerprint { get; }
    /// <summary>Runs the steps in one shell, returning the captured output (prompts and echoes stripped where possible).</summary>
    Task<string> RunAsync(IReadOnlyList<CliStep> steps, TimeSpan timeout, CancellationToken ct = default);
    /// <summary>Raw shell for the interactive terminal tab.</summary>
    ITerminalStream? OpenTerminal(int cols, int rows);
}

public interface ITerminalStream : IDisposable
{
    event Action<string>? DataReceived;
    event Action? Closed;
    void Write(string text);
    void Resize(int cols, int rows);
}

public static class CliText
{
    static readonly Regex Ansi = new(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B[@-Z\\-_]", RegexOptions.Compiled);
    static readonly Regex More = new(@"(--More--|---- More ----|-- MORE --, next page: Space.*?|--More or \(q\)uit--)\s*", RegexOptions.Compiled);

    /// <summary>Removes ANSI escapes, pagers and carriage returns from captured CLI text.</summary>
    public static string Clean(string s)
    {
        s = Ansi.Replace(s, "");
        s = More.Replace(s, "");
        s = s.Replace("\r\n", "\n").Replace("\r", "");
        var lines = s.Split('\n').Select(l => l.Replace("\b", "").TrimEnd());
        return string.Join("\n", lines);
    }

    /// <summary>Common CLI prompt shapes: Cisco "sw1#", Huawei "&lt;SW1&gt;" / "[SW1-GigabitEthernet0/0/1]", AOS-CX "sw1#", NETGEAR "(M4300) #".</summary>
    public static readonly Regex PromptPattern = new(@"(^|\n)[\w\-\.\(\)\s/:@]{0,64}(#|>|\]|\)\s?#|\)\s?>)\s*$", RegexOptions.Compiled);
}
