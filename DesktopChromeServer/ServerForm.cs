using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DesktopChromeServer
{
    public class ServerForm : Form
    {
        private TextBox txtPort, txtUrl, txtSendText;
        private Button btnStartServer, btnLaunch, btnCloseClean, btnDisconnect, btnSendText, btnEnter, btnBackspace;
        private CheckBox chkAutoStream;
        private Label lblStatus;
        private PictureBox picScreen;

        private TcpListener _listener;
        private TcpClient _connectedClient;
        private NetworkStream _stream;
        private readonly object _netLock = new object();
        private bool _isServerRunning = false;

        public ServerForm()
        {
            Text = "DesktopChrome 원격 제어 서버";
            Width = 1320;
            Height = 900;
            StartPosition = FormStartPosition.CenterScreen;

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 85, BackColor = Color.FromArgb(240, 242, 245) };

            Label lblP = new Label { Text = "포트:", Left = 12, Top = 14, Width = 38 };
            txtPort = new TextBox { Text = "9000", Left = 52, Top = 10, Width = 55 };
            btnStartServer = new Button { Text = "서버 시작", Left = 115, Top = 9, Width = 85 };
            btnStartServer.Click += BtnStartServer_Click;

            Label lblU = new Label { Text = "URL:", Left = 215, Top = 14, Width = 35 };
            txtUrl = new TextBox { Text = "https://google.com", Left = 252, Top = 10, Width = 280 };
            btnLaunch = new Button { Text = "가상 Chrome 실행", Left = 540, Top = 9, Width = 130, Enabled = false };
            btnLaunch.Click += (s, e) => SendCommandAndReadText($"LAUNCH|{txtUrl.Text.Trim()}");

            btnCloseClean = new Button { Text = "종료 및 History 삭제", Left = 678, Top = 9, Width = 145, Enabled = false };
            btnCloseClean.Click += (s, e) => SendCommandAndReadText("CLOSE");

            chkAutoStream = new CheckBox { Text = "실시간 화면 수신 (0.3초)", Left = 835, Top = 12, Width = 175, Enabled = false };
            lblStatus = new Label { Text = "상태: 대기 중", Left = 1020, Top = 14, Width = 270, ForeColor = Color.DarkBlue };

            Label lblT = new Label { Text = "텍스트 입력:", Left = 12, Top = 50, Width = 75 };
            txtSendText = new TextBox { Left = 90, Top = 46, Width = 300 };
            btnSendText = new Button { Text = "전송", Left = 398, Top = 45, Width = 65, Enabled = false };
            btnSendText.Click += (s, e) => { if (!string.IsNullOrEmpty(txtSendText.Text)) { SendCommandAndReadText($"TEXT|{txtSendText.Text}"); txtSendText.Clear(); } };

            btnEnter = new Button { Text = "Enter 키", Left = 475, Top = 45, Width = 75, Enabled = false };
            btnEnter.Click += (s, e) => SendCommandAndReadText("KEY|13");

            btnBackspace = new Button { Text = "Backspace", Left = 558, Top = 45, Width = 85, Enabled = false };
            btnBackspace.Click += (s, e) => SendCommandAndReadText("KEY|8");

            btnDisconnect = new Button { Text = "클라이언트 연결 해제", Left = 655, Top = 45, Width = 145, Enabled = false, BackColor = Color.MistyRose };
            btnDisconnect.Click += (s, e) =>
            {
                SendCommandAndReadText("DISCONNECT");
                Thread.Sleep(200);
                lock (_netLock) { _connectedClient?.Close(); _stream = null; }
                SetControlsEnabled(false);
                lblStatus.Text = "상태: 클라이언트 연결 해제됨";
            };

            topPanel.Controls.AddRange(new Control[] {
                lblP, txtPort, btnStartServer, lblU, txtUrl, btnLaunch, btnCloseClean, chkAutoStream, lblStatus,
                lblT, txtSendText, btnSendText, btnEnter, btnBackspace, btnDisconnect
            });

            picScreen = new PictureBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Black,
                SizeMode = PictureBoxSizeMode.Normal
            };
            picScreen.MouseClick += PicScreen_MouseClick;

            Controls.Add(picScreen);
            Controls.Add(topPanel);

            FormClosing += (s, e) => { _isServerRunning = false; _listener?.Stop(); _connectedClient?.Close(); };
        }

        private void BtnStartServer_Click(object sender, EventArgs e)
        {
            if (_isServerRunning) return;
            if (!int.TryParse(txtPort.Text, out int port)) return;

            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _isServerRunning = true;
            btnStartServer.Enabled = false;
            lblStatus.Text = $"상태: 포트 {port} 리스닝 중...";

            new Thread(AcceptLoop) { IsBackground = true }.Start();
            new Thread(StreamLoop) { IsBackground = true }.Start();
        }

        private void AcceptLoop()
        {
            while (_isServerRunning)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    lock (_netLock)
                    {
                        _connectedClient?.Close();
                        _connectedClient = client;
                        _stream = client.GetStream();
                        _stream.ReadTimeout = 5000;
                    }

                    string hello = ReadLineFromStream(_stream);
                    Invoke(new Action(() =>
                    {
                        lblStatus.Text = $"연결됨: {hello}";
                        SetControlsEnabled(true);
                    }));
                }
                catch { Thread.Sleep(500); }
            }
        }

        private void StreamLoop()
        {
            while (_isServerRunning)
            {
                if (chkAutoStream.Checked && _connectedClient != null && _connectedClient.Connected)
                {
                    RequestAndRenderFrame();
                }
                Thread.Sleep(300);
            }
        }

        private void RequestAndRenderFrame()
        {
            lock (_netLock)
            {
                if (_stream == null || !_connectedClient.Connected) return;
                try
                {
                    byte[] cmdBytes = Encoding.UTF8.GetBytes("CAPTURE\n");
                    _stream.Write(cmdBytes, 0, cmdBytes.Length);
                    _stream.Flush();

                    string header = ReadLineFromStream(_stream);
                    if (header != null && header.StartsWith("IMG|"))
                    {
                        int len = int.Parse(header.Split('|')[1]);
                        byte[] imgBuf = new byte[len];
                        int totalRead = 0;
                        while (totalRead < len)
                        {
                            int read = _stream.Read(imgBuf, totalRead, len - totalRead);
                            if (read <= 0) throw new EndOfStreamException();
                            totalRead += read;
                        }

                        using (MemoryStream ms = new MemoryStream(imgBuf))
                        {
                            Image frame = Image.FromStream(ms);
                            Invoke(new Action(() =>
                            {
                                var old = picScreen.Image;
                                picScreen.Image = new Bitmap(frame);
                                old?.Dispose();
                            }));
                        }
                    }
                }
                catch
                {
                    Invoke(new Action(() => { lblStatus.Text = "상태: 연결 끊김 (재접속 대기)"; SetControlsEnabled(false); }));
                }
            }
        }

        private void SendCommandAndReadText(string command)
        {
            new Thread(() =>
            {
                lock (_netLock)
                {
                    if (_stream == null || !_connectedClient.Connected) return;
                    try
                    {
                        byte[] data = Encoding.UTF8.GetBytes(command + "\n");
                        _stream.Write(data, 0, data.Length);
                        _stream.Flush();

                        string resp = ReadLineFromStream(_stream);
                        Invoke(new Action(() => lblStatus.Text = $"응답: {resp}"));
                    }
                    catch
                    {
                        Invoke(new Action(() => { lblStatus.Text = "상태: 전송 오류 (연결 끊김)"; SetControlsEnabled(false); }));
                    }
                }
            }) { IsBackground = true }.Start();
        }

        private void PicScreen_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                SendCommandAndReadText($"CLICK|{e.X}|{e.Y}");
            }
        }

        private string ReadLineFromStream(NetworkStream ns)
        {
            MemoryStream ms = new MemoryStream();
            int b;
            while ((b = ns.ReadByte()) != -1)
            {
                if (b == '\n') break;
                if (b != '\r') ms.WriteByte((byte)b);
            }
            if (ms.Length == 0 && b == -1) return null;
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private void SetControlsEnabled(bool enabled)
        {
            btnLaunch.Enabled = enabled;
            btnCloseClean.Enabled = enabled;
            chkAutoStream.Enabled = enabled;
            btnSendText.Enabled = enabled;
            btnEnter.Enabled = enabled;
            btnBackspace.Enabled = enabled;
            btnDisconnect.Enabled = enabled;
            if (!enabled) chkAutoStream.Checked = false;
        }
    }
}
