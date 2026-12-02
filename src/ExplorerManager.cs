using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace ExplorerTabRouter {
    public static class ExplorerManager {
        private const string ROUTE_MUTEX_NAME = @"Local\ExplorerTabRouter_Route_Lock";
        private static readonly object _routeLock = new object();
        private static readonly object _tabNotifyLock = new object();
        private static long _tabNotifySeq = 0;
        private static long _lastNavFinishTicks = 0;

        private static IDisposable EnterRouteMutex() {
            Mutex mutex = null;
            bool acquired = false;
            try {
                mutex = new Mutex(false, ROUTE_MUTEX_NAME);
                try {
                    acquired = mutex.WaitOne(6000);
                } catch (AbandonedMutexException) {
                    acquired = true;
                }
            } catch {
                if (mutex != null) {
                    try { mutex.Dispose(); } catch {}
                    mutex = null;
                }
            }
            return new RouteMutexScope(mutex, acquired);
        }

        private sealed class RouteMutexScope : IDisposable {
            private Mutex _mutex;
            private bool _acquired;
            public RouteMutexScope(Mutex mutex, bool acquired) {
                _mutex = mutex;
                _acquired = acquired;
            }
            public void Dispose() {
                if (_mutex != null) {
                    if (_acquired) {
                        try { _mutex.ReleaseMutex(); } catch {}
                        _acquired = false;
                    }
                    try { _mutex.Dispose(); } catch {}
                    _mutex = null;
                }
            }
        }

        public static void NotifyTabCreated(IntPtr cabinet, IntPtr tabHwnd) {
            Interlocked.Increment(ref _tabNotifySeq);
            lock (_tabNotifyLock) {
                Monitor.PulseAll(_tabNotifyLock);
            }
        }

        private static IntPtr WaitForNewTabCreated(IntPtr cabinet, HashSet<IntPtr> existingTabs, int timeoutMs) {
            Stopwatch sw = Stopwatch.StartNew();
            while (true) {
                long seq = Interlocked.Read(ref _tabNotifySeq);
                List<IntPtr> curTabs = Win32.GetTabsForCabinet(cabinet);
                foreach (IntPtr t in curTabs) {
                    if (!existingTabs.Contains(t)) {
                        return t;
                    }
                }
                int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
                if (remaining <= 0) return IntPtr.Zero;
                int waitStep = remaining < 5 ? remaining : 5;
                lock (_tabNotifyLock) {
                    if (Interlocked.Read(ref _tabNotifySeq) == seq) {
                        Monitor.Wait(_tabNotifyLock, waitStep);
                    }
                }
            }
        }

        public static bool IsRecycleBinPath(string path) {
            if (string.IsNullOrEmpty(path)) return false;
            return path.IndexOf("{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   path.IndexOf("RecycleBinFolder", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 核心路由方法：在已有 Explorer 窗口的新 Tab 中打开目标路径，若无窗口则新开
        /// </summary>
        public static bool RouteOpen(string targetPath, bool forceNewWindow = false) {
            Win32.EnsureInteractiveDesktop();
            if (Win32.FindWindow("Shell_TrayWnd", null) == IntPtr.Zero) {
                bool result = false;
                Thread worker = new Thread(() => {
                    Win32.EnsureInteractiveDesktop();
                    result = RouteOpenCore(targetPath, forceNewWindow);
                });
                worker.IsBackground = true;
                worker.Start();
                worker.Join();
                return result;
            }
            return RouteOpenCore(targetPath, forceNewWindow);
        }

        private static bool RouteOpenCore(string targetPath, bool forceNewWindow) {
            using (Win32.EnterHighResTimer())
            using (Win32.AttachToInteractiveDesktop()) {
                List<string> selectedItems = null;
                string raw = (targetPath ?? string.Empty).Trim();

                // 支持命令行 /select,"C:\path\file.ext" 参数解析
                if (raw.StartsWith("/select,", StringComparison.OrdinalIgnoreCase)) {
                    raw = raw.Substring("/select,".Length).Trim();
                    string selPath = NormalizePath(raw);
                    if (!string.IsNullOrEmpty(selPath) && (File.Exists(selPath) || Directory.Exists(selPath))) {
                        selectedItems = new List<string> { selPath };
                        targetPath = Path.GetDirectoryName(selPath) ?? selPath;
                    }
                }

                string resolvedPath = NormalizePath(targetPath);

                // 若传入的是具体文件路径，自动转换为打开其所在父目录并高亮选中该文件
                if (!string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath) && !Directory.Exists(resolvedPath)) {
                    string parentDir = Path.GetDirectoryName(resolvedPath);
                    if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir)) {
                        selectedItems = new List<string> { resolvedPath };
                        resolvedPath = parentDir;
                    }
                }

                // 1. 如果用户按住了 Ctrl + Shift，或者显式要求新窗口，直接启动独立窗口
                if (forceNewWindow || Win32.IsCtrlShiftPressed()) {
                    LaunchNewExplorerWindow(resolvedPath, selectedItems);
                    return true;
                }

                // 2. 获取当前桌面上所有存活的 CabinetWClass 窗口并选择最佳宿主窗口
                List<IntPtr> cabinets = Win32.GetAllCabinetWindows();
                IntPtr targetCabinet = SelectBestCabinet(cabinets);
                if (targetCabinet == IntPtr.Zero) {
                    LaunchNewExplorerWindow(resolvedPath, selectedItems);
                    return true;
                }

                // 3. 进程内+跨进程串行化标签页路由与新建操作，防止守护进程与 CLI 调用并发导致 Win11 标签栏状态错乱
                lock (_routeLock)
                using (EnterRouteMutex()) {
                    IShellWindowsDisp shellWindows = ShellCom.CreateShellWindows();
                    try {
                        if (!string.IsNullOrEmpty(resolvedPath)) {
                            if (TrySwitchToExistingTab(targetCabinet, resolvedPath, shellWindows, selectedItems)) {
                                Win32.ForceForegroundWindow(targetCabinet);
                                return true;
                            }
                        }

                        // 4. 在该窗口中新建 Tab 并导航
                        return OpenNewTabAndNavigate(targetCabinet, resolvedPath, shellWindows, selectedItems);
                    } finally {
                        ShellCom.ReleaseCom(shellWindows);
                    }
                }
            }
        }

        /// <summary>
        /// 将路径路由至指定的已知宿主 Explorer 窗口
        /// </summary>
        public static bool RouteOpenIntoCabinet(IntPtr targetCabinet, string targetPath, IShellWindowsDisp sharedShellWindows = null, IList<string> selectedItems = null) {
            using (Win32.EnterHighResTimer())
            using (Win32.AttachToInteractiveDesktop()) {
                string resolvedPath = NormalizePath(targetPath);
                if (string.IsNullOrEmpty(resolvedPath)) {
                    // 保护：如果目标路径为空，绝不在宿主窗口凭空打开 This PC 标签页
                    return false;
                }

                lock (_routeLock)
                using (EnterRouteMutex()) {
                    bool ownShell = (sharedShellWindows == null);
                    IShellWindowsDisp shellWindows = sharedShellWindows ?? ShellCom.CreateShellWindows();
                    try {
                        if (TrySwitchToExistingTab(targetCabinet, resolvedPath, shellWindows, selectedItems)) {
                            Win32.ForceForegroundWindow(targetCabinet);
                            return true;
                        }

                        return OpenNewTabAndNavigate(targetCabinet, resolvedPath, shellWindows, selectedItems);
                    } finally {
                        if (ownShell) {
                            ShellCom.ReleaseCom(shellWindows);
                        }
                    }
                }
            }
        }

        public static void LaunchNewExplorerWindow(string path, IList<string> selectedItems = null) {
            try {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "explorer.exe";
                if (selectedItems != null && selectedItems.Count > 0 && !string.IsNullOrEmpty(selectedItems[0])) {
                    psi.Arguments = "/select,\"" + selectedItems[0] + "\"";
                } else if (!string.IsNullOrEmpty(path)) {
                    psi.Arguments = "\"" + path + "\"";
                }
                psi.UseShellExecute = true;
                Process.Start(psi);
            } catch (Exception ex) {
                Trace.WriteLine("LaunchNewExplorerWindow error: " + ex.Message);
            }
        }

        private static int CountCabinetBrowsers(IShellWindowsDisp shellWindows, IntPtr cabinet) {
            int count = 0;
            if (shellWindows == null) return 0;
            try {
                int total = shellWindows.Count;
                for (int i = 0; i < total; i++) {
                    try {
                        IWebBrowser2Disp wb = shellWindows.Item(i) as IWebBrowser2Disp;
                        if (wb != null && wb.HWND == (long)cabinet) {
                            count++;
                        }
                    } catch {}
                }
            } catch {}
            return count;
        }

        private static bool OpenNewTabAndNavigate(IntPtr cabinet, string targetPath, IShellWindowsDisp shellWindows = null, IList<string> selectedItems = null) {
            bool ownShell = (shellWindows == null);
            IShellWindowsDisp currentShell = shellWindows;
            try {
                currentShell = shellWindows ?? ShellCom.CreateShellWindows();

                // 尾延迟懒等待：仅当并发请求在 40ms 内紧跟进来时才补足间隔，单次打开 0ms 尾等待
                if (_lastNavFinishTicks != 0) {
                    double elapsedMs = (Stopwatch.GetTimestamp() - _lastNavFinishTicks) * 1000.0 / Stopwatch.Frequency;
                    if (elapsedMs >= 0 && elapsedMs < 40.0) {
                        int pad = (int)Math.Ceiling(40.0 - elapsedMs);
                        if (pad > 0) Thread.Sleep(pad);
                    }
                }

                // 1. 记录新建 Tab 前该宿主窗口已有的底层 ShellTabWindowClass 句柄集合与 Browser 数
                HashSet<IntPtr> existingTabHwnds = new HashSet<IntPtr>(Win32.GetTabsForCabinet(cabinet));
                int initialCabinetTabCount = CountCabinetBrowsers(currentShell, cabinet);

                // 立即将宿主窗口置前并激活，确保 Win11 XAML TabView 处于活跃状态以正确挂载新 Tab
                Win32.ForceForegroundWindow(cabinet);

                // 2. 发送新建标签命令 (0xA21B / Ctrl+T)，仅发送一次
                Win32.PostMessage(cabinet, Win32.WM_COMMAND, (IntPtr)Win32.CMD_NEW_TAB, IntPtr.Zero);

                // 3. 如果需要导航到具体路径，事件驱动等待新 Tab 完成初始 SHELLDLL_DefView 视图挂载后再导航
                if (!string.IsNullOrEmpty(targetPath)) {
                    NavigateNewTab(cabinet, targetPath, existingTabHwnds, initialCabinetTabCount, currentShell, selectedItems);
                }

                return true;
            } catch (Exception ex) {
                Trace.WriteLine("OpenNewTabAndNavigate error: " + ex.Message);
                return false;
            } finally {
                if (ownShell) {
                    ShellCom.ReleaseCom(currentShell);
                }
            }
        }

        private static bool PerformBrowserNavigate(IWebBrowser2Disp browser, string targetPath) {
            if (browser == null) return false;

            if (IsRecycleBinPath(targetPath)) {
                if (ShellCom.TryNavigateToPidl(browser, "shell:RecycleBinFolder")) {
                    return true;
                }
                try {
                    object folderId = 10;
                    object empty = System.Reflection.Missing.Value;
                    browser.Navigate2(ref folderId, ref empty, ref empty, ref empty, ref empty);
                    return true;
                } catch {}
            }

            if (targetPath.StartsWith("::{", StringComparison.OrdinalIgnoreCase) ||
                targetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) {
                if (ShellCom.TryNavigateToPidl(browser, targetPath)) {
                    return true;
                }
            }

            if (ShellCom.TryNavigateString(browser, targetPath)) {
                return true;
            }

            return ShellCom.TryNavigateToPidl(browser, targetPath);
        }

        private static bool IsDefaultNewTabTitle(string title) {
            if (string.IsNullOrEmpty(title)) return true;
            string t = title.Trim();
            return t.Equals("This PC", StringComparison.OrdinalIgnoreCase) ||
                   t.Equals("此电脑", StringComparison.OrdinalIgnoreCase) ||
                   t.Equals("Home", StringComparison.OrdinalIgnoreCase) ||
                   t.Equals("主文件夹", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTargetDefaultNewTab(string targetPath) {
            if (string.IsNullOrEmpty(targetPath)) return true;
            return targetPath.IndexOf("MyComputerFolder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   targetPath.IndexOf("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool NavigateNewTab(IntPtr cabinet, string targetPath, HashSet<IntPtr> existingTabHwnds, int initialCabinetTabCount, IShellWindowsDisp shellWindows, IList<string> selectedItems = null) {
            IntPtr newTabHwnd = WaitForNewTabCreated(cabinet, existingTabHwnds, 1500);
            if (newTabHwnd == IntPtr.Zero || shellWindows == null) return false;

            IWebBrowser2Disp newTabBrowser = null;
            Stopwatch regSw = Stopwatch.StartNew();

            // 第一阶段：1ms 精度倒序匹配新 Tab 在 IShellWindows 中的 IWebBrowser2Disp（新标签通常位于末尾）
            while (regSw.ElapsedMilliseconds < 2000) {
                try {
                    int curCount = shellWindows.Count;
                    int cabTabCount = 0;
                    IWebBrowser2Disp matchedBrowser = null;
                    IWebBrowser2Disp newestCabBrowser = null;

                    for (int i = curCount - 1; i >= 0; i--) {
                        try {
                            IWebBrowser2Disp wb = shellWindows.Item(i) as IWebBrowser2Disp;
                            if (wb != null && wb.HWND == (long)cabinet) {
                                cabTabCount++;
                                if (newestCabBrowser == null) {
                                    newestCabBrowser = wb;
                                }
                                IntPtr bTabHwnd = Win32.GetTabHwndFromBrowser(wb);
                                if (bTabHwnd != IntPtr.Zero && bTabHwnd == newTabHwnd) {
                                    matchedBrowser = wb;
                                    break;
                                }
                            }
                        } catch {}
                    }

                    if (matchedBrowser != null) {
                        newTabBrowser = matchedBrowser;
                        break;
                    }
                    if (cabTabCount > initialCabinetTabCount && newestCabBrowser != null) {
                        newTabBrowser = newestCabBrowser;
                        break;
                    }
                } catch {}

                Thread.Sleep(8);
            }

            if (newTabBrowser == null) {
                // 极端超时兜底：关闭刚刚新建的空白标签页，绝不在宿主窗口留下 "This PC" 空标签
                IntPtr closeTarget = (newTabHwnd != IntPtr.Zero) ? newTabHwnd : cabinet;
                Win32.PostMessage(closeTarget, Win32.WM_COMMAND, (IntPtr)Win32.CMD_CLOSE_TAB, IntPtr.Zero);
                return false;
            }

            // 第二阶段：等待新 Tab 完成默认初始页 (This PC / 主文件夹) 的 SHELLDLL_DefView 视图激活与 XAML TabViewItem 绑定
            for (int waitInit = 0; waitInit < 100; waitInit++) {
                try {
                    bool defViewReady = Win32.IsTabDefViewReady(newTabHwnd);
                    bool isBusy = false;
                    try { isBusy = newTabBrowser.Busy; } catch {}
                    string locName = null;
                    try { locName = newTabBrowser.LocationName; } catch {}

                    if (defViewReady && !isBusy && !string.IsNullOrEmpty(locName)) {
                        break;
                    }
                } catch {}
                Thread.Sleep(5);
            }
            Thread.Sleep(20);

            // 第三阶段：执行导航并等待目标路径、SHELLDLL_DefView 以及标签页标题彻底摆脱 "This PC" 状态
            if (!PerformBrowserNavigate(newTabBrowser, targetPath)) {
                return false;
            }

            bool targetIsDefault = IsTargetDefaultNewTab(targetPath);
            bool reachedTarget = false;
            for (int check = 0; check < 130; check++) {
                Thread.Sleep(8);
                try {
                    bool isBusy = false;
                    try { isBusy = newTabBrowser.Busy; } catch {}
                    string curPath = DaemonWatcher.ExtractPathFromBrowser(newTabBrowser);
                    string locName = null;
                    try { locName = newTabBrowser.LocationName; } catch {}
                    string tabWinTitle = Win32.GetWindowTitle(newTabHwnd);

                    bool pathOk = IsPathMatch(targetPath, curPath);
                    bool titleUpdated = targetIsDefault || (!IsDefaultNewTabTitle(locName) && !IsDefaultNewTabTitle(tabWinTitle));
                    bool defViewReady = Win32.IsTabDefViewReady(newTabHwnd);

                    if (!isBusy && pathOk && titleUpdated && defViewReady) {
                        reachedTarget = true;
                        break;
                    }

                    // 若在 ~200ms 或 ~480ms 仍卡在 This PC 默认标题或路径未就绪，自动重发一次 Navigate2
                    if ((check == 25 || check == 60) && !isBusy && (!pathOk || !titleUpdated)) {
                        PerformBrowserNavigate(newTabBrowser, targetPath);
                    }
                } catch {}
            }

            if (reachedTarget && selectedItems != null && selectedItems.Count > 0) {
                SelectItemsInBrowser(newTabBrowser, selectedItems);
            }

            // 记录本次导航完成时间戳（由下一个并发请求按需补足 35ms，单次打开 0ms 尾等待）
            _lastNavFinishTicks = Stopwatch.GetTimestamp();
            return reachedTarget;
        }

        public static bool SelectItemsInBrowser(object browserObj, IList<string> selectedItems) {
            if (browserObj == null || selectedItems == null || selectedItems.Count == 0) return false;
            try {
                IWebBrowser2Disp wb = browserObj as IWebBrowser2Disp;
                dynamic doc = (wb != null) ? wb.Document : ((dynamic)browserObj).Document;
                if (doc == null) return false;
                dynamic folder = doc.Folder;
                if (folder == null) return false;

                bool anySelected = false;
                for (int i = 0; i < selectedItems.Count; i++) {
                    string fullPath = selectedItems[i];
                    if (string.IsNullOrEmpty(fullPath)) continue;
                    string itemName = Path.GetFileName(fullPath.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(itemName)) continue;

                    dynamic folderItem = folder.ParseName(itemName);
                    if (folderItem != null) {
                        // SVSI_SELECT(1) | SVSI_DESELECTOTHERS(4) | SVSI_ENSUREVISIBLE(8) | SVSI_FOCUSED(16) = 29
                        int flags = (i == 0) ? 29 : 9;
                        doc.SelectItem(folderItem, flags);
                        anySelected = true;
                    }
                }
                return anySelected;
            } catch {
                return false;
            }
        }

        private static bool TrySwitchToExistingTab(IntPtr cabinet, string targetPath, IShellWindowsDisp shellWindows = null, IList<string> selectedItems = null) {
            bool ownShell = (shellWindows == null);
            IShellWindowsDisp currentShell = shellWindows;
            try {
                currentShell = shellWindows ?? ShellCom.CreateShellWindows();
                if (currentShell == null) return false;
                int count = currentShell.Count;

                int tabIndex = 0;
                for (int i = 0; i < count; i++) {
                    try {
                        IWebBrowser2Disp wb = currentShell.Item(i) as IWebBrowser2Disp;
                        if (wb == null) continue;

                        if (wb.HWND == (long)cabinet) {
                            string tabPath = DaemonWatcher.ExtractPathFromBrowser(wb);
                            if (string.IsNullOrEmpty(tabPath)) {
                                try { tabPath = wb.LocationURL; } catch {}
                            }

                            if (IsPathMatch(targetPath, tabPath)) {
                                string locName = null;
                                try { locName = wb.LocationName; } catch {}

                                // 若宿主窗口处于最小化状态，先恢复窗口以确保 UI Automation 能正常访问并切换 TabItem
                                if (Win32.IsIconic(cabinet)) {
                                    Win32.ShowWindow(cabinet, Win32.SW_RESTORE);
                                }

                                // 通过局部 UI Automation 真正选中并激活该 Tab 页面
                                bool switched = SwitchTabViaUIAutomation(cabinet, tabIndex, targetPath, locName);
                                if (selectedItems != null && selectedItems.Count > 0) {
                                    SelectItemsInBrowser(wb, selectedItems);
                                }
                                return switched;
                            }
                            tabIndex++;
                        }
                    } catch {
                    }
                }
            } catch {
            } finally {
                if (ownShell) {
                    ShellCom.ReleaseCom(currentShell);
                }
            }
            return false;
        }

        /// <summary>
        /// 通过局部 UI Automation 查找并激活目标 Tab 标签（先锁定顶部 Tab 容器避免扫描文件列表，严格区分全等与包含匹配）
        /// </summary>
        public static bool SwitchTabViaUIAutomation(IntPtr cabinet, int tabIndex, string targetPath, string locationName = null) {
            try {
                AutomationElement cabinetEl = AutomationElement.FromHandle(cabinet);
                if (cabinetEl == null) return false;

                Condition tabContainerCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tab);
                AutomationElement tabContainer = cabinetEl.FindFirst(TreeScope.Descendants, tabContainerCond);
                AutomationElement searchRoot = tabContainer ?? cabinetEl;

                Condition tabCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
                AutomationElementCollection tabItems = searchRoot.FindAll(TreeScope.Descendants, tabCondition);
                if ((tabItems == null || tabItems.Count == 0) && tabContainer != null) {
                    tabItems = cabinetEl.FindAll(TreeScope.Descendants, tabCondition);
                }
                if (tabItems == null || tabItems.Count == 0) return false;

                AutomationElement targetTab = null;

                string folderName = string.Empty;
                if (!string.IsNullOrEmpty(targetPath)) {
                    try {
                        string norm = NormalizePath(targetPath).TrimEnd('\\', '/');
                        folderName = Path.GetFileName(norm);
                        if (string.IsNullOrEmpty(folderName)) folderName = norm;
                    } catch {}
                }

                // 0. 若 tabIndex 处的 Tab 名称刚好等于 locationName 或 folderName，优先精准命中该索引（解决同名不同路径 Tab 冲突）
                if (tabIndex >= 0 && tabIndex < tabItems.Count) {
                    try {
                        string idxName = tabItems[tabIndex].Current.Name;
                        if (!string.IsNullOrEmpty(idxName)) {
                            if ((!string.IsNullOrEmpty(locationName) && idxName.Equals(locationName, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(folderName) && idxName.Equals(folderName, StringComparison.OrdinalIgnoreCase))) {
                                targetTab = tabItems[tabIndex];
                            }
                        }
                    } catch {}
                }

                // 1. 优先通过 LocationName 全等匹配 (Exact Match)
                if (targetTab == null && !string.IsNullOrEmpty(locationName)) {
                    for (int i = 0; i < tabItems.Count; i++) {
                        try {
                            string name = tabItems[i].Current.Name;
                            if (!string.IsNullOrEmpty(name) && name.Equals(locationName, StringComparison.OrdinalIgnoreCase)) {
                                targetTab = tabItems[i];
                                break;
                            }
                        } catch {}
                    }
                }

                // 1.5 若是回收站，额外匹配 "回收站" 或 "Recycle Bin"
                if (targetTab == null && IsRecycleBinPath(targetPath)) {
                    for (int i = 0; i < tabItems.Count; i++) {
                        try {
                            string name = tabItems[i].Current.Name;
                            if (!string.IsNullOrEmpty(name) &&
                                (name.Equals("回收站", StringComparison.OrdinalIgnoreCase) ||
                                 name.Equals("Recycle Bin", StringComparison.OrdinalIgnoreCase) ||
                                 name.IndexOf("回收站", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 name.IndexOf("Recycle Bin", StringComparison.OrdinalIgnoreCase) >= 0)) {
                                targetTab = tabItems[i];
                                break;
                            }
                        } catch {}
                    }
                }

                // 2. 通过文件夹名称全等匹配 (Exact Match)
                if (targetTab == null && !string.IsNullOrEmpty(folderName)) {
                    for (int i = 0; i < tabItems.Count; i++) {
                        try {
                            string name = tabItems[i].Current.Name;
                            if (!string.IsNullOrEmpty(name) && name.Equals(folderName, StringComparison.OrdinalIgnoreCase)) {
                                targetTab = tabItems[i];
                                break;
                            }
                        } catch {}
                    }
                }

                // 3. 回退：LocationName 或 folderName 包含匹配 (Substring Match)
                if (targetTab == null) {
                    string matchKey = !string.IsNullOrEmpty(locationName) ? locationName : folderName;
                    if (!string.IsNullOrEmpty(matchKey)) {
                        for (int i = 0; i < tabItems.Count; i++) {
                            try {
                                string name = tabItems[i].Current.Name;
                                if (!string.IsNullOrEmpty(name) && name.IndexOf(matchKey, StringComparison.OrdinalIgnoreCase) >= 0) {
                                    targetTab = tabItems[i];
                                    break;
                                }
                            } catch {}
                        }
                    }
                }

                // 4. 兜底使用在 Cabinet 中的相对序号索引
                if (targetTab == null && tabIndex >= 0 && tabIndex < tabItems.Count) {
                    targetTab = tabItems[tabIndex];
                }

                if (targetTab != null) {
                    object patternObj;
                    if (targetTab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out patternObj)) {
                        ((SelectionItemPattern)patternObj).Select();
                        return true;
                    }
                    if (targetTab.TryGetCurrentPattern(InvokePattern.Pattern, out patternObj)) {
                        ((InvokePattern)patternObj).Invoke();
                        return true;
                    }
                }
            } catch (Exception ex) {
                Trace.WriteLine("SwitchTabViaUIAutomation error: " + ex.Message);
            }
            return false;
        }

        private static bool IsPathMatch(string targetPath, string url) {
            if (string.IsNullOrEmpty(targetPath) || string.IsNullOrEmpty(url)) return false;

            // 针对回收站等特殊虚拟文件夹的去重匹配
            if (IsRecycleBinPath(targetPath) && IsRecycleBinPath(url)) {
                return true;
            }

            string localFromUrl = UrlToLocalPath(url);
            if (!string.IsNullOrEmpty(localFromUrl)) {
                string normTarget = NormalizePath(targetPath).TrimEnd('\\');
                string normLocal = NormalizePath(localFromUrl).TrimEnd('\\');
                if (string.Equals(normTarget, normLocal, StringComparison.OrdinalIgnoreCase)) {
                    return true;
                }
            }

            if (string.Equals(targetPath.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase)) {
                return true;
            }

            return false;
        }

        private static string UrlToLocalPath(string url) {
            if (string.IsNullOrEmpty(url)) return string.Empty;
            try {
                if (url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) {
                    Uri uri = new Uri(url);
                    return uri.LocalPath;
                }
            } catch {}
            return url;
        }

        /// <summary>
        /// 选择最佳宿主 Explorer 窗口（严格过滤被拦截/隐形窗口，优先选前台窗口 > Z-Order 最前的非最小化窗口 > 最小化窗口）
        /// </summary>
        public static IntPtr SelectBestCabinet(List<IntPtr> cabinets, IntPtr excludeHwnd = default(IntPtr), HashSet<IntPtr> pendingInterception = null) {
            if (cabinets == null || cabinets.Count == 0) return IntPtr.Zero;

            List<IntPtr> valid = new List<IntPtr>(cabinets.Count);
            foreach (IntPtr c in cabinets) {
                if (c == IntPtr.Zero || c == excludeHwnd) continue;
                if (pendingInterception != null && pendingInterception.Contains(c)) continue;
                if (!Win32.IsWindow(c) || !Win32.IsWindowVisible(c)) continue;
                if (Win32.IsWindowInterceptedHidden(c)) continue;
                valid.Add(c);
            }

            if (valid.Count == 0) return IntPtr.Zero;
            if (valid.Count == 1) return valid[0];

            // 1. 优先选择当前焦点 Explorer 窗口（若未最小化）
            IntPtr fore = Win32.GetForegroundWindow();
            if (fore != IntPtr.Zero && valid.Contains(fore) && !Win32.IsIconic(fore)) {
                return fore;
            }

            // 2. 选择 Z-Order 最顶层的非最小化窗口（FindWindowEx 默认按 Z-Order 从前到后返回）
            foreach (IntPtr c in valid) {
                if (!Win32.IsIconic(c)) {
                    return c;
                }
            }

            // 3. 若全部处于最小化状态，选择 Z-Order 最前的一个
            return valid[0];
        }

        public static string NormalizePath(string raw) {
            if (string.IsNullOrEmpty(raw)) return string.Empty;

            string s = raw.Trim('\"', '\'', ' ');
            if (string.IsNullOrEmpty(s)) return string.Empty;

            // 特殊系统 CLSID 规范化为 Shell URL Moniker（确保 COM Navigate2 能成功识别导航，防止 E_INVALIDARG）
            if (s.IndexOf("{645FF040-5081-101B-9F08-00AA002F954E}", StringComparison.OrdinalIgnoreCase) >= 0) {
                return "shell:RecycleBinFolder";
            }
            if (s.IndexOf("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", StringComparison.OrdinalIgnoreCase) >= 0) {
                return "shell:MyComputerFolder";
            }
            if (s.IndexOf("{26EE0668-A00A-44D7-9371-BEB064C98683}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", StringComparison.OrdinalIgnoreCase) >= 0) {
                return "shell:ControlPanelFolder";
            }

            if (s.StartsWith("::{", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) {
                return s;
            }

            try {
                s = Environment.ExpandEnvironmentVariables(s);
                if (Directory.Exists(s) || File.Exists(s)) {
                    return Path.GetFullPath(s);
                }
            } catch {}

            return s;
        }
    }
}
