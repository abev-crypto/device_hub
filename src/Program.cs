namespace G600Studio;

internal static class Program
{
    internal const string InstanceMutexName = @"Local\G600Studio";

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--install"] or ["--install", "--quiet"] ||
            string.Equals(Path.GetFileName(Environment.ProcessPath), "DeviceHub-Setup.exe", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = DeviceHubInstaller.Run(quiet: args is ["--install", "--quiet"]);
            return;
        }

        var keyboard = args is ["--ergo68"];
        var trackball = args is ["--trackball61"];

        var startup = args is ["--startup"] or ["--startup", "--show"];
        using var showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\G600Studio.ShowWindow", out var newEvent);
        using var showKeyboard = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\G600Studio.ShowKeyboard", out var newKeyboardEvent);
        using var showTrackball = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\G600Studio.ShowTrackball61", out var newTrackballEvent);
        using var mutex = new Mutex(true, InstanceMutexName, out var firstInstance);
        if (!firstInstance)
        {
            if (args is ["--probe", var busyLog])
            {
                File.WriteAllText(busyLog, "G600 Studio is already open.");
                Environment.ExitCode = 1;
            }
            else if (!startup)
            {
                if (newEvent || newTrackballEvent || (keyboard && newKeyboardEvent))
                    MessageBox.Show("旧版の G600 Studio を終了してから開き直してください。", "G600 Studio");
                else
                    (trackball ? showTrackball : keyboard ? showKeyboard : showWindow).Set();
            }
            return;
        }

        if (args is ["--probe", var file])
        {
            try
            {
                using var device = G600Device.Open();
                var result = new List<string> { "State " + Convert.ToHexString(device.ReadActive().Raw) };
                for (var index = 0; index < G600Device.ProfileCount; index++)
                    result.Add(Convert.ToHexString(device.ReadProfile(index)));
                File.WriteAllLines(file, result);
            }
            catch (Exception error)
            {
                File.WriteAllText(file, error.ToString());
                Environment.ExitCode = 1;
            }
            return;
        }

        if (string.Equals(Environment.ProcessPath, StartupRegistration.InstalledExecutable, StringComparison.OrdinalIgnoreCase))
            StartupRegistration.RemovePreviousCopies();
        ApplicationConfiguration.Initialize();
        var firstPage = trackball ? StudioPage.Trackball61 : keyboard ? StudioPage.Ergo68 : StudioPage.G600;
        using var application = new StudioApplication(startup, args is ["--startup"] ? null : firstPage,
            showWindow, showKeyboard, showTrackball);
        using var updates = new UpdateWindow(application.QuitForUpdate);
        Application.Run(application);
    }
}
