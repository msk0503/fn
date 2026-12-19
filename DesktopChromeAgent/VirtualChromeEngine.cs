using System.Windows.Automation;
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
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_ACTIVATE = 0x0006;
        private const uint WM_MOUSEWHEEL = 0x020A;
        private const int VK_CONTROL = 0x11;
        private const int VK_V = 0x56;
        [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        private IntPtr _hDesktop = IntPtr.Zero;
        private IntPtr _hOriginalDesktop = IntPtr.Zero;
        private IntPtr _chromeTopHwnd = IntPtr.Zero;
        private uint _rootChromePid = 0;
        private string _activeProfileDirPath = string.Empty;
        private ChromeConflictGuard _conflictGuard;
        private readonly object _lockObj = new object();
        private const string DESKTOP_NAME = "HiddenWorkDesk";
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSource, int xSrc, int ySrc, int rop);
        private const int SRCCOPY = 0x00CC0020;
        private bool _isOffscreenMode = false;
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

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
                    if (_isOffscreenMode) return _chromeTopHwnd != IntPtr.Zero && IsWindow(_chromeTopHwnd);
                    return _hDesktop != IntPtr.Zero && _chromeTopHwnd != IntPtr.Zero && IsWindow(_chromeTopHwnd);
                }
            }
        }

        public bool LaunchInVirtualDesktop(string startUrl = "https://google.com")
        {
            lock (_lockObj)
            {
                if (IsActive) return true;
                string chromeExe = FindChromeExecutable();
                string profileName = GetLastUsedProfileName(out string fullProfilePath);
                if (string.IsNullOrEmpty(chromeExe) || string.IsNullOrEmpty(profileName)) return false;

                _activeProfileDirPath = fullProfilePath;
                var existingWins = GetDefaultDesktopChromeWindows();

                if (existingWins.Count > 0)
                {
                    // [하이브리드 분기 A] 기본 데스크톱에 Chrome 실행 중 -> 오프스크린 새 창으로 숨김 실행
                    _isOffscreenMode = true;
                    Process.Start(chromeExe, $"--profile-directory=\"{profileName}\" --disable-gpu --force-renderer-accessibility --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --new-window \"{startUrl}\"");

                    for (int i = 0; i < 100; i++)
                    {
                        Thread.Sleep(30);
                        var newWin = GetDefaultDesktopChromeWindows().FirstOrDefault(w => !existingWins.Contains(w));
                        if (newWin != IntPtr.Zero)
                        {
                            _chromeTopHwnd = newWin;
                            int exStyle = GetWindowLong(_chromeTopHwnd, -20);
                            // WS_EX_TOOLWINDOW(0x80) | WS_EX_LAYERED(0x80000) | WS_EX_TRANSPARENT(0x20), WS_EX_APPWINDOW(0x40000) 제거
                            SetWindowLong(_chromeTopHwnd, -20, (exStyle | 0x00000080 | 0x00080000 | 0x00000020) & ~0x00040000);
                            SetLayeredWindowAttributes(_chromeTopHwnd, 0, 1, 0x00000002); // Alpha = 1 (육안 식별 불가 + DWM 렌더링 유지)
                            ShowWindow(_chromeTopHwnd, 4); // SW_SHOWNOACTIVATE
                            int scrW = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width; SetWindowPos(_chromeTopHwnd, (IntPtr)1, scrW - 1, 0, 1280, 800, 0x0010 | 0x0040); // HWND_BOTTOM(1), SWP_NOACTIVATE
                            return true;
                        }
                    }
                    _isOffscreenMode = false;
                    return false;
                }

                // [하이브리드 분기 B] 기본 데스크톱에 Chrome 미실행 -> CreateDesktop 가상 데스크톱 격리 실행
                _isOffscreenMode = false;
                _hOriginalDesktop = GetThreadDesktop(GetCurrentThreadId());
                _hDesktop = CreateDesktop(DESKTOP_NAME, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
                if (_hDesktop == IntPtr.Zero) return false;

                _conflictGuard?.Dispose();
                _conflictGuard = new ChromeConflictGuard(() => IsActive && !_isOffscreenMode, GetVirtualDesktopProcessIds, () => StopAndCleanInternal(false), _activeProfileDirPath);
                _conflictGuard.StartMonitoring();

                STARTUPINFO si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = DESKTOP_NAME };
                string cmdLine = $"\"{chromeExe}\" --profile-directory=\"{profileName}\" --disable-gpu --force-renderer-accessibility --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-gpu-compositing --use-gl=angle --use-angle=swiftshader --no-first-run --no-default-browser-check --window-position=0,0 --window-size=1280,800 \"{startUrl}\"";
                if (!CreateProcess(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out PROCESS_INFORMATION pi)) { StopAndCleanInternal(false); return false; }

                _rootChromePid = pi.dwProcessId;
                for (int i = 0; i < 100; i++)
                {
                    Thread.Sleep(50);
                    IntPtr found = IntPtr.Zero;
                    EnumDesktopWindows(_hDesktop, (hWnd, lParam) => { if (!IsWindowVisible(hWnd)) return true; StringBuilder sb = new StringBuilder(256); GetClassName(hWnd, sb, sb.Capacity); if (sb.ToString() == "Chrome_WidgetWin_1") { found = hWnd; return false; } return true; }, IntPtr.Zero);
                    if (found != IntPtr.Zero) { _chromeTopHwnd = found; if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop); try { SetWindowPos(_chromeTopHwnd, IntPtr.Zero, 0, 0, 1280, 800, 0x0004 | 0x0040); } finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); } return true; }
                }
                StopAndCleanInternal(false);
                return false;
            }
        }

        public byte[] CaptureJpeg(long quality = 75L)
        {
            if (!IsActive) return null;

            bool useVirtDesk = !_isOffscreenMode && _hDesktop != IntPtr.Zero;
            if (useVirtDesk) SetThreadDesktop(_hDesktop);
            try
            {
                GetWindowRect(_chromeTopHwnd, out RECT rect);
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w <= 0 || h <= 0) return null;

                using (Bitmap bmp = new Bitmap(w, h))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        IntPtr hdcDest = g.GetHdc();
                        PrintWindow(_chromeTopHwnd, hdcDest, PW_RENDERFULLCONTENT);
                        g.ReleaseHdc(hdcDest);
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
                if (useVirtDesk) SetThreadDesktop(_hOriginalDesktop);
            }
        }

        public void SendClick(int x, int y)
        {
            if (!IsActive) return;
            if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop);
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
            finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendText(string text)
        {
            if (!IsActive) return;
            if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop);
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
            finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendKey(int vkCode)
        {
            if (!IsActive) return;
            if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop);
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
            finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); }
        }

        private void SendCtrlCombo(byte vkKey)
        {
            keybd_event((byte)VK_CONTROL, 0x1D, 0, UIntPtr.Zero);
            Thread.Sleep(30);
            keybd_event(vkKey, 0, 0, UIntPtr.Zero);
            Thread.Sleep(30);
            keybd_event(vkKey, 0, 2, UIntPtr.Zero);
            Thread.Sleep(30);
            keybd_event((byte)VK_CONTROL, 0x1D, 2, UIntPtr.Zero);
            Thread.Sleep(50);
        }

        

        public void SendPasteText(string text)
        {
            if (!IsActive || string.IsNullOrEmpty(text)) return;
            Thread sta = new Thread(() => { try { System.Windows.Forms.Clipboard.SetText(text); } catch { } });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();

            if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop);
            try { SendCtrlCombo((byte)VK_V); }
            finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); }
        }

        public string CopyAllPageText()
        {
            if (!IsActive) return string.Empty;
            var sb = new StringBuilder();
            bool useVirtDesk = !_isOffscreenMode && _hDesktop != IntPtr.Zero;
            if (useVirtDesk) SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr renderHwnd = FindDeepRenderWidget();
                IntPtr target = renderHwnd != IntPtr.Zero ? renderHwnd : _chromeTopHwnd;
                AutomationElement root = AutomationElement.FromHandle(target);
                if (root != null)
                {
                    // 1. 문서 본문 영역(Document) 우선 탐색
                    var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                    AutomationElement scanRoot = doc ?? root;

                    // 2. 페이지 내 모든 하위 노드를 순회하며 표시 텍스트(Name) 및 입력값(Value) 추출
                    var allNodes = scanRoot.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                    string lastLine = "";
                    foreach (AutomationElement el in allNodes)
                    {
                        try
                        {
                            string name = el.Current.Name;
                            if (!string.IsNullOrWhiteSpace(name) && name != lastLine)
                            {
                                sb.AppendLine(name.Trim());
                                lastLine = name;
                            }
                            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out object vpObj) && vpObj is ValuePattern vp)
                            {
                                string val = vp.Current.Value;
                                if (!string.IsNullOrWhiteSpace(val) && val != lastLine && !val.StartsWith("http"))
                                {
                                    sb.AppendLine(val.Trim());
                                    lastLine = val;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            finally { if (useVirtDesk) SetThreadDesktop(_hOriginalDesktop); }
            return sb.ToString();
        }

        public string CopySelectedText()
        {
            if (!IsActive) return string.Empty;
            if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop);
            try { SendCtrlCombo(0x43); } // Ctrl + C
            finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); }

            Thread.Sleep(120);
            string result = string.Empty;
            Thread sta = new Thread(() => { try { if (System.Windows.Forms.Clipboard.ContainsText()) result = System.Windows.Forms.Clipboard.GetText(); } catch { } });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            return result;
        }

        public void SendWheel(int delta, int x = 640, int y = 400)
        {
            if (!IsActive) return;
            bool useVirtDesk = !_isOffscreenMode && _hDesktop != IntPtr.Zero;
            if (useVirtDesk) SetThreadDesktop(_hDesktop);
            try
            {
                IntPtr target = FindDeepRenderWidget();
                if (target == IntPtr.Zero) target = _chromeTopHwnd;

                // 1순위: UI Automation ScrollPattern으로 포커스/마우스 무관하게 숨김 창 내부만 직접 스크롤
                bool scrolled = false;
                try
                {
                    AutomationElement el = AutomationElement.FromHandle(target);
                    if (el != null)
                    {
                        var scrollEl = el.TryGetCurrentPattern(ScrollPattern.Pattern, out object p) ? el :
                            el.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));
                        if (scrollEl != null && scrollEl.TryGetCurrentPattern(ScrollPattern.Pattern, out object spObj) && spObj is ScrollPattern sp && sp.Current.VerticallyScrollable)
                        {
                            sp.ScrollVertical(delta > 0 ? ScrollAmount.SmallDecrement : ScrollAmount.SmallIncrement);
                            scrolled = true;
                        }
                    }
                }
                catch { }

                // 2순위 폴백: ScrollPattern 미지원 페이지일 경우 숨김 렌더링 창에만 PageUp(0x21)/PageDown(0x22) 전송
                if (!scrolled)
                {
                    int vk = delta > 0 ? 0x21 : 0x22;
                    uint scan = (uint)vk << 16;
                    PostMessage(target, WM_KEYDOWN, (IntPtr)vk, (IntPtr)(1 | scan));
                    Thread.Sleep(20);
                    PostMessage(target, WM_KEYUP, (IntPtr)vk, (IntPtr)(1 | scan | 0xC0000000));
                }
            }
            finally { if (useVirtDesk) SetThreadDesktop(_hOriginalDesktop); }
        }

        public void SendDrag(int x1, int y1, int x2, int y2)
        {
            if (!IsActive) return;
            if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hDesktop != IntPtr.Zero) SetThreadDesktop(_hDesktop);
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
            finally { if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) if (!_isOffscreenMode && _hOriginalDesktop != IntPtr.Zero) SetThreadDesktop(_hOriginalDesktop); }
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
            IntPtr offscreenHwnd = IntPtr.Zero;
            bool wasOffscreen = false;
            var pidsToKill = new HashSet<int>();

            lock (_lockObj)
            {
                wasOffscreen = _isOffscreenMode;
                offscreenHwnd = _chromeTopHwnd;
                desktopToClose = _hDesktop;
                if (!wasOffscreen) pidsToKill = GetVirtualDesktopProcessIds();
                _isOffscreenMode = false;
                _hDesktop = IntPtr.Zero;
                _chromeTopHwnd = IntPtr.Zero;
                _rootChromePid = 0;
            }

            if (wasOffscreen)
            {
                if (offscreenHwnd != IntPtr.Zero && IsWindow(offscreenHwnd))
                    PostMessage(offscreenHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return;
            }

            if (wasOffscreen)
            {
                if (offscreenHwnd != IntPtr.Zero && IsWindow(offscreenHwnd))
                    PostMessage(offscreenHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return;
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

        private List<IntPtr> GetDefaultDesktopChromeWindows()
        {
            var list = new List<IntPtr>();
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                StringBuilder sb = new StringBuilder(256);
                GetClassName(hWnd, sb, sb.Capacity);
                if (sb.ToString() == "Chrome_WidgetWin_1") list.Add(hWnd);
                return true;
            }, IntPtr.Zero);
            return list;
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
