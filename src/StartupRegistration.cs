using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Win32;

namespace G600Studio;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "G600 Studio";
    internal static string InstalledExecutable => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "G600Studio", "Startup", "G600Studio.exe");

    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void SetRegistered(bool register)
    {
        if (!register)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        if (!File.Exists(InstalledExecutable))
            InstallCopy();
        RegisterInstalled();
    }

    internal static void RegisterInstalled()
    {
        var command = $"\"{InstalledExecutable}\" --startup";
        if (command.Length > 260)
            throw new IOException("スタートアップ用のファイルパスが長すぎます。");
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty assembly location identifies the single-file distribution.")]
    internal static void InstallCopy(Action? beforeReplace = null)
    {
        var source = Environment.ProcessPath;
        if (source is null || !string.IsNullOrEmpty(Assembly.GetEntryAssembly()?.Location))
            throw new IOException("Device Hub の配布用セットアップを実行してください。");

        var target = InstalledExecutable;
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase))
        {
            beforeReplace?.Invoke();
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var staged = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(source, staged);
            beforeReplace?.Invoke();
            if (File.Exists(target))
                File.Replace(staged, target, staged + ".previous");
            else
                File.Move(staged, target);

            RemovePreviousCopies();
        }
        finally
        {
            TryDelete(staged);
        }
    }

    internal static void RemovePreviousCopies()
    {
        var directory = Path.GetDirectoryName(InstalledExecutable)!;
        // Windows can keep the replaced executable mapped until the old process exits.
        foreach (var path in Directory.EnumerateFiles(directory, "G600Studio.exe.*.tmp.previous",
            new EnumerationOptions { IgnoreInaccessible = true }))
            TryDelete(path);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
