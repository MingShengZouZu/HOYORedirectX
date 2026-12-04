using System.Diagnostics;
using System.Runtime.InteropServices;
using HOYORedirectX.Core.Detection;
using HOYORedirectX.Core.Games;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Stub;

/// <summary>
/// Pure Win32 out-of-process stealth cloaker for stubborn GUI launchers (e.g. WinUI 3 / WPF / Electron).
/// Pre-cloaks top-level windows immediately on CREATE (before InitializeComponent / ShowWindow paints frame 1)
/// using WS_EX_LAYERED (Alpha=0) + empty SetWindowRgn(0,0,0,0) + DWMWA_TRANSITIONS_FORCEDISABLED so XAML Loaded
/// and auto-launch run normally while staying completely invisible until the game starts.
/// </summary>
internal sealed class StealthWindowCloaker : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_OBJECT_CREATE = 0x8000;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOZORDER = 0x0004;
    private static readonly IntPtr HWND_BOTTOM = new(1);

    private const uint GA_ROOT = 2;
    private const uint GW_OWNER = 4;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_REMOVE = 0x0001;

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "IME",
        "MSCTFIME UI",
        "CiceroUIWndFrame",
        "GDI+ Hook Window Class",
        "OleMainThreadWndClass",
        "tooltips_class32",
        "ForegroundStaging",
        "ApplicationManager_ImmersiveShellWindow",
        "Windows.UI.Core.CoreWindow",
        "Static",
        "Button"
    };

    private readonly HashSet<string> _targetNames;
    private readonly IntPtr _prevForeground;
    private readonly object _gate = new();
    private readonly Dictionary<IntPtr, long> _cloaked = [];
    private readonly HashSet<IntPtr> _ignoredHwnds = [];
    private readonly Dictionary<uint, bool> _pidCache = [];
    private readonly ManualResetEventSlim _ready = new(false);

    private Thread? _thread;
    private uint _threadId;
    private volatile bool _stopRequested;
    private bool _finished;

    // Keep delegates rooted for the lifetime of the hooks.
    private readonly WinEventDelegate _winEventProc;
    private readonly EnumWindowsProc _enumProc;

    private StealthWindowCloaker(HashSet<string> targetNames)
    {
        _targetNames = targetNames;
        _prevForeground = GetForegroundWindow();
        _winEventProc = OnWinEvent;
        _enumProc = OnEnumWindow;
    }

    public static StealthWindowCloaker? TryStart(IEnumerable<TargetEntry> targets)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TargetEntry t in targets)
        {
            if (!t.Enabled || t.WindowStyle != TargetWindowStyle.Stealth) continue;
            string? proc = PathLocator.ResolveTargetProcessName(t.Path);
            if (!string.IsNullOrWhiteSpace(proc))
                names.Add(proc);
        }

        if (names.Count == 0) return null;

        var cloaker = new StealthWindowCloaker(names);
        cloaker.Start();
        return cloaker;
    }

    private void Start()
    {
        _thread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "StealthWindowCloaker"
        };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(1));
        AppLog.Info($"  -> stealth cloaker armed for [{string.Join(", ", _targetNames)}]");
    }

    private void RunMessageLoop()
    {
        _threadId = GetCurrentThreadId();
        IntPtr hObjHook = SetWinEventHook(
            EVENT_OBJECT_CREATE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _winEventProc,
            0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        IntPtr hFgHook = SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc,
            0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

        _ready.Set();

        try
        {
            while (!_stopRequested)
            {
                while (PeekMessage(out MSG msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                {
                    if (msg.message == WM_QUIT)
                    {
                        _stopRequested = true;
                        break;
                    }
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }

                if (_stopRequested) break;

                // High-frequency belt-and-suspenders scan (3ms) to catch windows before first paint
                // and re-assert Alpha=0 + empty region if the app updates styles during startup.
                EnumWindows(_enumProc, IntPtr.Zero);
                Thread.Sleep(3);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"  -> stealth cloaker loop error: {ex.Message}");
        }
        finally
        {
            if (hObjHook != IntPtr.Zero) UnhookWinEvent(hObjHook);
            if (hFgHook != IntPtr.Zero) UnhookWinEvent(hFgHook);
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime)
    {
        if (_stopRequested || hwnd == IntPtr.Zero) return;
        if (eventType != EVENT_SYSTEM_FOREGROUND && idObject != OBJID_WINDOW) return;
        if (eventType is EVENT_OBJECT_CREATE or EVENT_OBJECT_SHOW or EVENT_OBJECT_LOCATIONCHANGE or EVENT_SYSTEM_FOREGROUND)
            TryCloak(hwnd);
    }

    private bool OnEnumWindow(IntPtr hwnd, IntPtr lParam)
    {
        if (_stopRequested) return false;
        TryCloak(hwnd);
        return true;
    }

    private void TryCloak(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        lock (_gate)
        {
            if (_finished || _ignoredHwnds.Contains(hwnd)) return;
        }

        // Only cloak top-level unowned windows.
        if (GetAncestor(hwnd, GA_ROOT) != hwnd) return;
        if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return;

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || !IsTargetPid(pid)) return;

        string cls = GetWindowClassName(hwnd);
        if (IgnoredClasses.Contains(cls))
        {
            lock (_gate) _ignoredHwnds.Add(hwnd);
            return;
        }

        // For WinUI 3 main windows (WinUIDesktopWin32WindowClass), pre-cloak immediately on CREATE
        // even if rect is still 0x0 so DWM never renders a single opaque frame.
        // For other window classes, only cloak actual main-sized windows (>= 200x200) so internal
        // 135x37 / 0x0 hidden helper, tray, and adapter hosts are never touched.
        bool isWinUiMain = string.Equals(cls, "WinUIDesktopWin32WindowClass", StringComparison.OrdinalIgnoreCase);
        int w = 0, h = 0;
        if (GetWindowRect(hwnd, out RECT rect))
        {
            w = rect.Right - rect.Left;
            h = rect.Bottom - rect.Top;
        }
        if (!isWinUiMain && (w < 200 || h < 200)) return;

        bool firstTime;
        lock (_gate)
        {
            if (_finished) return;
            firstTime = !_cloaked.ContainsKey(hwnd);
            if (firstTime)
                _cloaked[hwnd] = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE);
        }

        if (firstTime)
        {
            int disableTransitions = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
        }

        long curEx = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE);
        long desiredEx = (curEx | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
        bool styleChanged = desiredEx != curEx;

        if (styleChanged)
            SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, desiredEx);

        SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA);

        // Apply a 0x0 empty clip region so even DirectComposition / Mica / shadows paint zero pixels.
        // SetWindowRgn takes ownership of the HRGN on success; delete it only if SetWindowRgn fails.
        if (firstTime || styleChanged)
        {
            IntPtr emptyRgn = CreateRectRgn(0, 0, 0, 0);
            if (emptyRgn != IntPtr.Zero && SetWindowRgn(hwnd, emptyRgn, true) == 0)
                DeleteObject(emptyRgn);

            SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        if (firstTime)
        {
            AppLog.Info($"  -> stealth pre-cloaked hwnd=0x{hwnd:X} cls={cls} pid={pid} ({w}x{h}) visible={IsWindowVisible(hwnd)}");
        }

        if (GetForegroundWindow() == hwnd && _prevForeground != IntPtr.Zero && IsWindow(_prevForeground))
        {
            SetForegroundWindow(_prevForeground);
        }
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        char[] buf = new char[128];
        int len = GetClassName(hwnd, buf, buf.Length);
        return len > 0 ? new string(buf, 0, len) : "";
    }

    private bool IsTargetPid(uint pid)
    {
        lock (_gate)
        {
            if (_pidCache.TryGetValue(pid, out bool cached))
                return cached;
        }

        bool match = false;
        try
        {
            using Process p = Process.GetProcessById((int)pid);
            match = _targetNames.Contains(p.ProcessName);
        }
        catch { }

        lock (_gate)
        {
            if (_pidCache.Count > 512) _pidCache.Clear();
            _pidCache[pid] = match;
        }
        return match;
    }

    private void StopLoop()
    {
        _stopRequested = true;
        if (_threadId != 0)
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        try { _thread?.Join(TimeSpan.FromSeconds(1)); } catch { }
    }

    /// <summary>
    /// Called after the game process appears: gently sends WM_CLOSE only to visible main launcher windows
    /// while still transparent & clipped (so tray-capable apps like Snap Hutao fold straight to tray
    /// without flashing and without touching hidden tray/helper host windows).
    /// </summary>
    public void FinishAndCloseToTray()
    {
        List<KeyValuePair<IntPtr, long>> snapshot;
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
            snapshot = [.. _cloaked];
        }

        StopLoop();

        if (snapshot.Count == 0) return;

        var closedTargets = new List<KeyValuePair<IntPtr, long>>();
        foreach (var entry in snapshot)
        {
            IntPtr hwnd = entry.Key;
            if (!IsWindow(hwnd)) continue;

            if (IsWindowVisible(hwnd) && GetWindowRect(hwnd, out RECT r) && (r.Right - r.Left) >= 200 && (r.Bottom - r.Top) >= 200)
            {
                PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                closedTargets.Add(entry);
                AppLog.Info($"  -> stealth sent WM_CLOSE to main hwnd=0x{hwnd:X} ({r.Right - r.Left}x{r.Bottom - r.Top})");
            }
            else
            {
                RestoreWindowAttributes(hwnd, entry.Value);
            }
        }

        if (closedTargets.Count == 0) return;

        Thread.Sleep(350);
        foreach (var (hwnd, origEx) in closedTargets)
        {
            if (!IsWindow(hwnd)) continue;
            if (!IsWindowVisible(hwnd))
                RestoreWindowAttributes(hwnd, origEx);
        }
    }

    /// <summary>
    /// Called on timeout/failure so the user is never left with an invisible error/update dialog.
    /// </summary>
    public void RestoreVisible()
    {
        List<KeyValuePair<IntPtr, long>> snapshot;
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
            snapshot = [.. _cloaked];
        }

        StopLoop();

        foreach (var (hwnd, origEx) in snapshot)
        {
            if (!IsWindow(hwnd)) continue;
            RestoreWindowAttributes(hwnd, origEx);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            AppLog.Info($"  -> stealth restored visible hwnd=0x{hwnd:X}");
        }
    }

    private static void RestoreWindowAttributes(IntPtr hwnd, long origEx)
    {
        int enableTransitions = 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref enableTransitions, sizeof(int));
        _ = SetWindowRgn(hwnd, IntPtr.Zero, true);
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, origEx);
    }

    public void Dispose()
    {
        RestoreVisible();
        _ready.Dispose();
    }

    private static long GetWindowLongPtrCompat(IntPtr hwnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, nIndex).ToInt64() : GetWindowLong32(hwnd, nIndex);

    private static void SetWindowLongPtrCompat(IntPtr hwnd, int nIndex, long newValue)
    {
        if (IntPtr.Size == 8)
            _ = SetWindowLongPtr64(hwnd, nIndex, new IntPtr(newValue));
        else
            _ = SetWindowLong32(hwnd, nIndex, (int)newValue);
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
