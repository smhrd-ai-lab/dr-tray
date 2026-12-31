using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace DailyReflectionTray;

internal sealed class Account(string id, string password)
{
    public string Id { get; } = id;
    public string Password { get; } = password;
}

internal sealed class Storage(string dir)
{
    private string AccountPath => Path.Combine(dir, "account.dat");
    private string LastPath => Path.Combine(dir, "last-start.txt");
    private string DisplayPath => Path.Combine(dir, "displays.json");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "DailyReflectionTray";

    private string StartupMarker => Path.Combine(dir, "startup-initialized");
    private static string StartupCommand => $"\"{Environment.ProcessPath!}\"";

    // First launch opts in. Afterwards a missing Run entry means the user opted out.
    internal static string? DesiredCommand(bool initialized, string? registered, string current)
        => initialized && registered == null ? null : current;

    internal bool InitializeAutoStart()
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        var registered = run.GetValue(Name) as string;
        bool initialized = File.Exists(StartupMarker);
        var desired = DesiredCommand(initialized, registered, StartupCommand);
        if (desired != null && !string.Equals(desired, registered, StringComparison.OrdinalIgnoreCase))
            run.SetValue(Name, desired);
        if (!initialized) Write(StartupMarker, [1]);
        return desired != null;
    }

    internal bool SetAutoStart(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (!File.Exists(StartupMarker)) Write(StartupMarker, [1]);
        if (enabled) run.SetValue(Name, StartupCommand);
        else run.DeleteValue(Name, false);
        return run.GetValue(Name) is string;
    }

    private void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }

    internal string Last => File.Exists(LastPath) ? File.ReadAllText(LastPath) : "";
    internal DisplayChoice? ReadDisplays() => File.Exists(DisplayPath)
        ? JsonSerializer.Deserialize<DisplayChoice>(File.ReadAllBytes(DisplayPath)) : null;
    internal void SaveDisplays(DisplayChoice choice) => Write(DisplayPath, JsonSerializer.SerializeToUtf8Bytes(choice));
    internal void Mark(Session session) => Write(LastPath, System.Text.Encoding.ASCII.GetBytes(session.Key));
    internal bool HasAccount => File.Exists(AccountPath);
    internal void Delete() { File.Delete(AccountPath); File.Delete(AccountPath + ".tmp"); }

    internal void Save(Account account)
    {
        var raw = JsonSerializer.SerializeToUtf8Bytes(account);
        try { Write(AccountPath, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal Account? Read()
    {
        if (!HasAccount) return null;
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(AccountPath), null, DataProtectionScope.CurrentUser);
        try
        {
            var account = JsonSerializer.Deserialize<Account>(raw);
            if (string.IsNullOrWhiteSpace(account?.Id) || string.IsNullOrEmpty(account.Password))
                throw new InvalidDataException("저장된 계정 정보가 올바르지 않습니다.");
            return account;
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
}
