using System.Diagnostics;
using System.Runtime.InteropServices;

namespace G600Studio;

internal enum UpdateResult { Blocked, Tray, Show }

// A message-only window remains reachable even when only the tray icon is visible.
internal sealed class UpdateWindow : NativeWindow, IDisposable
{
    private const string Caption = "G600Studio.Update";
    private const int RequestExit = 0x8001; // WM_APP + 1
    private readonly Func<UpdateResult> quit;

    internal UpdateWindow(Func<UpdateResult> quit)
    {
        this.quit = quit;
        CreateHandle(new CreateParams { Parent = -3, Caption = Caption });
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == RequestExit)
            message.Result = (nint)quit();
        else
            base.WndProc(ref message);
    }

    public void Dispose() => DestroyHandle();

    internal static bool WaitForStartup(Process app)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 15000 && !app.WaitForExit(100))
        {
            var handle = FindWindowEx(-3, 0, null, Caption);
            if (GetWindowThreadProcessId(handle, out var pid) != 0 && pid == app.Id) return true;
        }
        return false;
    }

    internal static UpdateResult? CloseInstalledHub()
    {
        if (!Mutex.TryOpenExisting(Program.InstanceMutexName, out var instance)) return null;
        using var running = instance;

        var handle = FindWindowEx(-3, 0, null, Caption);
        bool legacy = handle == 0;
        if (legacy) handle = FindWindowEx(-3, 0, null, "G600Studio.DeviceLink");
        var thread = GetWindowThreadProcessId(handle, out var pid);
        if (thread == 0 || pid == Environment.ProcessId)
            throw new IOException("起動中の Device Hub を確認できません。しばらくしてから再実行してください。");

        using var app = Process.GetProcessById(pid);
        if (!string.Equals(app.MainModule?.FileName, StartupRegistration.InstalledExecutable, StringComparison.OrdinalIgnoreCase))
            throw new IOException("別の場所から起動した Device Hub を終了してから再実行してください。");

        var result = legacy ? CloseLegacy(app, thread) : (UpdateResult)Send(handle, RequestExit);
        if (result is not (UpdateResult.Tray or UpdateResult.Show))
            throw new IOException("Device Hub の変更を保存し、書き込みやダイアログの操作を終えてから再実行してください。");
        if (!app.WaitForExit(15000))
            throw new IOException("Device Hub の終了を確認できませんでした。終了後に再実行してください。");
        return result;
    }

    private static UpdateResult CloseLegacy(Process app, uint thread)
    {
        // Through 1.16, closing the editor runs its save/busy checks but can leave the tray loop running.
        const int wmClose = 0x0010, wmQuit = 0x0012;
        nint editor = 0;
        while ((editor = FindWindowEx(0, editor, null, "Device Hub")) != 0)
            if (GetWindowThreadProcessId(editor, out _) == thread) break;
        if (editor != 0)
        {
            if (!IsWindowEnabled(editor)) return UpdateResult.Blocked;
            Send(editor, wmClose);
            if (IsWindow(editor)) return UpdateResult.Blocked;
        }
        else if (app.MainWindowHandle != 0)
            return UpdateResult.Blocked;

        if (!app.HasExited && !PostThreadMessage(thread, wmQuit, 0, 0) && !app.HasExited)
            return UpdateResult.Blocked;
        return editor == 0 ? UpdateResult.Tray : UpdateResult.Show;
    }

    private static nint Send(nint handle, int message)
    {
        const int abortIfHung = 2;
        if (SendMessageTimeout(handle, message, 0, 0, abortIfHung, 60000, out var result) == 0)
            throw new IOException("Device Hub から応答がありません。操作を終えてから再実行してください。");
        return result;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string title);
    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")]
    private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")]
    private static extern bool IsWindow(nint window);
    [DllImport("user32")]
    private static extern bool PostThreadMessage(uint thread, int message, nint wParam, nint lParam);
    [DllImport("user32")]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, nint lParam,
        int flags, int timeout, out nint result);
}
