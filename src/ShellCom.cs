using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ExplorerTabRouter {
    [ComImport]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IShellWindowsDisp {
        int Count { [DispId(0x60020000)] get; }

        [DispId(0)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object Item([In] object index);
    }

    [ComImport]
    [Guid("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IWebBrowser2Disp {
        [DispId(203)]
        object Document { get; }

        [DispId(210)]
        string LocationName { get; }

        [DispId(211)]
        string LocationURL { get; }

        [DispId(212)]
        bool Busy { get; }

        [DispId(-515)]
        long HWND { get; }

        [DispId(500)]
        void Navigate2(
            [In] ref object URL,
            [In] ref object Flags,
            [In] ref object TargetFrameName,
            [In] ref object PostData,
            [In] ref object Headers);
    }

    public static class ShellCom {
        private static readonly Guid CLSID_ShellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            IntPtr pbc,
            out IntPtr ppidl,
            uint sfgaoIn,
            out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern uint ILGetSize(IntPtr pidl);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        public static object CreateShellWindowsObject() {
            try {
                Type t = Type.GetTypeFromCLSID(CLSID_ShellWindows);
                if (t == null) return null;
                return Activator.CreateInstance(t);
            } catch {
                return null;
            }
        }

        public static IShellWindowsDisp CreateShellWindows() {
            object obj = CreateShellWindowsObject();
            return obj as IShellWindowsDisp;
        }

        public static void ReleaseCom(object obj) {
            // CLSID_ShellWindows 等进程内共享单例 COM 对象由 CLR 统一管理生命周期，避免 FinalReleaseComObject 摧毁其他并发线程持有的 RCW
        }

        public static bool TryNavigateString(IWebBrowser2Disp browser, string path) {
            if (browser == null || string.IsNullOrEmpty(path)) return false;
            try {
                object url = path;
                object empty = Missing.Value;
                browser.Navigate2(ref url, ref empty, ref empty, ref empty, ref empty);
                return true;
            } catch {
                return false;
            }
        }

        /// <summary>
        /// 将任意 ::{CLSID} 或 shell:... 解析名称转为 PIDL SAFEARRAY(VT_UI1) 并调用 Navigate2，兼容全部虚拟目录
        /// </summary>
        public static bool TryNavigateToPidl(IWebBrowser2Disp browser, string parsingName) {
            if (browser == null || string.IsNullOrEmpty(parsingName)) return false;
            IntPtr pidl = IntPtr.Zero;
            try {
                uint sfgaoOut;
                int hr = SHParseDisplayName(parsingName, IntPtr.Zero, out pidl, 0, out sfgaoOut);
                if (hr != 0 || pidl == IntPtr.Zero) return false;

                uint size = ILGetSize(pidl);
                if (size == 0 || size > 65536) return false;

                byte[] pidlBytes = new byte[size];
                Marshal.Copy(pidl, pidlBytes, 0, (int)size);

                object url = pidlBytes;
                object empty = Missing.Value;
                browser.Navigate2(ref url, ref empty, ref empty, ref empty, ref empty);
                return true;
            } catch {
                return false;
            } finally {
                if (pidl != IntPtr.Zero) {
                    CoTaskMemFree(pidl);
                }
            }
        }
    }
}
