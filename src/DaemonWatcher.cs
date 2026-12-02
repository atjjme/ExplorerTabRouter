using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ExplorerTabRouter {
    public class DaemonWatcher : IDisposable {
        private const uint WM_CLOSE = 0x0010;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _contextMenu;
        private IntPtr _hookId = IntPtr.Zero;
        private Win32.WinEventDelegate _hookDelegate;
        private IntPtr _foregroundHookId = IntPtr.Zero;
        private Win32.WinEventDelegate _foregroundDelegate;
        private readonly StringBuilder _classBuf = new StringBuilder(64);
        private readonly HashSet<IntPtr> _knownCabinets = new HashSet<IntPtr>();
        private readonly Dictionary<IntPtr, HashSet<IntPtr>> _cabinetTabs = new Dictionary<IntPtr, HashSet<IntPtr>>();
        private readonly Dictionary<IntPtr, IntPtr> _tabToCabinet = new Dictionary<IntPtr, IntPtr>();
        private readonly HashSet<IntPtr> _reparentedCabinets = new HashSet<IntPtr>();
        private readonly HashSet<IntPtr> _pendingInterception = new HashSet<IntPtr>();
        private readonly HashSet<IntPtr> _preCloakedCabinets = new HashSet<IntPtr>();
        private readonly HashSet<IntPtr> _closingCabinets = new HashSet<IntPtr>();
        private int _lastTabDestroyedTick = 0;
        private int _lastExplorerForegroundTick = 0;
        private readonly object _lock = new object();
        private bool _isPaused = false;

        private void SyncCabinetTabs(IntPtr cabinet) {
            if (cabinet == IntPtr.Zero || !Win32.IsWindow(cabinet)) return;
            lock (_lock) {
                List<IntPtr> tabs = Win32.GetTabsForCabinet(cabinet);
                HashSet<IntPtr> existingTabs;
                if (!_cabinetTabs.TryGetValue(cabinet, out existingTabs)) {
                    existingTabs = new HashSet<IntPtr>();
                    _cabinetTabs[cabinet] = existingTabs;
                } else {
                    List<IntPtr> toRemove = null;
                    foreach (IntPtr t in existingTabs) {
                        if (!tabs.Contains(t)) {
                            if (toRemove == null) toRemove = new List<IntPtr>();
                            toRemove.Add(t);
                        }
                    }
                    if (toRemove != null) {
                        foreach (IntPtr t in toRemove) {
                            existingTabs.Remove(t);
                            IntPtr cab;
                            if (_tabToCabinet.TryGetValue(t, out cab) && cab == cabinet) {
                                _tabToCabinet.Remove(t);
                            }
                        }
                    }
                }

                foreach (IntPtr t in tabs) {
                    existingTabs.Add(t);
                    _tabToCabinet[t] = cabinet;
                }
            }
        }

        private void RefreshAllKnownCabinetTabs() {
            lock (_lock) {
                List<IntPtr> stale = null;
                foreach (IntPtr cab in _knownCabinets) {
                    if (!Win32.IsWindow(cab)) {
                        if (stale == null) stale = new List<IntPtr>();
                        stale.Add(cab);
                    }
                }
                if (stale != null) {
                    foreach (IntPtr cab in stale) {
                        _knownCabinets.Remove(cab);
                        _pendingInterception.Remove(cab);
                        _reparentedCabinets.Remove(cab);
                        HashSet<IntPtr> oldTabs;
                        if (_cabinetTabs.TryGetValue(cab, out oldTabs)) {
                            foreach (IntPtr t in oldTabs) {
                                IntPtr owner;
                                if (_tabToCabinet.TryGetValue(t, out owner) && owner == cab) {
                                    _tabToCabinet.Remove(t);
                                }
                            }
                            _cabinetTabs.Remove(cab);
                        }
                    }
                }

                foreach (IntPtr cab in _knownCabinets) {
                    if (!_pendingInterception.Contains(cab)) {
                        SyncCabinetTabs(cab);
                    }
                }
            }
        }

        public void Start(bool showTray = true) {
            // 自动清理可能存在的历史遗留注册表关联（含静默模式），确保内部浏览绝不被误伤
            RegistryHelper.CleanupLegacyFolderAssociation();

            // 初始化已知 Explorer 窗口与标签状态；若已有可见宿主窗口，对后台隐藏的预热窗口提前施加预隐身衣以实现 0 闪烁
            lock (_lock) {
                List<IntPtr> allInit = Win32.GetAllCabinetWindows();
                List<IntPtr> hiddenPrewarm = null;
                foreach (IntPtr h in allInit) {
                    if (Win32.IsWindowVisible(h) && !Win32.IsWindowInterceptedHidden(h)) {
                        _knownCabinets.Add(h);
                        SyncCabinetTabs(h);
                    } else if (!Win32.IsWindowVisible(h)) {
                        if (hiddenPrewarm == null) hiddenPrewarm = new List<IntPtr>();
                        hiddenPrewarm.Add(h);
                    }
                }
                if (_knownCabinets.Count > 0 && hiddenPrewarm != null) {
                    foreach (IntPtr h in hiddenPrewarm) {
                        Win32.PreCloakWindowBeforeShow(h);
                        _preCloakedCabinets.Add(h);
                    }
                }
                IntPtr fore = Win32.GetForegroundWindow();
                if (fore != IntPtr.Zero && _knownCabinets.Contains(fore)) {
                    _lastExplorerForegroundTick = Environment.TickCount;
                }
            }

            // 初始化托盘图标（如果开启）
            if (showTray) {
                InitTray();
            }

            // 注册全局窗口创建/显示/销毁监听（idProcess=0 确保绝不漏截任何新启动的 explorer.exe 进程，配合零堆分配类名过滤）
            _hookDelegate = new Win32.WinEventDelegate(OnWindowEvent);
            _hookId = Win32.SetWinEventHook(
                Win32.EVENT_OBJECT_CREATE,
                Win32.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _hookDelegate,
                0,
                0,
                Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS
            );

            // 监听低频系统前台切换事件，实时维护最近活跃的 Explorer 窗口状态
            _foregroundDelegate = new Win32.WinEventDelegate(OnForegroundEvent);
            _foregroundHookId = Win32.SetWinEventHook(
                Win32.EVENT_SYSTEM_FOREGROUND,
                Win32.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _foregroundDelegate,
                0,
                0,
                Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS
            );

            Application.Run();
        }

        private static bool IsClassName(StringBuilder buf, string expected) {
            if (buf.Length != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++) {
                if (buf[i] != expected[i]) return false;
            }
            return true;
        }

        private void OnForegroundEvent(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime) {
            if (_isPaused || hWnd == IntPtr.Zero) return;
            _classBuf.Clear();
            if (Win32.GetClassName(hWnd, _classBuf, _classBuf.Capacity) <= 0) return;
            if (IsClassName(_classBuf, "CabinetWClass")) {
                lock (_lock) {
                    if (_knownCabinets.Contains(hWnd) && !_pendingInterception.Contains(hWnd)) {
                        _lastExplorerForegroundTick = Environment.TickCount;
                    }
                }
            }
        }

        private void InitTray() {
            _contextMenu = new ContextMenuStrip();

            ToolStripMenuItem titleItem = new ToolStripMenuItem("ExplorerTabRouter 运行中");
            titleItem.Enabled = false;
            titleItem.Font = new Font(titleItem.Font, FontStyle.Bold);
            _contextMenu.Items.Add(titleItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            // 监听启用/暂停
            ToolStripMenuItem pauseItem = new ToolStripMenuItem("启用标签路由拦截", null, (s, e) => {
                _isPaused = !_isPaused;
                ((ToolStripMenuItem)s).Checked = !_isPaused;
            });
            pauseItem.Checked = !_isPaused;
            _contextMenu.Items.Add(pauseItem);

            // 开机启动选项
            ToolStripMenuItem autoStartItem = new ToolStripMenuItem("开机自动启动", null, (s, e) => {
                var mi = (ToolStripMenuItem)s;
                if (mi.Checked) {
                    RegistryHelper.UninstallAutoStart();
                    mi.Checked = false;
                } else {
                    RegistryHelper.InstallAutoStart();
                    mi.Checked = true;
                }
            });
            autoStartItem.Checked = RegistryHelper.IsAutoStartInstalled();
            _contextMenu.Items.Add(autoStartItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            // 快捷操作：当前窗口新建标签
            _contextMenu.Items.Add("在当前窗口新建标签 (Ctrl+T)", null, (s, e) => {
                List<IntPtr> cabs = Win32.GetAllCabinetWindows();
                if (cabs.Count > 0) {
                    ExplorerManager.RouteOpen("");
                } else {
                    ExplorerManager.LaunchNewExplorerWindow("");
                }
            });

            // 关于
            _contextMenu.Items.Add("关于与操作提示...", null, (s, e) => {
                string msg = "ExplorerTabRouter (资源管理器标签路由助手)\n\n" +
                             "核心功能：\n" +
                             "1. 外部打开文件夹时，自动在已有资源管理器窗口的标签页打开。\n" +
                             "2. 深度消除任务栏闪烁：采用底层 Shell 接口从任务栏实时隐形，绝不出现双图标融合。\n" +
                             "3. 极速路由：毫秒级响应并即时关闭多余窗口，保持系统 100% 原生流畅。\n" +
                             "4. 原生支持标签撕脱（Tab Tear-off）：手动从窗口拖出标签拆分完全不受影响。\n" +
                             "5. 强制新窗口技巧：按住 Ctrl + Shift 打开文件夹可强制以全新独立窗口打开。\n" +
                             "6. 智能去重：若目标文件夹已在某标签页打开，自动切换过去，不重复开启。\n\n" +
                             "绿色免安装，随时可在本菜单或脚本中一键还原。";
                MessageBox.Show(msg, "关于 ExplorerTabRouter", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });

            _contextMenu.Items.Add(new ToolStripSeparator());

            // 退出
            _contextMenu.Items.Add("退出", null, (s, e) => {
                Dispose();
                Application.Exit();
            });

            _trayIcon = new NotifyIcon();
            _trayIcon.Text = "ExplorerTabRouter";
            try {
                _trayIcon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            } catch {
                _trayIcon.Icon = SystemIcons.Application;
            }
            _trayIcon.ContextMenuStrip = _contextMenu;
            _trayIcon.Visible = true;
        }

        private void OnWindowEvent(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime) {
            if (_isPaused || idObject != 0 || idChild != 0 || hWnd == IntPtr.Zero) return;

            // 1. 处理窗口/控件销毁事件 (EVENT_OBJECT_DESTROY = 0x8001)
            if (eventType == Win32.EVENT_OBJECT_DESTROY) {
                lock (_lock) {
                    IntPtr ownerCab;
                    if (_tabToCabinet.TryGetValue(hWnd, out ownerCab)) {
                        if (!_pendingInterception.Contains(ownerCab) &&
                            Win32.IsWindow(ownerCab) &&
                            Win32.IsWindowVisible(ownerCab) &&
                            !Win32.IsWindowInterceptedHidden(ownerCab)) {
                            _lastTabDestroyedTick = Environment.TickCount;
                        }
                        _tabToCabinet.Remove(hWnd);
                        HashSet<IntPtr> tabs;
                        if (_cabinetTabs.TryGetValue(ownerCab, out tabs)) {
                            tabs.Remove(hWnd);
                        }
                    }
                    _closingCabinets.Remove(hWnd);
                    if (_preCloakedCabinets.Remove(hWnd)) {
                        Win32.ForgetSavedWindowStyle(hWnd);
                    }
                    if (_knownCabinets.Contains(hWnd)) {
                        _knownCabinets.Remove(hWnd);
                        _pendingInterception.Remove(hWnd);
                        _reparentedCabinets.Remove(hWnd);
                        Win32.ForgetSavedWindowStyle(hWnd);
                        HashSet<IntPtr> oldTabs;
                        if (_cabinetTabs.TryGetValue(hWnd, out oldTabs)) {
                            foreach (IntPtr t in oldTabs) {
                                IntPtr owner;
                                if (_tabToCabinet.TryGetValue(t, out owner) && owner == hWnd) {
                                    _tabToCabinet.Remove(t);
                                }
                            }
                            _cabinetTabs.Remove(hWnd);
                        }
                    }
                }
                return;
            }

            // 2. 获取窗口类名（零堆分配缓冲区原地比对，彻底消除全局 Hook 的托管内存/GC 压力）
            _classBuf.Clear();
            if (Win32.GetClassName(hWnd, _classBuf, _classBuf.Capacity) <= 0) return;

            // 3. 处理 ShellTabWindowClass (标签页)
            if (IsClassName(_classBuf, "ShellTabWindowClass")) {
                IntPtr root = Win32.GetAncestor(hWnd, Win32.GA_ROOT);
                if (root != IntPtr.Zero) {
                    if (eventType == Win32.EVENT_OBJECT_CREATE) {
                        ExplorerManager.NotifyTabCreated(root, hWnd);
                    }
                    lock (_lock) {
                        IntPtr oldRoot;
                        if (_tabToCabinet.TryGetValue(hWnd, out oldRoot) && oldRoot != IntPtr.Zero && oldRoot != root) {
                            // 该 ShellTabWindowClass 从 oldRoot 迁移到了 root (Tab Tear-off)！
                            _reparentedCabinets.Add(root);
                            _tabToCabinet[hWnd] = root;
                            HashSet<IntPtr> oldTabs;
                            if (_cabinetTabs.TryGetValue(oldRoot, out oldTabs)) {
                                oldTabs.Remove(hWnd);
                            }
                            HashSet<IntPtr> newTabs;
                            if (!_cabinetTabs.TryGetValue(root, out newTabs)) {
                                newTabs = new HashSet<IntPtr>();
                                _cabinetTabs[root] = newTabs;
                            }
                            newTabs.Add(hWnd);
                        } else if (!_pendingInterception.Contains(root) && _knownCabinets.Contains(root)) {
                            HashSet<IntPtr> cabTabs;
                            if (!_cabinetTabs.TryGetValue(root, out cabTabs)) {
                                cabTabs = new HashSet<IntPtr>();
                                _cabinetTabs[root] = cabTabs;
                            }
                            cabTabs.Add(hWnd);
                            _tabToCabinet[hWnd] = root;
                        }
                    }
                }
                return;
            }

            // 4. 只处理 CabinetWClass (Explorer 窗口)
            if (!IsClassName(_classBuf, "CabinetWClass")) return;

            // 5. 未显示 (EVENT_OBJECT_CREATE) 阶段：先判断是否预隐身，绝不加入 _knownCabinets 也不启动拦截线程
            if (!Win32.IsWindowVisible(hWnd)) {
                lock (_lock) {
                    if (_pendingInterception.Contains(hWnd) || _knownCabinets.Contains(hWnd) || _preCloakedCabinets.Contains(hWnd)) {
                        return;
                    }
                }
                if (Win32.IsCtrlShiftPressed() || IsTabTearOff(hWnd)) {
                    return;
                }
                List<IntPtr> preCabinets = Win32.GetAllCabinetWindows();
                lock (_lock) {
                    if (ExplorerManager.SelectBestCabinet(preCabinets, hWnd, _pendingInterception) != IntPtr.Zero) {
                        Win32.PreCloakWindowBeforeShow(hWnd);
                        _preCloakedCabinets.Add(hWnd);
                    }
                }
                return;
            }

            // 6. 窗口真正弹出 (EVENT_OBJECT_SHOW) 阶段：检查是否正在拦截或已是已知窗口
            bool wasPreCloaked = false;
            lock (_lock) {
                if (_closingCabinets.Contains(hWnd)) {
                    Win32.MakeWindowInvisibleOffscreen(hWnd);
                    return;
                }
                if (_pendingInterception.Contains(hWnd)) {
                    Win32.MakeWindowInvisibleOffscreen(hWnd);
                    return;
                }

                // 清理已失效句柄
                List<IntPtr> stale = null;
                foreach (IntPtr k in _knownCabinets) {
                    if (!Win32.IsWindow(k)) {
                        if (stale == null) stale = new List<IntPtr>();
                        stale.Add(k);
                    }
                }
                if (stale != null) {
                    foreach (IntPtr s in stale) {
                        _knownCabinets.Remove(s);
                        _pendingInterception.Remove(s);
                        _reparentedCabinets.Remove(s);
                        _preCloakedCabinets.Remove(s);
                        _closingCabinets.Remove(s);
                        HashSet<IntPtr> oldTabs;
                        if (_cabinetTabs.TryGetValue(s, out oldTabs)) {
                            foreach (IntPtr t in oldTabs) {
                                IntPtr owner;
                                if (_tabToCabinet.TryGetValue(t, out owner) && owner == s) {
                                    _tabToCabinet.Remove(t);
                                }
                            }
                            _cabinetTabs.Remove(s);
                        }
                    }
                }

                if (_knownCabinets.Contains(hWnd)) {
                    _preCloakedCabinets.Remove(hWnd);
                    return;
                }

                wasPreCloaked = _preCloakedCabinets.Remove(hWnd);
            }

            // 关键判断 1：检查是否是标签拖出拆分 (Tab Tear-off)
            if (IsTabTearOff(hWnd)) {
                lock (_lock) {
                    _knownCabinets.Add(hWnd);
                    SyncCabinetTabs(hWnd);
                }
                if (wasPreCloaked) Win32.RestoreWindow(hWnd);
                return;
            }

            // 关键判断 2：用户按住 Ctrl + Shift 故意强制打开新窗口
            if (Win32.IsCtrlShiftPressed()) {
                lock (_lock) {
                    _knownCabinets.Add(hWnd);
                    SyncCabinetTabs(hWnd);
                }
                if (wasPreCloaked) Win32.RestoreWindow(hWnd);
                return;
            }

            // 关键判断 3：若窗口标题已表明是控制面板等特殊系统窗口，直接放行独立打开
            string initialTitle = Win32.GetWindowTitle(hWnd);
            if (IsSpecialSystemWindow(null, initialTitle)) {
                lock (_lock) {
                    _knownCabinets.Add(hWnd);
                    SyncCabinetTabs(hWnd);
                }
                if (wasPreCloaked) Win32.RestoreWindow(hWnd);
                return;
            }

            // 关键判断 4：查找系统中是否存在其他已有的宿主 Explorer 窗口（严格排除正在拦截的隐形窗口）
            List<IntPtr> allCabinets = Win32.GetAllCabinetWindows();
            IntPtr hostCabinet = IntPtr.Zero;
            bool mayBeTearOff = Win32.IsMouseLButtonPressed();
            IntPtr fore = Win32.GetForegroundWindow();
            int nowTick = Environment.TickCount;

            lock (_lock) {
                if (!mayBeTearOff) {
                    if ((fore != IntPtr.Zero && fore != hWnd && _knownCabinets.Contains(fore)) ||
                        (_lastExplorerForegroundTick != 0 && Math.Abs(unchecked(nowTick - _lastExplorerForegroundTick)) <= 600) ||
                        (_lastTabDestroyedTick != 0 && Math.Abs(unchecked(nowTick - _lastTabDestroyedTick)) <= 400) ||
                        _reparentedCabinets.Contains(hWnd)) {
                        mayBeTearOff = true;
                    }
                }

                hostCabinet = ExplorerManager.SelectBestCabinet(allCabinets, hWnd, _pendingInterception);

                // 如果没有其他已有窗口，这本身就是第一个主窗口，直接放行
                if (hostCabinet == IntPtr.Zero) {
                    _knownCabinets.Add(hWnd);
                    SyncCabinetTabs(hWnd);
                    if (wasPreCloaked) Win32.RestoreWindow(hWnd);
                    return;
                }

                // 此时确定这是一个外部新弹出的多余 Explorer 窗口，进入待拦截流程
                _knownCabinets.Add(hWnd);
                _pendingInterception.Add(hWnd);
            }

            // 瞬间将新窗口原地隐形与剥离任务栏图标
            // 注意：不要在此处调用 Win32.ForceForegroundWindow(hostCabinet)，避免发送 Alt 键打断 Explorer 正在进行的标签拆分初始化
            Win32.MakeWindowInvisibleOffscreen(hWnd);

            // 在后台线程中读取打开的路径并路由到已有窗口的 Tab 中
            ThreadPool.QueueUserWorkItem(state => {
                HandleNewExplorerWindow(hWnd, hostCabinet, mayBeTearOff);
            });
        }

        private bool IsTabTearOff(IntPtr newHwnd) {
            // 1. 鼠标左键仍处于按下状态且当前前台窗口是已知的 Explorer 窗口（仅当从已有资源管理器窗口拖出 Tab 时才可能是拆分，避免桌面双击文件夹误判）
            if (Win32.IsMouseLButtonPressed()) {
                IntPtr fore = Win32.GetForegroundWindow();
                lock (_lock) {
                    if (fore != IntPtr.Zero && fore != newHwnd && _knownCabinets.Contains(fore)) {
                        return true;
                    }
                }
            }

            lock (_lock) {
                // 2. 收到过标签重定向迁移到该窗口的 WinEvent
                if (_reparentedCabinets.Contains(newHwnd)) {
                    return true;
                }

                // 3. 检查该窗口当前持有的标签，是否原本属于其它已知窗口
                List<IntPtr> newTabs = Win32.GetTabsForCabinet(newHwnd);
                foreach (IntPtr tabHwnd in newTabs) {
                    IntPtr oldCab;
                    if (_tabToCabinet.TryGetValue(tabHwnd, out oldCab) && oldCab != IntPtr.Zero && oldCab != newHwnd) {
                        return true;
                    }
                }

                // 4. 最近 400ms 内有已知窗口的 Tab 被销毁，且前台确为已知 Explorer（防止刚关标签去桌面双击误判成拖出拆分）
                IntPtr fore = Win32.GetForegroundWindow();
                bool explorerRecentlyActive = (fore != IntPtr.Zero && fore != newHwnd && _knownCabinets.Contains(fore)) ||
                                              (_lastExplorerForegroundTick != 0 && Math.Abs(unchecked(Environment.TickCount - _lastExplorerForegroundTick)) <= 400);
                if (explorerRecentlyActive && _lastTabDestroyedTick != 0 && Math.Abs(unchecked(Environment.TickCount - _lastTabDestroyedTick)) <= 400) {
                    return true;
                }

                // 5. 遍历所有已有窗口，仅当检测到仍有存活旧标签从原窗口迁移拆分出去了（Reparented）才判定为拖出拆分
                foreach (KeyValuePair<IntPtr, HashSet<IntPtr>> kvp in _cabinetTabs) {
                    IntPtr existCab = kvp.Key;
                    if (existCab == newHwnd || !Win32.IsWindow(existCab)) continue;

                    List<IntPtr> currentTabs = Win32.GetTabsForCabinet(existCab);
                    HashSet<IntPtr> knownTabs = kvp.Value;

                    List<IntPtr> deadTabs = null;
                    bool hasMigratedTab = false;
                    foreach (IntPtr oldTab in knownTabs) {
                        if (!Win32.IsWindow(oldTab)) {
                            if (deadTabs == null) deadTabs = new List<IntPtr>();
                            deadTabs.Add(oldTab);
                        } else if (!currentTabs.Contains(oldTab)) {
                            // 窗口句柄依然存活，但已不在原宿主窗口的子窗口列表中 -> 已被迁移拆分出去了！
                            hasMigratedTab = true;
                        }
                    }

                    if (deadTabs != null) {
                        foreach (IntPtr d in deadTabs) {
                            knownTabs.Remove(d);
                            IntPtr owner;
                            if (_tabToCabinet.TryGetValue(d, out owner) && owner == existCab) {
                                _tabToCabinet.Remove(d);
                            }
                        }
                    }

                    if (hasMigratedTab) {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsSpecialSystemWindow(string path, string title) {
            if (!string.IsNullOrEmpty(path)) {
                // 控制面板 CLSID 或 Shell URL
                if (path.IndexOf("{26EE0668-A00A-44D7-9371-BEB064C98683}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("ControlPanelFolder", StringComparison.OrdinalIgnoreCase) >= 0) {
                    return true;
                }
            }
            if (!string.IsNullOrEmpty(title)) {
                if (title.IndexOf("Control Panel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("控制面板", StringComparison.OrdinalIgnoreCase) >= 0) {
                    return true;
                }
            }
            return false;
        }

        private void HandleNewExplorerWindow(IntPtr newHwnd, IntPtr hostCabinet, bool mayBeTearOff) {
            IShellWindowsDisp shellWindows = null;
            try {
                using (Win32.EnterHighResTimer())
                using (Win32.AttachToInteractiveDesktop()) {
                    shellWindows = ShellCom.CreateShellWindows();

                    string openedPath = string.Empty;
                    List<string> selectedItems = null;
                    bool isSpecial = false;

                    // 1. 1ms 精度检测新窗口路径与标题（不占用主 STA 线程套间，最多等 2500ms）
                    Stopwatch waitSw = Stopwatch.StartNew();
                    while (waitSw.ElapsedMilliseconds < 2500) {
                        if (IsTabTearOff(newHwnd)) {
                            lock (_lock) {
                                _pendingInterception.Remove(newHwnd);
                            }
                            Win32.RestoreWindow(newHwnd);
                            RefreshAllKnownCabinetTabs();
                            return;
                        }

                        string curTitle = Win32.GetWindowTitle(newHwnd);
                        if (IsSpecialSystemWindow(null, curTitle)) {
                            isSpecial = true;
                            break;
                        }
                        if (string.Equals(curTitle, "回收站", StringComparison.OrdinalIgnoreCase) ||
                            curTitle.StartsWith("回收站 - ", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(curTitle, "Recycle Bin", StringComparison.OrdinalIgnoreCase) ||
                            curTitle.StartsWith("Recycle Bin - ", StringComparison.OrdinalIgnoreCase)) {
                            openedPath = "shell:RecycleBinFolder";
                            break;
                        }

                        openedPath = GetPathAndSelectionFromHwnd(newHwnd, shellWindows, out selectedItems);

                        if (IsSpecialSystemWindow(openedPath, curTitle)) {
                            isSpecial = true;
                            break;
                        }

                        if (!string.IsNullOrEmpty(openedPath)) {
                            break;
                        }

                        Thread.Sleep(8);
                    }

                    // 2. 如果识别为控制面板等特殊系统窗口：放行并恢复显示
                    if (isSpecial) {
                        lock (_lock) {
                            _pendingInterception.Remove(newHwnd);
                        }
                        Win32.RestoreWindow(newHwnd);
                        RefreshAllKnownCabinetTabs();
                        return;
                    }

                    // 3. 仅当可能为标签拖拽拆分时，才做最多 5 次 × 10ms (50ms) 的 IsTabTearOff 二次确认；
                    //    桌面/浏览器/终端等外部打开场景直接 0ms 跳过死等与冗余等待
                    if (!string.IsNullOrEmpty(openedPath) && mayBeTearOff) {
                        for (int j = 0; j < 5; j++) {
                            if (IsTabTearOff(newHwnd)) {
                                lock (_lock) {
                                    _pendingInterception.Remove(newHwnd);
                                }
                                Win32.RestoreWindow(newHwnd);
                                RefreshAllKnownCabinetTabs();
                                return;
                            }
                            if (selectedItems == null || selectedItems.Count == 0) {
                                List<string> lateSel;
                                GetPathAndSelectionFromHwnd(newHwnd, shellWindows, out lateSel);
                                if (lateSel != null && lateSel.Count > 0) {
                                    selectedItems = lateSel;
                                }
                            }
                            Thread.Sleep(10);
                        }
                    }

                    // 4. 如果超时后仍未捕获到任何有效路径：安全回退恢复新窗口显示（若仍不可见则移出 _knownCabinets）
                    if (string.IsNullOrEmpty(openedPath)) {
                        lock (_lock) {
                            _pendingInterception.Remove(newHwnd);
                            if (!Win32.IsWindowVisible(newHwnd)) {
                                _knownCabinets.Remove(newHwnd);
                            }
                        }
                        Win32.RestoreWindow(newHwnd);
                        RefreshAllKnownCabinetTabs();
                        return;
                    }

                    // 4.5 再次确认宿主窗口仍然存活；若原宿主已关闭，尝试重新选取其它可用宿主，若无则直接恢复新窗口
                    if (!Win32.IsWindow(hostCabinet) || Win32.IsWindowInterceptedHidden(hostCabinet)) {
                        lock (_lock) {
                            hostCabinet = ExplorerManager.SelectBestCabinet(Win32.GetAllCabinetWindows(), newHwnd, _pendingInterception);
                            if (hostCabinet == IntPtr.Zero) {
                                _pendingInterception.Remove(newHwnd);
                            }
                        }
                        if (hostCabinet == IntPtr.Zero) {
                            Win32.RestoreWindow(newHwnd);
                            RefreshAllKnownCabinetTabs();
                            return;
                        }
                    }

                    // 5. 确认是外部打开的文件夹（或回收站）：
                    // 在路由期间将 newHwnd 标记为 _closingCabinets（并保持在 _pendingInterception 中），
                    // 防止 Explorer 内部二次 SHOW 触发重复拦截或显形；
                    // 先在宿主窗口中打开该路径并置前，再静默关闭早已隐形的废弃窗口
                    lock (_lock) {
                        _closingCabinets.Add(newHwnd);
                    }

                    ExplorerManager.RouteOpenIntoCabinet(hostCabinet, openedPath, shellWindows, selectedItems);
                    Win32.ForceForegroundWindow(hostCabinet);

                    Win32.ForgetSavedWindowStyle(newHwnd);
                    Win32.PostMessage(newHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

                    lock (_lock) {
                        _pendingInterception.Remove(newHwnd);
                        _knownCabinets.Remove(newHwnd);
                        HashSet<IntPtr> interceptedTabs;
                        if (_cabinetTabs.TryGetValue(newHwnd, out interceptedTabs)) {
                            foreach (IntPtr t in interceptedTabs) {
                                _tabToCabinet.Remove(t);
                            }
                            _cabinetTabs.Remove(newHwnd);
                        }
                    }

                    // 路由完成后同步宿主窗口标签状态
                    RefreshAllKnownCabinetTabs();
                }
            } catch (Exception ex) {
                Trace.WriteLine("HandleNewExplorerWindow error: " + ex.Message);
                lock (_lock) {
                    _pendingInterception.Remove(newHwnd);
                }
                Win32.RestoreWindow(newHwnd);
                RefreshAllKnownCabinetTabs();
            } finally {
                ShellCom.ReleaseCom(shellWindows);
            }
        }

        private static string GetPathAndSelectionFromHwnd(IntPtr hWnd, IShellWindowsDisp shellWindows, out List<string> selectedItems) {
            selectedItems = null;
            if (shellWindows == null) return string.Empty;
            try {
                int count = shellWindows.Count;
                for (int i = count - 1; i >= 0; i--) {
                    try {
                        IWebBrowser2Disp wb = shellWindows.Item(i) as IWebBrowser2Disp;
                        if (wb != null && wb.HWND == (long)hWnd) {
                            string p = ExtractPathFromBrowser(wb);
                            if (!string.IsNullOrEmpty(p)) {
                                // 仅当目标窗口已完成视图加载 (!Busy) 时才读取 SelectedItems，避免对即将关闭的窗口阻塞 ~1.9s
                                bool isBusy = true;
                                try { isBusy = wb.Busy; } catch {}
                                if (!isBusy) {
                                    selectedItems = ExtractSelectedPathsFromBrowser(wb);
                                }
                                return p;
                            }
                        }
                    } catch {}
                }
            } catch {}
            return string.Empty;
        }

        public static List<string> ExtractSelectedPathsFromBrowser(object browserObj) {
            List<string> list = null;
            try {
                IWebBrowser2Disp wb = browserObj as IWebBrowser2Disp;
                dynamic doc = (wb != null) ? wb.Document : ((dynamic)browserObj).Document;
                if (doc != null) {
                    dynamic items = doc.SelectedItems();
                    if (items != null) {
                        int count = (int)items.Count;
                        if (count > 0) {
                            list = new List<string>(count);
                            for (int i = 0; i < count; i++) {
                                dynamic item = items.Item(i);
                                if (item != null) {
                                    string p = (string)item.Path;
                                    if (!string.IsNullOrEmpty(p)) {
                                        list.Add(p);
                                    }
                                }
                            }
                        }
                    }
                }
            } catch {}
            return list;
        }

        public static string ExtractPathFromBrowser(object browserObj) {
            IWebBrowser2Disp wb = browserObj as IWebBrowser2Disp;
            // 1. 优先读取轻量级的 LocationURL (file:///...)，避免过早访问 Document.Folder.Self 引发跨进程阻塞
            try {
                string url = (wb != null) ? wb.LocationURL : (string)((dynamic)browserObj).LocationURL;
                if (!string.IsNullOrEmpty(url)) {
                    if (url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ||
                        url.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) {
                        return new Uri(url).LocalPath;
                    }
                }
            } catch {}

            // 2. 在访问 Document 前先检查 Busy：若窗口仍在加载视图，立即返回 null（0ms），绝不阻塞 ~2s 等待 ShellView 初始化
            try {
                bool isBusy = (wb != null) ? wb.Busy : (bool)((dynamic)browserObj).Busy;
                if (isBusy) {
                    return null;
                }
            } catch {}

            // 3. 虚拟目录（如回收站、此电脑、控制面板等 LocationURL 为空且 !Busy 时）读取 Document.Folder.Self.Path
            try {
                dynamic doc = (wb != null) ? wb.Document : ((dynamic)browserObj).Document;
                if (doc != null) {
                    dynamic folder = doc.Folder;
                    if (folder != null) {
                        dynamic self = folder.Self;
                        if (self != null && !string.IsNullOrEmpty((string)self.Path)) {
                            return (string)self.Path;
                        }
                    }
                }
            } catch {}

            try {
                string url = (wb != null) ? wb.LocationURL : (string)((dynamic)browserObj).LocationURL;
                if (!string.IsNullOrEmpty(url)) {
                    return url;
                }
            } catch {}

            return null;
        }

        public void Dispose() {
            if (_hookId != IntPtr.Zero) {
                Win32.UnhookWinEvent(_hookId);
                _hookId = IntPtr.Zero;
            }
            if (_foregroundHookId != IntPtr.Zero) {
                Win32.UnhookWinEvent(_foregroundHookId);
                _foregroundHookId = IntPtr.Zero;
            }

            List<IntPtr> toRestorePreCloaked = null;
            lock (_lock) {
                if (_preCloakedCabinets.Count > 0) {
                    toRestorePreCloaked = new List<IntPtr>(_preCloakedCabinets);
                }
                _knownCabinets.Clear();
                _cabinetTabs.Clear();
                _tabToCabinet.Clear();
                _reparentedCabinets.Clear();
                _pendingInterception.Clear();
                _preCloakedCabinets.Clear();
                _closingCabinets.Clear();
            }
            if (toRestorePreCloaked != null) {
                foreach (IntPtr h in toRestorePreCloaked) {
                    Win32.RestoreWindow(h);
                }
            }
            if (_trayIcon != null) {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_contextMenu != null) {
                _contextMenu.Dispose();
                _contextMenu = null;
            }
        }
    }
}
