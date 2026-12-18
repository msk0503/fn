using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;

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
            if (args.Length >= 1 && !string.IsNullOrWhiteSpace(args[0])) ServerIp = args[0].Trim();
            if (args.Length >= 2 && int.TryParse(args[1], out int parsedPort)) ServerPort = parsedPort;

            using (Mutex mutex = new Mutex(true, "Global\\DesktopChromeAgent_SingleInstance", out bool createdNew))
            {
                if (!createdNew) return;
                Thread workerThread = new Thread(RunAgentLoop) { IsBackground = false };
                workerThread.Start();
                workerThread.Join();
            }
        }

        private static void RunAgentLoop()
        {
            using (var engine = new VirtualChromeEngine())
            {
                while (true)
                {
                    try
                    {
                        using (TcpClient client = new TcpClient())
                        {
                            client.Connect(ServerIp, ServerPort);
                            using (NetworkStream ns = client.GetStream())
                            using (StreamReader reader = new StreamReader(ns, Encoding.UTF8))
                            using (BinaryWriter writer = new BinaryWriter(ns, Encoding.UTF8))
                            {
                                SendLine(writer, $"HELLO|READY|{Environment.MachineName}");

                                string line;
                                while ((line = reader.ReadLine()) != null)
                                {
                                    if (string.IsNullOrWhiteSpace(line)) continue;
                                    string[] parts = line.Split('|');
                                    string cmd = parts[0].ToUpperInvariant();

                                    switch (cmd)
                                    {
                                        case "PING":
                                            SendLine(writer, engine.IsActive ? "PONG|CHROME_ACTIVE" : "PONG|CHROME_IDLE");
                                            break;

                                        case "LAUNCH":
                                            string url = parts.Length > 1 ? parts[1] : "https://google.com";
                                            bool launched = engine.LaunchInVirtualDesktop(url);
                                            SendLine(writer, launched ? "OK|LAUNCHED" : "ERR|USER_CHROME_RUNNING_OR_FAILED");
                                            break;

                                        case "CAPTURE":
                                            byte[] jpeg = engine.CaptureJpeg(75L);
                                            if (jpeg != null && jpeg.Length > 0)
                                            {
                                                byte[] header = Encoding.UTF8.GetBytes($"IMG|{jpeg.Length}\n");
                                                writer.Write(header);
                                                writer.Write(jpeg);
                                                writer.Flush();
                                            }
                                            else SendLine(writer, "ERR|NOT_ACTIVE");
                                            break;

                                        case "CLICK":
                                            if (parts.Length >= 3 && int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int y))
                                            {
                                                engine.SendClick(x, y);
                                                SendLine(writer, "OK|CLICK");
                                            }
                                            break;

                                        case "TEXT":
                                            if (parts.Length >= 2)
                                            {
                                                engine.SendText(parts[1]);
                                                SendLine(writer, "OK|TEXT");
                                            }
                                            break;

                                        case "DRAG":
                                            if (parts.Length >= 5 && int.TryParse(parts[1], out int x1) && int.TryParse(parts[2], out int y1) && int.TryParse(parts[3], out int x2) && int.TryParse(parts[4], out int y2))
                                            { engine.SendDrag(x1, y1, x2, y2); SendLine(writer, "OK|DRAG"); }
                                            break;

                                        case "COPY":
                                            string copied = engine.CopySelectedText();
                                            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(copied ?? ""));
                                            SendLine(writer, $"CLIP|{b64}");
                                            break;

                                        case "PASTE":
                                            if (parts.Length >= 2) { engine.SendPasteText(parts[1]); SendLine(writer, "OK|PASTE"); }
                                            break;

                                        case "WHEEL":
                                            if (parts.Length >= 2 && int.TryParse(parts[1], out int delta))
                                            {
                                                int wx = parts.Length >= 3 && int.TryParse(parts[2], out int px) ? px : 640;
                                                int wy = parts.Length >= 4 && int.TryParse(parts[3], out int py) ? py : 400;
                                                engine.SendWheel(delta, wx, wy);
                                                SendLine(writer, "OK|WHEEL");
                                            }
                                            break;

                                        case "KEY":
                                            if (parts.Length >= 2 && int.TryParse(parts[1], out int vk))
                                            {
                                                engine.SendKey(vk);
                                                SendLine(writer, "OK|KEY");
                                            }
                                            break;

                                        case "CLOSE":
                                            engine.StopAndDeleteHistory();
                                            SendLine(writer, "OK|CLOSED_AND_CLEANED");
                                            break;

                                        case "DISCONNECT":
                                        case "EXIT":
                                            SendLine(writer, "OK|AGENT_TERMINATED");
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

        private static void SendLine(BinaryWriter writer, string message)
        {
            byte[] data = Encoding.UTF8.GetBytes(message + "\n");
            writer.Write(data);
            writer.Flush();
        }
    }
}
