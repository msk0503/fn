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
        private Button btnStartServer, btnLaunch, btnCloseClean, btnDisconnectExit, btnSendText, btnEnter, btnBackspace;
        private CheckBox chkAutoStream;
        private Label lblConnBadge, lblChromeBadge, lblStatus;
        private PictureBox picScreen;
        private Point _dragStart = Point.Empty;
        private bool _isDragging = false;

        private TcpListener _listener;
        private TcpClient _connectedClient;
        private NetworkStream _stream;
        private readonly object _netLock = new object();
        private volatile bool _isServerRunning = false;

        public ServerForm()
        {
            Text = "DesktopChrome 원격 제어 서버";
            Width = 1380;
            Height = 900;
            StartPosition = FormStartPosition.CenterScreen;

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 88, BackColor = Color.FromArgb(240, 242, 245) };

            Label lblP = new Label { Text = "포트:", Left = 12, Top = 14, Width = 38 };
            txtPort = new TextBox { Text = "9000", Left = 52, Top = 10, Width = 50 };
            btnStartServer = new Button { Text = "서버 시작", Left = 108, Top = 9, Width = 75 };
            btnStartServer.Click += BtnStartServer_Click;

            lblConnBadge = new Label { Text = "● 미연결", Left = 190, Top = 12, Width = 90, Font = new Font("맑은 고딕", 9.5f, FontStyle.Bold), ForeColor = Color.Crimson };
            lblChromeBadge = new Label { Text = "[Chrome: 미실행]", Left = 282, Top = 12, Width = 135, Font = new Font("맑은 고딕", 9f, FontStyle.Bold), ForeColor = Color.DimGray };

            Label lblU = new Label { Text = "URL:", Left = 422, Top = 14, Width = 35 };
            txtUrl = new TextBox { Text = "https://google.com", Left = 458, Top = 10, Width = 210 };
            btnLaunch = new Button { Text = "가상 Chrome 실행", Left = 674, Top = 9, Width = 120, Enabled = false };
            btnLaunch.Click += (s, e) => SendCommandAsync($"LAUNCH|{txtUrl.Text.Trim()}");

            btnCloseClean = new Button { Text = "창 끄기 + History 삭제", Left = 800, Top = 9, Width = 145, Enabled = false };
            btnCloseClean.Click += (s, e) => SendCommandAsync("CLOSE");

            chkAutoStream = new CheckBox { Text = "실시간 화면 수신", Left = 952, Top = 12, Width = 125, Enabled = false };
            lblStatus = new Label { Text = "로그: 서버 대기 중", Left = 1082, Top = 14, Width = 280, ForeColor = Color.DarkBlue };

            Label lblT = new Label { Text = "텍스트 입력:", Left = 12, Top = 50, Width = 75 };
            txtSendText = new TextBox { Left = 90, Top = 46, Width = 300 };
            btnSendText = new Button { Text = "전송", Left = 398, Top = 45, Width = 65, Enabled = false };
            btnSendText.Click += (s, e) => { if (!string.IsNullOrEmpty(txtSendText.Text)) { SendCommandAsync($"TEXT|{txtSendText.Text}"); txtSendText.Clear(); } };

            btnEnter = new Button { Text = "Enter 키", Left = 472, Top = 45, Width = 75, Enabled = false };
            btnEnter.Click += (s, e) => SendCommandAsync("KEY|13");

            btnBackspace = new Button { Text = "Backspace", Left = 554, Top = 45, Width = 85, Enabled = false };
            btnBackspace.Click += (s, e) => SendCommandAsync("KEY|8");

            btnDisconnectExit = new Button { Text = "연결 해제 (클라이언트 완전 종료)", Left = 655, Top = 45, Width = 215, Enabled = false, BackColor = Color.MistyRose, Font = new Font("맑은 고딕", 9f, FontStyle.Bold) };
            btnDisconnectExit.Click += BtnDisconnectExit_Click;

            topPanel.Controls.AddRange(new Control[] { lblP, txtPort, btnStartServer, lblConnBadge, lblChromeBadge, lblU, txtUrl, btnLaunch, btnCloseClean, chkAutoStream, lblStatus, lblT, txtSendText, btnSendText, btnEnter, btnBackspace, btnDisconnectExit });

            KeyPreview = true;
            KeyPress += ServerForm_KeyPress;
            KeyDown += ServerForm_KeyDown;

            picScreen = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.Black, SizeMode = PictureBoxSizeMode.StretchImage };
            picScreen.MouseDown += (s, e) => { ActiveControl = null; if (e.Button == MouseButtons.Left) { _dragStart = e.Location; _isDragging = true; } };
            picScreen.MouseUp += (s, e) => {
                if (!_isDragging || e.Button != MouseButtons.Left || picScreen.Image == null) return;
                _isDragging = false;
                int x1 = (int)((double)_dragStart.X * picScreen.Image.Width / picScreen.Width);
                int y1 = (int)((double)_dragStart.Y * picScreen.Image.Height / picScreen.Height);
                int x2 = (int)((double)e.X * picScreen.Image.Width / picScreen.Width);
                int y2 = (int)((double)e.Y * picScreen.Image.Height / picScreen.Height);
                if (Math.Abs(x2 - x1) > 6 || Math.Abs(y2 - y1) > 6) SendCommandAsync($"DRAG|{x1}|{y1}|{x2}|{y2}");
                else SendCommandAsync($"CLICK|{x2}|{y2}");
            };

            Controls.Add(picScreen);
            Controls.Add(topPanel);

            FormClosing += (s, e) => { _isServerRunning = false; try { _listener?.Stop(); } catch { } lock (_netLock) { try { _connectedClient?.Close(); } catch { } } };
        }

        private void BtnStartServer_Click(object sender, EventArgs e)
        {
            if (_isServerRunning || !int.TryParse(txtPort.Text, out int port)) return;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _isServerRunning = true;
            btnStartServer.Enabled = false;
            lblStatus.Text = $"로그: 포트 {port} 접속 대기 중...";
            new Thread(AcceptLoop) { IsBackground = true }.Start();
            new Thread(HeartbeatAndStreamLoop) { IsBackground = true }.Start();
        }

        private void BtnDisconnectExit_Click(object sender, EventArgs e)
        {
            btnDisconnectExit.Enabled = false;
            lblStatus.Text = "로그: 클라이언트 종료 명령 전송 중...";
            new Thread(() =>
            {
                lock (_netLock)
                {
                    if (_stream != null && _connectedClient != null && _connectedClient.Connected)
                    {
                        try { byte[] data = Encoding.UTF8.GetBytes("EXIT\n"); _stream.Write(data, 0, data.Length); _stream.Flush(); ReadLineFromStream(_stream); } catch { }
                    }
                }
                SafeUiUpdate(() => DisconnectAndResetUi("클라이언트 프로세스 완전 종료 및 연결 해제됨"));
            }) { IsBackground = true }.Start();
        }

        private void AcceptLoop()
        {
            while (_isServerRunning)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    lock (_netLock) { try { _connectedClient?.Close(); } catch { } _connectedClient = client; _stream = client.GetStream(); _stream.ReadTimeout = 4000; }
                    string hello = ReadLineFromStream(_stream);
                    SafeUiUpdate(() => { lblConnBadge.Text = "● 연결됨"; lblConnBadge.ForeColor = Color.ForestGreen; lblChromeBadge.Text = "[Chrome: 대기중]"; lblChromeBadge.ForeColor = Color.DarkOrange; lblStatus.Text = $"로그: 접속됨 ({hello})"; SetControlsEnabled(true); });
                }
                catch { Thread.Sleep(400); }
            }
        }

        private void HeartbeatAndStreamLoop()
        {
            int tick = 0;
            while (_isServerRunning)
            {
                bool hasClient;
                lock (_netLock) { hasClient = (_connectedClient != null && _connectedClient.Connected && _stream != null); }
                if (hasClient) { if (chkAutoStream.Checked) RequestAndRenderFrame(); else if (tick % 5 == 0) SendPingCheck(); }
                tick++;
                Thread.Sleep(300);
            }
        }

        private void SendPingCheck()
        {
            lock (_netLock)
            {
                if (_stream == null || _connectedClient == null || !_connectedClient.Connected) return;
                try
                {
                    byte[] ping = Encoding.UTF8.GetBytes("PING\n"); _stream.Write(ping, 0, ping.Length); _stream.Flush();
                    string pong = ReadLineFromStream(_stream);
                    if (pong == null) throw new IOException();
                    SafeUiUpdate(() => { lblConnBadge.Text = "● 연결됨"; lblConnBadge.ForeColor = Color.ForestGreen; lblChromeBadge.Text = pong.Contains("ACTIVE") ? "[Chrome: 실행됨]" : "[Chrome: 미실행]"; lblChromeBadge.ForeColor = pong.Contains("ACTIVE") ? Color.ForestGreen : Color.DimGray; });
                }
                catch { SafeUiUpdate(() => DisconnectAndResetUi("연결 끊김 (클라이언트 종료됨)")); }
            }
        }

        private void RequestAndRenderFrame()
        {
            lock (_netLock)
            {
                if (_stream == null || _connectedClient == null || !_connectedClient.Connected) return;
                try
                {
                    byte[] cmdBytes = Encoding.UTF8.GetBytes("CAPTURE\n"); _stream.Write(cmdBytes, 0, cmdBytes.Length); _stream.Flush();
                    string header = ReadLineFromStream(_stream);
                    if (header == null) throw new IOException();
                    if (header.StartsWith("IMG|"))
                    {
                        int len = int.Parse(header.Split('|')[1]);
                        byte[] imgBuf = new byte[len];
                        int totalRead = 0;
                        while (totalRead < len) { int read = _stream.Read(imgBuf, totalRead, len - totalRead); if (read <= 0) throw new EndOfStreamException(); totalRead += read; }
                        using (MemoryStream ms = new MemoryStream(imgBuf))
                        {
                            Image frame = Image.FromStream(ms);
                            SafeUiUpdate(() => { lblChromeBadge.Text = "[Chrome: 실행됨]"; lblChromeBadge.ForeColor = Color.ForestGreen; var old = picScreen.Image; picScreen.Image = new Bitmap(frame); old?.Dispose(); });
                        }
                    }
                    else if (header.StartsWith("ERR|NOT_ACTIVE"))
                    {
                        SafeUiUpdate(() => { chkAutoStream.Checked = false; lblChromeBadge.Text = "[Chrome: 종료됨]"; lblChromeBadge.ForeColor = Color.Crimson; lblStatus.Text = "로그: 가상 Chrome 종료됨"; });
                    }
                }
                catch { SafeUiUpdate(() => DisconnectAndResetUi("연결 끊김 (클라이언트 종료됨)")); }
            }
        }

        private void SendCommandAsync(string command)
        {
            new Thread(() =>
            {
                lock (_netLock)
                {
                    if (_stream == null || _connectedClient == null || !_connectedClient.Connected) return;
                    try
                    {
                        byte[] data = Encoding.UTF8.GetBytes(command + "\n"); _stream.Write(data, 0, data.Length); _stream.Flush();
                        string resp = ReadLineFromStream(_stream);
                        if (resp == null) throw new IOException();
                        SafeUiUpdate(() =>
                        {
                            if (resp.Contains("OK|LAUNCHED")) { lblChromeBadge.Text = "[Chrome: 실행됨]"; lblChromeBadge.ForeColor = Color.ForestGreen; lblStatus.Text = "로그: 가상 Chrome 실행됨"; }
                            else if (resp.Contains("ERR|USER_CHROME")) { lblChromeBadge.Text = "[Chrome: 차단됨]"; lblChromeBadge.ForeColor = Color.DarkOrange; lblStatus.Text = "로그: 사용자 Chrome 실행 중이라 보류됨"; }
                            else if (resp.StartsWith("CLIP|"))
                            {
                                string txt = Encoding.UTF8.GetString(Convert.FromBase64String(resp.Substring(5)));
                                if (!string.IsNullOrEmpty(txt)) Clipboard.SetText(txt);
                                lblStatus.Text = string.IsNullOrEmpty(txt) ? "로그: 선택된 텍스트 없음" : $"복사됨({txt.Length}자): {txt.Replace("\r", "").Replace("\n", " ")}";
                            }
                            else if (resp.Contains("OK|CLOSED")) { lblChromeBadge.Text = "[Chrome: 종료됨]"; lblChromeBadge.ForeColor = Color.Crimson; lblStatus.Text = "로그: 창 끄기 및 History 삭제 완료"; }
                            else { lblStatus.Text = $"로그: {resp}"; }
                        });
                    }
                    catch { SafeUiUpdate(() => DisconnectAndResetUi("연결 끊김 (전송 실패)")); }
                }
            }) { IsBackground = true }.Start();
        }

        private void PicScreen_MouseClick(object sender, MouseEventArgs e)
        {
            ActiveControl = null; // 상단 텍스트박스 포커스 해제 (직접 키보드 입력 모드 활성화)
            if (e.Button == MouseButtons.Left && picScreen.Image != null && picScreen.Width > 0 && picScreen.Height > 0)
            {
                int realX = (int)((double)e.X * picScreen.Image.Width / picScreen.Width);
                int realY = (int)((double)e.Y * picScreen.Image.Height / picScreen.Height);
                SendCommandAsync($"CLICK|{realX}|{realY}");
            }
        }

        private void ServerForm_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (ActiveControl is TextBox || !_isServerRunning || _stream == null) return;
            if (!char.IsControl(e.KeyChar) && e.KeyChar != (char)124) // 파이프(|) 구분자 제외
            {
                SendCommandAsync($"TEXT|{e.KeyChar}");
                e.Handled = true;
            }
        }

        private void ServerForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (ActiveControl is TextBox || !_isServerRunning || _stream == null) return;
            int vk = (int)e.KeyCode;
            // Backspace(8), Tab(9), Enter(13), Escape(27), 방향키(37~40), Delete(46)
            if (vk == 8 || vk == 9 || vk == 13 || vk == 27 || (vk >= 37 && vk <= 40) || vk == 46)
            {
                SendCommandAsync($"KEY|{vk}");
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        private string ReadLineFromStream(NetworkStream ns)
        {
            MemoryStream ms = new MemoryStream(); int b;
            while ((b = ns.ReadByte()) != -1) { if (b == '\n') break; if (b != '\r') ms.WriteByte((byte)b); }
            return (ms.Length == 0 && b == -1) ? null : Encoding.UTF8.GetString(ms.ToArray());
        }

        private void DisconnectAndResetUi(string reason)
        {
            lock (_netLock) { try { _connectedClient?.Close(); } catch { } _connectedClient = null; _stream = null; }
            lblConnBadge.Text = "● 미연결"; lblConnBadge.ForeColor = Color.Crimson;
            lblChromeBadge.Text = "[Chrome: 프로세스 종료]"; lblChromeBadge.ForeColor = Color.DimGray;
            lblStatus.Text = $"로그: {reason}";
            SetControlsEnabled(false);
        }

        private void SetControlsEnabled(bool enabled)
        {
            btnLaunch.Enabled = enabled; btnCloseClean.Enabled = enabled; chkAutoStream.Enabled = enabled;
            btnSendText.Enabled = enabled; btnEnter.Enabled = enabled; btnBackspace.Enabled = enabled; btnDisconnectExit.Enabled = enabled;
            if (!enabled) chkAutoStream.Checked = false;
        }

        private void SafeUiUpdate(Action action) { if (!IsDisposed && IsHandleCreated) { try { if (InvokeRequired) BeginInvoke(action); else action(); } catch { } } }
    }
}
