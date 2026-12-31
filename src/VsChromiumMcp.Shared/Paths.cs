using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace VsChromiumMcp.Shared;

/// <summary>Where the daemon keeps its files, and the names its clients find it by.</summary>
public static class Paths {
    /// <summary>The environment variable that moves everything below to another folder, with a daemon of its own.</summary>
    public const string HomeVariable = "VSCHROMIUM_MCP_HOME";

    private static readonly string? Home = Environment.GetEnvironmentVariable(HomeVariable) is { Length: > 0 } home
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(home))
        : null;

    public static string AppDataRoot { get; } =
        Home ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VsChromiumMcp");

    /// <summary>The absolute path the home variable stands for, or null when it is not set.</summary>
    public static string? HomeOverride => Home;

    // Both are visible to every user of the machine, so each user has names of their own.
    public static string PipeName { get; } = "VsChromiumMcp.Daemon" + NameSuffix();

    public static string MutexName { get; } = @"Global\VsChromiumMcp.Daemon.SingleInstance" + NameSuffix();

    public static string LogsDir { get; } = Path.Combine(AppDataRoot, "logs");

    public static string CacheDir { get; } = Path.Combine(AppDataRoot, "cache");

    public static string DaemonPidFile { get; } = Path.Combine(AppDataRoot, "daemon.pid");

    public static void EnsureCreated() {
        Directory.CreateDirectory(AppDataRoot);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(CacheDir);
    }

    private static string NameSuffix() {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("the current user has no SID");
        var suffix = "." + Hash(user.Value, 8);
        return Home is null ? suffix : suffix + "." + Hash(Home.ToUpperInvariant(), 16);
    }

    private static string Hash(string text, int length) {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..length];
    }
}
