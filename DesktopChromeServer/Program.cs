using System;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace DesktopChromeServer
{
    internal static class Program
    {
        [STAThread]
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ServerForm());
        }
    }
}
