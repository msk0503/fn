using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DesktopChromeAgent
{
    public class VirtualChromeEngine : IDisposable
    {
        private const uint WM_MOUSEWHEEL = 0x020A;
        private const int VK_CONTROL = 0x11;
        private const int VK_V = 0x56;
        private IntPtr _hDesktop = IntPtr.Zero;
        private IntPtr _hOriginalDesktop = IntPtr.Zero;
        private IntPtr _chromeTopHwnd = IntPtr.Zero;
        private uint _rootChromePid = 0;
        private string _activeProfileDirPath = string.Empty;
        private ChromeConflictGuard _conflictGuard;
        private readonly object _lockObj = new object();
        private const string DESKTOP_NAME = "HiddenWorkDesk";

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateDesktop(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, int dwFlags, uint dwDesiredAccess, IntPtr lpsa);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool SetThreadDesktop(IntPtr hDesktop);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcess(
            string lpApplicationName, string lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
            bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumDesktopWindows(IntPtr hDesktop, EnumWindowsProc lpfn, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
            public int dwX; public int dwY; public int dwXSize; public int dwYSize;
            public int dwXCountChars; public int dwYCountChars; public int dwFillAttribute;
            public int dwFlags; public short wShowWindow; public short cbReserved2;
            public IntPtr lpReserved2; public IntPtr hStdInput; public IntPtr hStdOutput; public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess; public IntPtr hThread; public uint dwProcessId; public uint dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        private const uint GENERIC_ALL = 0x10000000;
        private const uint PW_RENDERFULLCONTENT = 0x00000002;
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_CHAR = 0x0102;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;

        public bool IsActive
        {
            get
            {
                lock (_lockObj)
                {
                    return _hDesktop != IntPtr.Zero && _chromeTopHwnd != IntPtr.Zero && IsWindow(_chromeTopHwnd);
                }
            }
        }

        public bool LaunchInVirtualDesktop(string startUrl = "https://google.com")
        {
            lock (_lockObj)
            {
                if (IsActive) return true;
                if (IsDefaultDesktopChromeRunning()) return false;

                string chromeExe = FindChromeExecutable();
                string profileName = GetLastUsedProfileName(out string fullProfilePath);
                if (string.IsNullOrEmpty(chromeExe) || string.IsNullOrEmpty(profileName)) return false;

                _activeProfileDirPath = fullProfilePath;
                _hOriginalDesktop = GetThreadDesktop(GetCurrentThreadId());
                _hDesktop = CreateDesktop(DESKTOP_NAME, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
                if (_hDesktop == IntPtr.Zero) return false;

                _conflictGuard?.Dispose();
                _conflictGuard = new ChromeConflictGuard(
                    () => IsActive,
                    GetVirtualDesktopProcessIds,
                    () => StopAndCleanInternal(deleteHistory: false),
                    _activeProfileDirPath
                );
                _conflictGuard.StartMonitoring();

                STARTUPINFO si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(si);
                si.lpDesktop = DESKTOP_NAME;

                string cmdLine = $"\"{chromeExe}\" --profile-directory=\"{profileName}\" --disable-gpu --disable-gpu-compositing --disable-software-rasterizer=false --use-gl=angle --use-angle=swiftshader --no-first-run --no-default-browser-check --window-position=0,0 --window-size=1280,800 \"{startUrl}\"";
                if (!CreateProcess(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out PROCESS_INFORMATION pi))
                {
                    StopAndCleanInternal(deleteHistory: false);
                    return false;
                }

                _rootChromePid = pi.dwProcessId;

                for (int i = 0; i < 100; i++)
                {
                    Thread.Sleep(50);
                    IntPtr found = IntPtr.Zero;
                    EnumDesktopWindows(_hDesktop, (hWnd, lParam) =>
                    {
                        if (!IsWindowVisible(hWnd)) return true;
                        StringBuilder sb = new StringBuilder(256);
                        GetClassName(hWnd, sb, sb.Capacity);
                        if (sb.ToString() == "Chrome_WidgetWin_1") { found = hWnd; return false; }
                        return true;
                    }, IntPtr.Zero);

                    if (found != IntPtr.Zero)
                    {
                        _chromeTopHwnd = found;
                        SetThreadDesktop(_hDesktop);
                        try { SetWindowPos(_chromeTopHwnd, IntPtr.Zero, 0, 0, 1280, 800, 0x0004 | 0x0040); }
                        finally { SetThreadDesktop(_hOriginalDesktop); }
                        return true;
                    }
                }

                StopAndCleanInternal(deleteHistory: false);
                return false;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSource, int xSrc, int ySrc, int rop);

        private const int SRCCOPY = 0x00CC0020;

        public byte[] CaptureJpeg(long quality = 75L)
        {
            if (!IsActive) return null;

            SetThreadDesktop(_hDesktop);
            try
            {
                GetWindowRect(_chromeTopHwnd, out RECT rect);
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w <= 0 || h <= 0) return null;

                // 창 및 자식 렌더링 위젯에 강제 다시 그리기(WM_PAINT) 요청
                RedrawWindow(_chromeTopHwnd, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);

                using (Bitmap bmp = new Bitmap(w, h))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdcDest = g.GetHdc();
                        bool ok = PrintWindow(_chromeTopHwnd, hdcDest, PW_RENDERFULLCONTENT);
                        if (!ok)
                        {
                            PrintWindow(_chromeTopHwnd, hdcDest, 0);
                        }
                        g.ReleaseHdc(hdcDest);

                        // PrintWindow 결과가 완전히 검은색인지 중앙 픽셀 샘플링 검사 후 BitBlt 폴백
                        Color c1 = bmp.GetPixel(w / 2, h / 2);
                        Color c2 = bmp.GetPixel(w / 4, 20);
                        if (c1.R == 0 && c1.G == 0 && c1.B == 0 && c2.R == 0 && c2.G == 0 && c2.B == 0)
                        {
                            IntPtr hdcSrc = GetWindowDC(_chromeTopHwnd);
                            IntPtr hdcMem = g.GetHdc();
                            BitBlt(hdcMem, 0, 0, w, h, hdcSrc, 0, 0, SRCCOPY);
                            g.ReleaseHdc(hdcMem);
                            ReleaseDC(_chromeTopHwnd, hdcSrc);
                        }
                    }

                    using (MemoryStream ms = new MemoryStream())
                    {
                        ImageCodecInfo jpgEncoder = ImageCodecInfo.GetImageDecoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                        EncoderParameters ep = new EncoderParameters(1);
                        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                        bmp.Save(ms, jpgEncoder, ep);
                        return ms.ToArray();
                    }
                }
            }
            finally
            {
                SetThreadDesktop(_hOriginalDesktop);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_ACTIVATE = 0x0006;

        public void SendClick(int x, int y)
        {
            if (!IsActive) return;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = (y < 85 || renderHwnd == IntPtr.Zero) ? _chromeTopHwnd : renderHwnd;

                int targetX = x;
                int targetY = y;
                if (target != _chromeTopHwnd)
                {
                    POINT pt = new POINT { X = x, Y = y };
                    ClientToScreen(_chromeTopHwnd, ref pt);
                    ScreenToClient(target, ref pt);
                    targetX = pt.X;
                    targetY = pt.Y;
                }

                IntPtr lParam = (IntPtr)((targetY << 16) | (targetX & 0xFFFF));
                PostMessage(_chromeTopHwnd, WM_ACTIVATE, (IntPtr)1, IntPtr.Zero);
                PostMessage(target, WM_MOUSEMOVE, IntPtr.Zero, lParam);
                Thread.Sleep(20);
                PostMessage(target, WM_LBUTTONDOWN, (IntPtr)1, lParam);
                Thread.Sleep(30);
                PostMessage(target, WM_LBUTTONUP, IntPtr.Zero, lParam);
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendText(string text)
        {
            if (!IsActive) return;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                foreach (char c in text)
                {
                    PostMessage(target, WM_CHAR, (IntPtr)c, IntPtr.Zero);
                    Thread.Sleep(15);
                }
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendKey(int vkCode)
        {
            if (!IsActive) return;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                uint scanCode = (uint)vkCode << 16;
                IntPtr lParamDown = (IntPtr)(1 | scanCode);
                IntPtr lParamUp = (IntPtr)(1 | scanCode | 0xC0000000);

                PostMessage(target, WM_KEYDOWN, (IntPtr)vkCode, lParamDown);
                Thread.Sleep(20);
                PostMessage(target, WM_KEYUP, (IntPtr)vkCode, lParamUp);
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendPasteText(string text)
        {
            if (!IsActive || string.IsNullOrEmpty(text)) return;
            Thread sta = new Thread(() => { try { System.Windows.Forms.Clipboard.SetText(text); } catch { } });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();

            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                PostMessage(target, WM_KEYDOWN, (IntPtr)VK_CONTROL, (IntPtr)(1 | (0x1D << 16)));
                Thread.Sleep(20);
                PostMessage(target, WM_KEYDOWN, (IntPtr)VK_V, (IntPtr)(1 | (0x2F << 16)));
                Thread.Sleep(25);
                PostMessage(target, WM_KEYUP, (IntPtr)VK_V, (IntPtr)(1 | (0x2F << 16) | 0xC0000000));
                Thread.Sleep(20);
                PostMessage(target, WM_KEYUP, (IntPtr)VK_CONTROL, (IntPtr)(1 | (0x1D << 16) | 0xC0000000));
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendWheel(int delta, int x = 640, int y = 400)
        {
            if (!IsActive) return;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                POINT pt = new POINT { X = x, Y = y };
                ClientToScreen(_chromeTopHwnd, ref pt);
                IntPtr lParam = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
                IntPtr wParam = (IntPtr)((delta << 16) & 0xFFFF0000);
                PostMessage(target, WM_MOUSEWHEEL, wParam, lParam);
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendDrag(int x1, int y1, int x2, int y2)
        {
            if (!IsActive) return;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = (y1 < 85 || renderHwnd == IntPtr.Zero) ? _chromeTopHwnd : renderHwnd;
                POINT p1 = new POINT { X = x1, Y = y1 }, p2 = new POINT { X = x2, Y = y2 };
                if (target != _chromeTopHwnd) { ClientToScreen(_chromeTopHwnd, ref p1); ScreenToClient(target, ref p1); ClientToScreen(_chromeTopHwnd, ref p2); ScreenToClient(target, ref p2); }
                IntPtr lp1 = (IntPtr)((p1.Y << 16) | (p1.X & 0xFFFF));
                IntPtr lp2 = (IntPtr)((p2.Y << 16) | (p2.X & 0xFFFF));
                PostMessage(target, WM_LBUTTONDOWN, (IntPtr)1, lp1);
                Thread.Sleep(25);
                PostMessage(target, WM_MOUSEMOVE, (IntPtr)1, lp2);
                Thread.Sleep(25);
                PostMessage(target, WM_LBUTTONUP, IntPtr.Zero, lp2);
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }
        }

        public string CopyAllPageText()
        {
            if (!IsActive) return string.Empty;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                // Ctrl + A (전체 선택)
                PostMessage(target, WM_KEYDOWN, (IntPtr)VK_CONTROL, (IntPtr)(1 | (0x1D << 16)));
                Thread.Sleep(20);
                PostMessage(target, WM_KEYDOWN, (IntPtr)0x41, (IntPtr)(1 | (0x1E << 16)));
                Thread.Sleep(25);
                PostMessage(target, WM_KEYUP, (IntPtr)0x41, (IntPtr)(1 | (0x1E << 16) | 0xC0000000));
                Thread.Sleep(20);
                PostMessage(target, WM_KEYUP, (IntPtr)VK_CONTROL, (IntPtr)(1 | (0x1D << 16) | 0xC0000000));
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }

            Thread.Sleep(150);
            return CopySelectedText();
        }

        public string CopySelectedText()
        {
            if (!IsActive) return string.Empty;
            SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                PostMessage(target, WM_KEYDOWN, (IntPtr)VK_CONTROL, (IntPtr)(1 | (0x1D << 16)));
                Thread.Sleep(20);
                PostMessage(target, WM_KEYDOWN, (IntPtr)0x43, (IntPtr)(1 | (0x2E << 16)));
                Thread.Sleep(25);
                PostMessage(target, WM_KEYUP, (IntPtr)0x43, (IntPtr)(1 | (0x2E << 16) | 0xC0000000));
                Thread.Sleep(20);
                PostMessage(target, WM_KEYUP, (IntPtr)VK_CONTROL, (IntPtr)(1 | (0x1D << 16) | 0xC0000000));
            }
            finally { SetThreadDesktop(_hOriginalDesktop); }

            Thread.Sleep(100);
            string result = string.Empty;
            Thread sta = new Thread(() => { try { if (System.Windows.Forms.Clipboard.ContainsText()) result = System.Windows.Forms.Clipboard.GetText(); } catch { } });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            return result;
        }

        private IntPtr FindDeepRenderWidget()
        {
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(_chromeTopHwnd, (hWnd, lParam) =>
            {
                StringBuilder sb = new StringBuilder(256);
                GetClassName(hWnd, sb, sb.Capacity);
                if (sb.ToString() == "Chrome_RenderWidgetHostHWND")
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public void StopAndDeleteHistory()
        {
            StopAndCleanInternal(deleteHistory: true);
        }

        private void StopAndCleanInternal(bool deleteHistory)
        {
            IntPtr desktopToClose = IntPtr.Zero;
            var pidsToKill = GetVirtualDesktopProcessIds();

            lock (_lockObj)
            {
                desktopToClose = _hDesktop;
                _hDesktop = IntPtr.Zero;
                _chromeTopHwnd = IntPtr.Zero;
                _rootChromePid = 0;
            }

            foreach (int pid in pidsToKill)
            {
                try { var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(); } catch { }
            }

            if (desktopToClose != IntPtr.Zero)
            {
                try { CloseDesktop(desktopToClose); } catch { }
            }

            if (deleteHistory && !string.IsNullOrEmpty(_activeProfileDirPath))
            {
                Thread.Sleep(250);
                ChromeConflictGuard.DeleteChromeHistoryFiles(_activeProfileDirPath);
            }
        }

        private HashSet<int> GetVirtualDesktopProcessIds()
        {
            var pids = new HashSet<int>();
            if (_rootChromePid != 0) pids.Add((int)_rootChromePid);

            if (_hDesktop != IntPtr.Zero)
            {
                EnumDesktopWindows(_hDesktop, (hWnd, lParam) =>
                {
                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid != 0) pids.Add((int)pid);
                    return true;
                }, IntPtr.Zero);
            }

            return pids;
        }

        private bool IsDefaultDesktopChromeRunning()
        {
            bool running = false;
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                StringBuilder sb = new StringBuilder(256);
                GetClassName(hWnd, sb, sb.Capacity);
                if (sb.ToString() == "Chrome_WidgetWin_1") { running = true; return false; }
                return true;
            }, IntPtr.Zero);
            return running;
        }

        private IntPtr GetRenderWidget()
        {
            if (!IsActive) return IntPtr.Zero;
            IntPtr render = FindWindowEx(_chromeTopHwnd, IntPtr.Zero, "Chrome_RenderWidgetHostHWND", null);
            return render != IntPtr.Zero ? render : _chromeTopHwnd;
        }

        private string FindChromeExecutable()
        {
            string[] regPaths = {
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe",
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe"
            };
            foreach (var rp in regPaths)
            {
                string val = Registry.GetValue(rp, "", null) as string;
                if (!string.IsNullOrEmpty(val) && File.Exists(val)) return val;
            }
            string[] fallbacks = {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };
            return fallbacks.FirstOrDefault(File.Exists);
        }

        private string GetLastUsedProfileName(out string fullProfilePath)
        {
            string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data");
            string lsPath = Path.Combine(userData, "Local State");
            string selected = "Default";

            if (File.Exists(lsPath))
            {
                try
                {
                    string json = File.ReadAllText(lsPath, Encoding.UTF8);
                    var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var root = serializer.Deserialize<Dictionary<string, object>>(json);
                    var profileObj = root["profile"] as Dictionary<string, object>;
                    if (profileObj != null && profileObj.ContainsKey("last_used"))
                    {
                        string lu = profileObj["last_used"] as string;
                        if (!string.IsNullOrEmpty(lu) && Directory.Exists(Path.Combine(userData, lu))) selected = lu;
                    }
                    else
                    {
                        var infoCache = profileObj?["info_cache"] as Dictionary<string, object>;
                        if (infoCache != null && infoCache.Count > 0) selected = infoCache.Keys.First();
                    }
                }
                catch { }
            }

            fullProfilePath = Path.Combine(userData, selected);
            return selected;
        }

        public void Dispose()
        {
            _conflictGuard?.Dispose();
            StopAndCleanInternal(deleteHistory: true);
        }
    }
}
