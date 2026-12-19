using System;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DesktopChromeAgent
{
    internal static class Program
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        private static string ServerIp = "127.0.0.1";
        private static int ServerPort = 9000;

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            LoadServerConfig();

            using (Mutex mutex = new Mutex(true, "Global\\DesktopChromeAgent_SingleInstance", out bool createdNew))
            {
                if (!createdNew) return;
                Thread workerThread = new Thread(RunAgentLoop) { IsBackground = false };
                workerThread.Start();
                workerThread.Join();
            }
        }

        private static void LoadServerConfig()
        {
            string localCfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "agent_config.dat");
            string appDataCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopChromeAgent", "agent_config.dat");
            string target = File.Exists(localCfg) ? localCfg : (File.Exists(appDataCfg) ? appDataCfg : null);
            if (target == null) return;

            try
            {
                string[] parts = PacketCrypto.DecryptConfigFromFile(target).Trim().Split(':');
                if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0])) ServerIp = parts[0].Trim();
                if (parts.Length >= 2 && int.TryParse(parts[1].Trim(), out int port)) ServerPort = port;
            }
            catch { }
        }

        private static void RunAgentLoop()
        {
            bool userAlertPending = false;
            using (var engine = new VirtualChromeEngine())
            {
                string alertBrowser = "CHROME"; engine.OnUserBrowserAlert += (bType) => { alertBrowser = bType; userAlertPending = true; };
                while (true)
                {
                    try
                    {
                        using (TcpClient client = new TcpClient())
                        {
                            client.Connect(ServerIp, ServerPort);
                            using (NetworkStream ns = client.GetStream())
                            {
                                PacketCrypto.SendEncryptedString(ns, $"HELLO|READY|{Environment.MachineName}");
                                while (true)
                                {
                                    byte[] raw = PacketCrypto.ReceiveDecrypted(ns);
                                    if (raw == null) break;
                                    string[] parts = Encoding.UTF8.GetString(raw).Split('|');
                                    string cmd = parts[0].ToUpperInvariant();

                                    switch (cmd)
                                    {
                                        case "PING":
                                            string alertTag = userAlertPending ? $"|USER_ALERT_{alertBrowser}" : ""; userAlertPending = false; string stateStr = engine.IsUserUsingBrowser ? "PONG|USER_BUSY" : (engine.IsActive ? "PONG|CHROME_ACTIVE" : "PONG|CHROME_IDLE"); PacketCrypto.SendEncryptedString(ns, stateStr + alertTag);
                                            break;
                                        case "LAUNCH":
                                            string url = parts.Length > 1 ? parts[1] : "https://google.com"; string bType = parts.Length > 2 ? parts[2] : "CHROME"; bool ok = engine.LaunchInVirtualDesktop(url, bType);
                                            PacketCrypto.SendEncryptedString(ns, ok ? "OK|LAUNCHED" : "ERR|USER_CHROME_RUNNING_OR_FAILED");
                                            break;
                                        case "CAPTURE":
                                            byte[] jpg = engine.CaptureJpeg(75L);
                                            if (jpg != null && jpg.Length > 0)
                                            {
                                                byte[] buf = new byte[4 + jpg.Length];
                                                Encoding.ASCII.GetBytes("IMG|").CopyTo(buf, 0);
                                                jpg.CopyTo(buf, 4);
                                                PacketCrypto.SendEncrypted(ns, buf);
                                            }
                                            else PacketCrypto.SendEncryptedString(ns, "ERR|NOT_ACTIVE");
                                            break;
                                        case "CLICK":
                                            if (parts.Length >= 3 && int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int y))
                                            { engine.SendClick(x, y); PacketCrypto.SendEncryptedString(ns, "OK|CLICK"); }
                                            break;
                                        case "DRAG":
                                            if (parts.Length >= 5 && int.TryParse(parts[1], out int x1) && int.TryParse(parts[2], out int y1) && int.TryParse(parts[3], out int x2) && int.TryParse(parts[4], out int y2))
                                            { engine.SendDrag(x1, y1, x2, y2); PacketCrypto.SendEncryptedString(ns, "OK|DRAG"); }
                                            break;
                                        case "WHEEL":
                                            if (parts.Length >= 2 && int.TryParse(parts[1], out int d))
                                            { engine.SendWheel(d, 640, 400); PacketCrypto.SendEncryptedString(ns, "OK|WHEEL"); }
                                            break;
                                        case "TEXT":
                                            if (parts.Length >= 2) { engine.SendText(parts[1]); PacketCrypto.SendEncryptedString(ns, "OK|TEXT"); }
                                            break;
                                        case "PASTE":
                                            if (parts.Length >= 2) { engine.SendPasteText(parts[1]); PacketCrypto.SendEncryptedString(ns, "OK|PASTE"); }
                                            break;
                                        case "KEY":
                                            if (parts.Length >= 2 && int.TryParse(parts[1], out int vk)) { engine.SendKey(vk); PacketCrypto.SendEncryptedString(ns, "OK|KEY"); }
                                            break;
                                        case "COPY":
                                            PacketCrypto.SendEncryptedString(ns, $"CLIP|{Convert.ToBase64String(Encoding.UTF8.GetBytes(engine.CopySelectedText() ?? ""))}");
                                            break;
                                        case "COPYALL":
                                            PacketCrypto.SendEncryptedString(ns, $"CLIPALL|{Convert.ToBase64String(Encoding.UTF8.GetBytes(engine.CopyAllPageText() ?? ""))}");
                                            break;
                                        case "CLOSE":
                                            engine.StopAndDeleteHistory();
                                            PacketCrypto.SendEncryptedString(ns, "OK|CLOSED_AND_CLEANED");
                                            break;
                                        case "DISCONNECT":
                                        case "EXIT":
                                            PacketCrypto.SendEncryptedString(ns, "OK|AGENT_TERMINATED");
                                            engine.StopAndDeleteHistory();
                                            try { client.Close(); } catch { }
                                            Environment.Exit(0);
                                            break;
                                    }
                                }
                            }
                        }
                    }
                    catch { Thread.Sleep(4000); }
                }
            }
        }
    }
}
