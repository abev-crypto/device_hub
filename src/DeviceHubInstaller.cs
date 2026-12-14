using System.Diagnostics;
using System.Security.Principal;

namespace G600Studio;

internal static class DeviceHubInstaller
{
    internal static int Run(bool quiet)
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            using var install = new Mutex(false, $@"Global\G600Studio.Install.{user.User?.Value}");
            try { install.WaitOne(); }
            catch (AbandonedMutexException) { }

            bool restarted;
            try
            {
                restarted = InstallAndStart();
            }
            finally
            {
                install.ReleaseMutex();
            }

            if (!quiet)
                MessageBox.Show(restarted ? "Device Hub を更新して再起動しました。" :
                    "セットアップが完了しました。スタートメニューの「Device Hub」から開けます。",
                    "Device Hub セットアップ", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception error)
        {
            if (!quiet)
                MessageBox.Show($"セットアップを完了できませんでした。\n{error.Message}",
                    "Device Hub セットアップ", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static bool InstallAndStart()
    {
        UpdateResult? restart = null;
        try
        {
            StartupRegistration.InstallCopy(() => restart = UpdateWindow.CloseInstalledHub());
            CreateStartMenuShortcut();
            StartupRegistration.RegisterInstalled();
        }
        catch when (restart != null)
        {
            // Replacement may have failed, leaving the old version without an update window.
            using var restored = StartHub(restart);
            throw;
        }

        using var app = StartHub(restart);
        if (app == null || !UpdateWindow.WaitForStartup(app))
            throw new IOException("Device Hub の起動を確認できませんでした。スタートメニューから開いてください。");
        return restart != null;
    }

    private static Process? StartHub(UpdateResult? restart) =>
        Process.Start(StartupRegistration.InstalledExecutable,
            restart == UpdateResult.Show ? "--startup --show" : "--startup");

    private static void CreateStartMenuShortcut()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.Create);
        var executable = StartupRegistration.InstalledExecutable;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        dynamic shortcut = shell.CreateShortcut(Path.Combine(programs, "Device Hub.lnk"));
        shortcut.TargetPath = executable;
        shortcut.Arguments = "";
        shortcut.WorkingDirectory = Path.GetDirectoryName(executable);
        shortcut.IconLocation = $"{executable},0";
        shortcut.Save();
    }
}
