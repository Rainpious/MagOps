using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

[SupportedOSPlatform("windows")]
internal static class WindowsFolderPicker
{
    private const int BrowseInitialized = 1;
    private const uint FileSystemFolders = 0x01;
    private const uint EditBox = 0x10;
    private const uint ResizableDialog = 0x40;
    private const uint KeepPositionAndSize = 0x0001 | 0x0002;
    private const int MaxDisplayName = 260;

    public static string? Show(string title)
    {
        nint dialog = 0;
        nuint timer = 0;
        TimerProc activate = (_, _, id, _) =>
        {
            if (!IsWindowVisible(dialog)) return;
            KillTimer(0, id);
            timer = 0;
            Activate(dialog);
        };
        BrowseCallback initialized = (window, message, _, _) =>
        {
            if (message == BrowseInitialized)
            {
                dialog = window;
                // Activate once the shell has displayed the dialog and set its initial keyboard focus.
                timer = SetTimer(0, 0, 1, activate);
                if (timer == 0) Activate(window);
            }
            return 0;
        };
        nint displayName = Marshal.AllocCoTaskMem(MaxDisplayName * sizeof(char));
        try
        {
            var info = new BrowseInfo
            {
                DisplayName = displayName, Title = title,
                Flags = FileSystemFolders | EditBox | ResizableDialog, Callback = initialized
            };
            nint item = SHBrowseForFolder(ref info);
            if (item == 0) return null;
            try
            {
                var path = new StringBuilder(32768);
                if (SHGetPathFromIDListEx(item, path, (uint)path.Capacity, 0)) return path.ToString();
                throw new InvalidOperationException("请选择本机或网络磁盘上的文件夹。");
            }
            finally { Marshal.FreeCoTaskMem(item); }
        }
        finally
        {
            if (timer != 0) KillTimer(0, timer);
            Marshal.FreeCoTaskMem(displayName);
            GC.KeepAlive(initialized);
            GC.KeepAlive(activate);
        }
    }

    private static void Activate(nint dialog)
    {
        if (GetForegroundWindow() == dialog || SetForegroundWindow(dialog)) return;

        // The local web host and the foreground browser use separate input queues.
        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint dialogThread = GetCurrentThreadId();
        if (foregroundThread == 0 || foregroundThread == dialogThread ||
            !AttachThreadInput(dialogThread, foregroundThread, true)) return;
        try
        {
            SetWindowPos(dialog, 0, 0, 0, 0, 0, KeepPositionAndSize);
            SetForegroundWindow(dialog);
        }
        finally { AttachThreadInput(dialogThread, foregroundThread, false); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int BrowseCallback(nint window, int message, nint data, nint context);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void TimerProc(nint window, uint message, nuint timer, uint time);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BrowseInfo
    {
        public nint Owner;
        public nint Root;
        public nint DisplayName;
        public string Title;
        public uint Flags;
        public BrowseCallback Callback;
        public nint Context;
        public int ImageIndex;
    }

    [DllImport("shell32.dll", EntryPoint = "SHBrowseForFolderW")]
    private static extern nint SHBrowseForFolder(ref BrowseInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(nint item, StringBuilder path, uint capacity, uint flags);

    [DllImport("user32.dll")]
    private static extern nuint SetTimer(nint window, nuint timer, uint milliseconds, TimerProc callback);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(nint window, nuint timer);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint thread, uint target, bool attach);
}
