using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace DesktopChromeAgent
{
    internal static class Program
    {
        // 기본 접속 서버 설정 (실행 인자로 IP와 Port를 넘기면 덮어씀: DesktopChromeAgent.exe 192.168.1.10 9000)
        private static string ServerIp = "127.0.0.1";
        private static int ServerPort = 9000;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 1 && !string.IsNullOrWhiteSpace(args[0]))
                ServerIp = args[0].Trim();
            if (args.Length >= 2 && int.TryParse(args[1], out int parsedPort))
                ServerPort = parsedPort;

            // 중복 실행 방지 (단일 에이전트 인스턴스 유지)
            using (Mutex mutex = new Mutex(true, "Global\\DesktopChromeAgent_SingleInstance", out bool createdNew))
            {
                if (!createdNew) return;

                // UI 스레드 제약을 피하기 위해 전용 백그라운드 스레드에서 엔진 및 통신 루프 구동
                Thread workerThread = new Thread(RunAgentLoop)
                {
                    IsBackground = false
                };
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
                                        case "LAUNCH":
                                            string url = parts.Length > 1 ? parts[1] : "https://google.com";
                                            bool launched = engine.LaunchInVirtualDesktop(url);
                                            SendLine(writer, launched ? "OK|LAUNCHED" : "ERR|BUSY_OR_FAILED");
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
                                            else
                                            {
                                                SendLine(writer, "ERR|NOT_ACTIVE");
                                            }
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

                                        case "PING":
                                            SendLine(writer, engine.IsActive ? "PONG|ACTIVE" : "PONG|IDLE");
                                            break;

                                        case "DISCONNECT":
                                            engine.StopAndDeleteHistory();
                                            SendLine(writer, "OK|DISCONNECTED");
                                            client.Close();
                                            break;

                                        case "EXIT":
                                            engine.StopAndDeleteHistory();
                                            SendLine(writer, "OK|AGENT_EXIT");
                                            Environment.Exit(0);
                                            break;
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                        // 서버 미응답 또는 연결 단절 시 5초 후 재시도
                        Thread.Sleep(5000);
                    }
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
