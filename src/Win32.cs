using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ExplorerTabRouter {
    public static class Win32 {
        public const uint WM_COMMAND = 0x0111;
        public const uint WM_SYSCOMMAND = 0x0112;
        public const int SC_RESTORE = 0xF120;

        // Windows 11 Explorer Tab Commands
        public const int CMD_NEW_TAB = 0xA21B;       // Ctrl + T (新建标签)
        public const int CMD_CLOSE_TAB = 0xA021;     // Ctrl + W (关闭当前标签)
        public const int CMD_SWITCH_TAB = 0xA221;    // Ctrl + 1..n (切换标签，lParam为索引+1)

        public const int SW_HIDE = 0;
        public const int SW_SHOWNORMAL = 1;
        public const int SW_SHOW = 5;
        public const int SW_RESTORE = 9;
        public const int SW_SHOWNOACTIVATE = 4;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_HIDEWINDOW = 0x0080;

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_LAYERED = 0x80000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const uint LWA_ALPHA = 0x2;

        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        public const uint EVENT_OBJECT_CREATE = 0x8000;
        public const uint EVENT_OBJECT_SHOW = 0x8002;
        public const uint EVENT_OBJECT_DESTROY = 0x8001;
        public const uint WINEVENT_OUTOFCONTEXT = 0;
        public const uint WINEVENT_SKIPOWNPROCESS = 2;

        public const int VK_SHIFT = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_LBUTTON = 0x01;

        public const uint GA_ROOT = 2;

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int attrValue, int attrSize);
        public const int DWMWA_NCRENDERING_POLICY = 2;
        public const int DWMNCRP_USEWINDOWSTYLE = 0;
        public const int DWMNCRP_DISABLED = 1;
        public const int DWMNCRP_ENABLED = 2;
        public const int DWMWA_CLOAK = 13;
        public const int DWMWA_CLOAKED = 14;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        public delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr OpenDesktop(string lpszDesktop, uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetThreadDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string className, string windowTitle);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern short GetKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hModWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hWinEventHook);


        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        public const uint KEYEVENTF_KEYUP = 0x0002;

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private static int _highResTimerRefCount = 0;
        private static readonly object _highResTimerLock = new object();

        /// <summary>
        /// 仅在一次路由活跃窗口期间临时开启 1ms 系统时钟精度，消除 15.6ms 休眠量化延迟；平时闲置零消耗
        /// </summary>
        public static IDisposable EnterHighResTimer() {
            lock (_highResTimerLock) {
                if (_highResTimerRefCount == 0) {
                    try { timeBeginPeriod(1); } catch {}
                }
                _highResTimerRefCount++;
            }
            return new HighResTimerScope();
        }

        private sealed class HighResTimerScope : IDisposable {
            private int _disposed = 0;
            public void Dispose() {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                lock (_highResTimerLock) {
                    if (_highResTimerRefCount > 0) {
                        _highResTimerRefCount--;
                        if (_highResTimerRefCount == 0) {
                            try { timeEndPeriod(1); } catch {}
                        }
                    }
                }
            }
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        public static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        public static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        public static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        public static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

        public static int GetWindowLong(IntPtr hWnd, int nIndex) {
            if (IntPtr.Size == 8)
                return unchecked((int)GetWindowLongPtr64(hWnd, nIndex).ToInt64());
            return GetWindowLong32(hWnd, nIndex);
        }

        public static IntPtr SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong) {
            if (IntPtr.Size == 8)
                return SetWindowLongPtr64(hWnd, nIndex, new IntPtr(dwNewLong));
            return new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong));
        }

        private static readonly Dictionary<IntPtr, int> _savedExStyles = new Dictionary<IntPtr, int>();
        private static readonly object _styleLock = new object();

        public static void ForgetSavedWindowStyle(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero) return;
            lock (_styleLock) {
                _savedExStyles.Remove(hWnd);
            }
        }

        /// <summary>
        /// 判断窗口是否正处于被本程序隐形拦截或系统 Cloak 状态（避免被误选为宿主窗口）
        /// </summary>
        public static bool IsWindowInterceptedHidden(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return true;
            try {
                int cloaked;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0) {
                    return true;
                }
            } catch {}

            int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_LAYERED) != 0) {
                uint crKey, dwFlags;
                byte alpha;
                if (GetLayeredWindowAttributes(hWnd, out crKey, out alpha, out dwFlags)) {
                    if ((dwFlags & LWA_ALPHA) != 0 && alpha == 0) {
                        return true;
                    }
                }
            }
            return false;
        }

        [ComImport]
        [Guid("56FDF342-FD6D-11d0-958A-006097C9A090")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ITaskbarList {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr hWnd);
            [PreserveSig] int DeleteTab(IntPtr hWnd);
            [PreserveSig] int ActivateTab(IntPtr hWnd);
            [PreserveSig] int SetActiveAlt(IntPtr hWnd);
        }

        [ThreadStatic]
        private static ITaskbarList _threadTaskbarList;

        private static ITaskbarList GetThreadTaskbarList() {
            if (_threadTaskbarList != null) return _threadTaskbarList;
            try {
                Type t = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
                if (t != null) {
                    ITaskbarList tb = (ITaskbarList)Activator.CreateInstance(t);
                    tb.HrInit();
                    _threadTaskbarList = tb;
                }
            } catch {}
            return _threadTaskbarList;
        }

        public static void RemoveFromTaskbar(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero) return;
            try {
                ITaskbarList tb = GetThreadTaskbarList();
                if (tb != null) {
                    tb.DeleteTab(hWnd);
                }
            } catch {}
        }

        public static bool AddToTaskbar(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero) return false;
            try {
                ITaskbarList tb = GetThreadTaskbarList();
                if (tb != null) {
                    int hr = tb.AddTab(hWnd);
                    if (hr == 0) {
                        tb.ActivateTab(hWnd);
                        return true;
                    }
                }
            } catch {}
            return false;
        }

        /// <summary>
        /// 在窗口尚未显示 (Vis=False) 时提前施加透明与 ToolWindow 样式（不调用 RemoveFromTaskbar），
        /// 确保其被复用或首次 ShowWindow 时第一帧即 100% 隐形且绝不闪出任务栏按钮
        /// </summary>
        public static void PreCloakWindowBeforeShow(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
            try {
                int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                lock (_styleLock) {
                    if (!_savedExStyles.ContainsKey(hWnd)) {
                        _savedExStyles[hWnd] = exStyle;
                    }
                }
                SetWindowLong(hWnd, GWL_EXSTYLE, (exStyle | WS_EX_LAYERED | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
                SetLayeredWindowAttributes(hWnd, 0, 0, LWA_ALPHA);
            } catch {}
        }

        /// <summary>
        /// 原地隐形、完全透明并从任务栏剥离图标，彻底消除新窗口弹出与任务栏图标闪烁/融合感。
        /// 记录原始 GWL_EXSTYLE 且不禁用 DWM 边框，确保 RestoreWindow 时完整还原，不破坏 Win11 XAML Islands 布局。
        /// </summary>
        public static void MakeWindowInvisibleOffscreen(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
            try {
                // 1. 记录原始扩展样式，设置 Layered + ToolWindow 并剥离 AppWindow 样式
                int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                lock (_styleLock) {
                    if (!_savedExStyles.ContainsKey(hWnd)) {
                        _savedExStyles[hWnd] = exStyle;
                    }
                }
                SetWindowLong(hWnd, GWL_EXSTYLE, (exStyle | WS_EX_LAYERED | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);

                // 2. 从任务栏直接删除该窗口项
                RemoveFromTaskbar(hWnd);

                // 3. 置为 0% 透明度 (跨进程完全不可见)
                SetLayeredWindowAttributes(hWnd, 0, 0, LWA_ALPHA);
            } catch {}
        }

        /// <summary>
        /// 将被临时隐形的窗口恢复原貌并置前显示
        /// 保持窗口原位尺寸与坐标（确保拖拽拆分的标签窗口精准停留在用户松手位置）
        /// </summary>
        public static void RestoreWindow(IntPtr hWnd, RECT? originalRect = null) {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) {
                ForgetSavedWindowStyle(hWnd);
                return;
            }
            try {
                // 1. 先恢复 100% 不透明度，再精确还原原始扩展样式（彻底移除 WS_EX_LAYERED 和 WS_EX_TOOLWINDOW）
                SetLayeredWindowAttributes(hWnd, 0, 255, LWA_ALPHA);

                int restoredStyle;
                bool hasSaved;
                lock (_styleLock) {
                    hasSaved = _savedExStyles.TryGetValue(hWnd, out restoredStyle);
                    if (hasSaved) {
                        _savedExStyles.Remove(hWnd);
                    }
                }
                if (hasSaved) {
                    SetWindowLong(hWnd, GWL_EXSTYLE, restoredStyle);
                } else {
                    int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                    SetWindowLong(hWnd, GWL_EXSTYLE, (exStyle | WS_EX_APPWINDOW) & ~WS_EX_TOOLWINDOW & ~WS_EX_LAYERED);
                }

                bool wasVisible = IsWindowVisible(hWnd);

                // 2. 仅当窗口原本可见时才加回任务栏、调整位置并置前激活；
                //    若窗口从未显示（系统后台隐藏创建的 CabinetWClass），仅还原样式，绝不强行弹出或加入任务栏！
                if (!wasVisible) {
                    SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    return;
                }

                // 3. 重新加回任务栏
                AddToTaskbar(hWnd);

                // 4. 刷新非客户区框架（仅当窗口坐标真正处于屏幕外时才调整位置）
                RECT curRect;
                GetWindowRect(hWnd, out curRect);
                if (curRect.Left < -10000) {
                    if (originalRect.HasValue && originalRect.Value.Left > -10000 && originalRect.Value.Width > 100 && originalRect.Value.Height > 100) {
                        RECT r = originalRect.Value;
                        SetWindowPos(hWnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                    } else {
                        // 默认居中主屏幕显示
                        int screenW = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Width;
                        int screenH = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Height;
                        int w = Math.Min(1024, (int)(screenW * 0.8));
                        int h = Math.Min(700, (int)(screenH * 0.8));
                        int x = (screenW - w) / 2;
                        int y = (screenH - h) / 2;
                        SetWindowPos(hWnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                    }
                } else {
                    SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }

                // 5. 置前激活（不调用 SW_SHOWNORMAL，避免破坏原本最大化窗口状态）
                ForceForegroundWindow(hWnd);
            } catch {}
        }

        private static readonly IntPtr _defaultDesktop = OpenDesktop("Default", 0, false, 0x01FF);

        /// <summary>
        /// 确保当前线程永久绑定到交互式 Default 桌面上（零句柄泄漏、零重复开销）
        /// 必须在主线程创建任何 WinForms 控件或 Hook 之前首次调用
        /// </summary>
        public static void EnsureInteractiveDesktop() {
            if (_defaultDesktop != IntPtr.Zero) {
                SetThreadDesktop(_defaultDesktop);
            }
        }

        public static IDisposable AttachToInteractiveDesktop() {
            EnsureInteractiveDesktop();
            return DummyScope.Instance;
        }

        private class DummyScope : IDisposable {
            public static readonly DummyScope Instance = new DummyScope();
            public void Dispose() {}
        }

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private static readonly IntPtr HWND_TOP = new IntPtr(0);

        /// <summary>
        /// 强行将窗口置前激活（优先直接置前避免误触 Alt 菜单提示，仅失败时启用突破前台锁定兜底）
        /// </summary>
        public static void ForceForegroundWindow(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;

            if (IsIconic(hWnd)) {
                ShowWindow(hWnd, SW_RESTORE);
            } else {
                ShowWindow(hWnd, SW_SHOW);
            }

            IntPtr foreHwnd = GetForegroundWindow();
            if (foreHwnd == hWnd) {
                BringWindowToTop(hWnd);
                return;
            }

            // 优先直接尝试 SetForegroundWindow，避免无条件模拟 Alt 键引起菜单快捷键提示或窗口闪烁
            if (SetForegroundWindow(hWnd) && GetForegroundWindow() == hWnd) {
                BringWindowToTop(hWnd);
                return;
            }

            foreHwnd = GetForegroundWindow();
            uint currentThread = GetCurrentThreadId();
            uint foreThread = 0;
            if (foreHwnd != IntPtr.Zero) {
                GetWindowThreadProcessId(foreHwnd, out foreThread);
            }
            uint targetThread = 0;
            GetWindowThreadProcessId(hWnd, out targetThread);

            // 模拟触发 Alt 键按键弹起，重置系统前台锁定计时器（打破呼吸灯限制）
            keybd_event((byte)VK_MENU, 0, 0, UIntPtr.Zero);
            keybd_event((byte)VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);

            bool attachedFore = false;
            bool attachedTarget = false;
            try {
                if (foreThread != 0 && foreThread != currentThread) {
                    attachedFore = AttachThreadInput(currentThread, foreThread, true);
                }
                if (targetThread != 0 && targetThread != currentThread && targetThread != foreThread) {
                    attachedTarget = AttachThreadInput(currentThread, targetThread, true);
                }

                BringWindowToTop(hWnd);
                SetForegroundWindow(hWnd);

                if (GetForegroundWindow() != hWnd) {
                    // 通过快速 TOPMOST -> NOTOPMOST 刷新窗口 Z-Order，确保必居最前
                    SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetWindowPos(hWnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetForegroundWindow(hWnd);
                }
            } finally {
                if (attachedFore) AttachThreadInput(currentThread, foreThread, false);
                if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
            }
        }

        /// <summary>
        /// 检查是否按下了 Ctrl + Shift（用户故意要打开新窗口）
        /// </summary>
        public static bool IsCtrlShiftPressed() {
            return (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 && (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        }

        /// <summary>
        /// 检查鼠标左键是否处于按下状态（用于检测用户拖拽 Tab 拆分窗口）
        /// </summary>
        public static bool IsMouseLButtonPressed() {
            return (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
        }

        /// <summary>
        /// 获取当前所有的 CabinetWClass (Explorer 窗口)
        /// </summary>
        public static List<IntPtr> GetAllCabinetWindows() {
            using (AttachToInteractiveDesktop()) {
                List<IntPtr> list = new List<IntPtr>();
                IntPtr current = IntPtr.Zero;
                while (true) {
                    current = FindWindowEx(IntPtr.Zero, current, "CabinetWClass", null);
                    if (current == IntPtr.Zero) break;
                    list.Add(current);
                }
                return list;
            }
        }

        /// <summary>
        /// 获取指定 Explorer 窗口内的所有 Tab (ShellTabWindowClass)
        /// </summary>
        public static List<IntPtr> GetTabsForCabinet(IntPtr cabinet) {
            using (AttachToInteractiveDesktop()) {
                List<IntPtr> list = new List<IntPtr>();
                if (cabinet == IntPtr.Zero) return list;
                IntPtr current = IntPtr.Zero;
                while (true) {
                    current = FindWindowEx(cabinet, current, "ShellTabWindowClass", null);
                    if (current == IntPtr.Zero) break;
                    list.Add(current);
                }
                return list;
            }
        }

        [ComImport]
        [Guid("6d5140c1-7436-11ce-8034-00aa006009fa")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider {
            [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
        }

        [ComImport]
        [Guid("00000114-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOleWindow {
            [PreserveSig] int GetWindow(out IntPtr phwnd);
            [PreserveSig] int ContextSensitiveHelp(bool fEnterMode);
        }

        private static Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static Guid IID_IOleWindow = new Guid("00000114-0000-0000-C000-000000000046");

        /// <summary>
        /// 从 Shell.Windows() 的 Browser COM 对象直接获取其对应的底层 ShellTabWindowClass 窗口句柄
        /// </summary>
        public static IntPtr GetTabHwndFromBrowser(object browser) {
            if (browser == null) return IntPtr.Zero;
            try {
                IServiceProvider sp = browser as IServiceProvider;
                if (sp == null) return IntPtr.Zero;
                IntPtr ptr;
                if (sp.QueryService(ref SID_STopLevelBrowser, ref IID_IOleWindow, out ptr) == 0 && ptr != IntPtr.Zero) {
                    try {
                        IOleWindow ole = (IOleWindow)Marshal.GetObjectForIUnknown(ptr);
                        IntPtr hwnd;
                        if (ole.GetWindow(out hwnd) == 0) {
                            return hwnd;
                        }
                    } finally {
                        Marshal.Release(ptr);
                    }
                }
            } catch {}
            return IntPtr.Zero;
        }

        /// <summary>
        /// 检查指定的 ShellTabWindowClass 标签页是否已完成内部 SHELLDLL_DefView 视图挂载并处于可见状态
        /// </summary>
        public static bool IsTabDefViewReady(IntPtr tabHwnd) {
            if (tabHwnd == IntPtr.Zero || !IsWindow(tabHwnd) || !IsWindowVisible(tabHwnd)) return false;
            IntPtr duiView = FindWindowEx(tabHwnd, IntPtr.Zero, "DUIViewWndClassName", null);
            if (duiView == IntPtr.Zero || !IsWindowVisible(duiView)) return false;
            IntPtr directUi = FindWindowEx(duiView, IntPtr.Zero, "DirectUIHWND", null);
            if (directUi == IntPtr.Zero || !IsWindowVisible(directUi)) return false;

            IntPtr sink = IntPtr.Zero;
            while (true) {
                sink = FindWindowEx(directUi, sink, "CtrlNotifySink", null);
                if (sink == IntPtr.Zero) break;
                IntPtr defView = FindWindowEx(sink, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero && IsWindowVisible(defView)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 获取窗口的类名
        /// </summary>
        public static string GetWindowClassName(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero) return string.Empty;
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hWnd, sb, 256);
            return sb.ToString();
        }

        /// <summary>
        /// 获取窗口标题
        /// </summary>
        public static string GetWindowTitle(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero) return string.Empty;
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(hWnd, sb, 512);
            return sb.ToString();
        }
    }
}
