using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr CreateDesktop(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode, int dwFlags, uint dwDesiredAccess, IntPtr lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("user32.dll")]
    static extern bool EnumDesktopWindows(IntPtr hDesktop, EnumWindowsProc lpfn, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    static extern bool CreateProcess(
        string lpApplicationName, string lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
        IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct STARTUPINFO
    {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    const uint GENERIC_ALL = 0x10000000;
    const uint PW_RENDERFULLCONTENT = 0x00000002;
    const uint WM_ACTIVATE = 0x0006;
    const uint WM_LBUTTONDOWN = 0x0201;
    const uint WM_LBUTTONUP = 0x0202;
    const uint WM_KEYDOWN = 0x0100;
    const uint WM_KEYUP = 0x0101;
    const uint WM_CHAR = 0x0102;

    static IntPtr _hDesktop = IntPtr.Zero;
    static byte[] _latestFrame = Array.Empty<byte>();
    static readonly object _frameLock = new object();
    static IntPtr _mainHwnd = IntPtr.Zero;
    static IntPtr _inputHwnd = IntPtr.Zero;

    static void Main(string[] args)
    {
        string desktopName = "OnlineHiddenDesktop";
        _hDesktop = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);

        STARTUPINFO si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = desktopName };
        string chromeCmd = @"C:\Program Files\Google\Chrome\Application\chrome.exe --disable-gpu --window-size=1280,800 --window-position=0,0 https://google.com";
        CreateProcess(null, chromeCmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out _);

        Thread captureThread = new Thread(CaptureLoop) { IsBackground = true };
        captureThread.Start();

        HttpListener listener = new HttpListener();
        listener.Prefixes.Add("http://+:8080/");
        listener.Start();
        Console.WriteLine("원격 제어 서버 시작됨: http://localhost:8080/");

        while (true)
        {
            var context = listener.GetContext();
            _ = Task.Run(() => HandleRequest(context));
        }
    }

    static void CaptureLoop()
    {
        SetThreadDesktop(_hDesktop);
        Thread.Sleep(2000);

        while (true)
        {
            if (_mainHwnd == IntPtr.Zero)
            {
                EnumDesktopWindows(_hDesktop, (hWnd, _) =>
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    StringBuilder sb = new StringBuilder(256);
                    GetClassName(hWnd, sb, sb.Capacity);
                    if (sb.ToString() == "Chrome_WidgetWin_1")
                    {
                        _mainHwnd = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }

            if (_mainHwnd != IntPtr.Zero)
            {
                if (_inputHwnd == IntPtr.Zero)
                {
                    EnumChildWindows(_mainHwnd, (hWnd, _) =>
                    {
                        StringBuilder sb = new StringBuilder(256);
                        GetClassName(hWnd, sb, sb.Capacity);
                        if (sb.ToString() == "Chrome_RenderWidgetHostHWND")
                        {
                            _inputHwnd = hWnd;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);
                }

                GetWindowRect(_mainHwnd, out RECT rect);
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;

                if (w > 0 && h > 0)
                {
                    using Bitmap bmp = new Bitmap(w, h);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        PrintWindow(_mainHwnd, hdc, PW_RENDERFULLCONTENT);
                        g.ReleaseHdc(hdc);
                    }

                    using MemoryStream ms = new MemoryStream();
                    bmp.Save(ms, ImageFormat.Jpeg);
                    lock (_frameLock)
                    {
                        _latestFrame = ms.ToArray();
                    }
                }
            }
            Thread.Sleep(100);
        }
    }

    static void HandleRequest(HttpListenerContext ctx)
    {
        string path = ctx.Request.Url.AbsolutePath;
        var res = ctx.Response;

        try
        {
            if (path == "/")
            {
                byte[] html = Encoding.UTF8.GetBytes(GetViewerHtml());
                res.ContentType = "text/html; charset=utf-8";
                res.OutputStream.Write(html, 0, html.Length);
            }
            else if (path == "/frame")
            {
                byte[] frameCopy;
                lock (_frameLock) { frameCopy = _latestFrame; }
                res.ContentType = "image/jpeg";
                res.OutputStream.Write(frameCopy, 0, frameCopy.Length);
            }
            else if (path == "/click")
            {
                int x = int.Parse(ctx.Request.QueryString["x"] ?? "0");
                int y = int.Parse(ctx.Request.QueryString["y"] ?? "0");
                IntPtr target = _inputHwnd != IntPtr.Zero ? _inputHwnd : _mainHwnd;

                if (target != IntPtr.Zero)
                {
                    IntPtr lParam = (IntPtr)((y << 16) | (x & 0xFFFF));
                    PostMessage(target, WM_ACTIVATE, (IntPtr)1, IntPtr.Zero);
                    PostMessage(target, WM_LBUTTONDOWN, (IntPtr)1, lParam);
                    Thread.Sleep(20);
                    PostMessage(target, WM_LBUTTONUP, IntPtr.Zero, lParam);
                }
                res.StatusCode = 200;
            }
            else if (path == "/type")
            {
                string text = ctx.Request.QueryString["text"] ?? "";
                string key = ctx.Request.QueryString["key"] ?? "";
                IntPtr target = _inputHwnd != IntPtr.Zero ? _inputHwnd : _mainHwnd;

                if (target != IntPtr.Zero)
                {
                    PostMessage(target, WM_ACTIVATE, (IntPtr)1, IntPtr.Zero);
                    if (!string.IsNullOrEmpty(text))
                    {
                        foreach (char c in text)
                            PostMessage(target, WM_CHAR, (IntPtr)c, IntPtr.Zero);
                    }
                    if (key == "Enter")
                    {
                        PostMessage(target, WM_KEYDOWN, (IntPtr)0x0D, IntPtr.Zero);
                        PostMessage(target, WM_KEYUP, (IntPtr)0x0D, IntPtr.Zero);
                    }
                    else if (key == "Backspace")
                    {
                        PostMessage(target, WM_KEYDOWN, (IntPtr)0x08, IntPtr.Zero);
                        PostMessage(target, WM_KEYUP, (IntPtr)0x08, IntPtr.Zero);
                    }
                }
                res.StatusCode = 200;
            }
        }
        catch { res.StatusCode = 500; }
        finally { res.Close(); }
    }

    static string GetViewerHtml() => @"<!DOCTYPE html>
<html>
<head>
  <meta charset='utf-8'>
  <title>Hidden Desktop Remote Viewer</title>
  <style>
    body { background: #1e1e1e; color: #fff; font-family: sans-serif; text-align: center; margin: 0; padding: 10px; }
    canvas { border: 1px solid #555; cursor: crosshair; max-width: 100%; }
    .toolbar { margin-bottom: 10px; }
    input, button { padding: 6px 10px; font-size: 14px; }
  </style>
</head>
<body>
  <div class='toolbar'>
    <input type='text' id='txtInput' placeholder='전송할 텍스트 입력...' onkeydown=""if(event.key==='Enter') sendText()"">
    <button onclick='sendText()'>텍스트 전송</button>
    <button onclick=""sendKey('Enter')"">Enter</button>
    <button onclick=""sendKey('Backspace')"">Backspace</button>
  </div>
  <canvas id='screen'></canvas>
  <script>
    const canvas = document.getElementById('screen');
    const ctx = canvas.getContext('2d');
    const img = new Image();

    function refreshFrame() {
      img.onload = () => {
        if (canvas.width !== img.width) { canvas.width = img.width; canvas.height = img.height; }
        ctx.drawImage(img, 0, 0);
        setTimeout(refreshFrame, 100);
      };
      img.onerror = () => setTimeout(refreshFrame, 500);
      img.src = '/frame?t=' + Date.now();
    }
    refreshFrame();

    canvas.addEventListener('mousedown', (e) => {
      const rect = canvas.getBoundingClientRect();
      const scaleX = canvas.width / rect.width;
      const scaleY = canvas.height / rect.height;
      const x = Math.round((e.clientX - rect.left) * scaleX);
      const y = Math.round((e.clientY - rect.top) * scaleY);
      fetch(`/click?x=${x}&y=${y}`);
    });

    function sendText() {
      const input = document.getElementById('txtInput');
      if (!input.value) return;
      fetch(`/type?text=${encodeURIComponent(input.value)}`);
      input.value = '';
    }

    function sendKey(key) {
      fetch(`/type?key=${key}`);
    }
  </script>
</body>
</html>";
}
