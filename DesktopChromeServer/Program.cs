using System;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace DesktopChromeServer
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ServerForm());
        }
    }
}
