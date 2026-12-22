using System;
using System.Drawing;
using System.Drawing.Drawing2D;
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
        private TextBox txtPort, txtUrl, txtSendText, txtStatus;
        private Button btnStartServer, btnGenCfg, btnLaunch, btnLaunchEdge, btnCloseClean, btnDisconnectExit, btnSendText, btnEnter, btnBackspace, btnCopySel, btnCopyAllSave, btnPasteKor, btnWUp, btnWDown;
        private CheckBox chkAutoStream;
        private Label lblConnBadge, lblChromeBadge;
        private PictureBox picScreen;

        private TcpListener _listener;
        private TcpClient _connectedClient;
        private NetworkStream _stream;
        private readonly object _netLock = new object();
        private volatile bool _isServerRunning = false;
        private volatile bool _isUserBusy = false;
        private volatile bool _isBusyTransfer = false;
        private string _clientId = "UnknownClient";
        private Point _dragStart = Point.Empty;
        private bool _isDragging = false;
        private Size _origImgSize = new Size(1024, 640);
        private Bitmap _currentFrame;
        private readonly object _imgLock = new object();

        public ServerForm()
        {
            Text = "DesktopChrome 원격 제어 서버 (AES-256 + HMAC 암호화)";
            Width = 1440;
            Height = 900;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            KeyPress += ServerForm_KeyPress;
            KeyDown += ServerForm_KeyDown;

            Panel topPanel = new Panel { Dock = DockStyle.Top, Height = 88, BackColor = Color.FromArgb(240, 242, 245) };

            Label lblP = new Label { Text = "포트:", Left = 10, Top = 14, Width = 35 };
            txtPort = new TextBox { Text = "9000", Left = 46, Top = 10, Width = 46 };
            btnStartServer = new Button { Text = "서버 시작", Left = 96, Top = 9, Width = 70 };
            btnStartServer.Click += BtnStartServer_Click;

            btnGenCfg = new Button { Text = "설정파일생성", Left = 170, Top = 9, Width = 85, BackColor = Color.Lavender };
            btnGenCfg.Click += BtnGenCfg_Click;

            lblConnBadge = new Label { Text = "● 미연결", Left = 262, Top = 12, Width = 82, Font = new Font("맑은 고딕", 9.5f, FontStyle.Bold), ForeColor = Color.Crimson };
            lblChromeBadge = new Label { Text = "[화면: 데스크톱]", Left = 346, Top = 12, Width = 128, Font = new Font("맑은 고딕", 9f, FontStyle.Bold), ForeColor = Color.DimGray };

            Label lblU = new Label { Text = "URL:", Left = 478, Top = 14, Width = 34 };
            txtUrl = new TextBox { Text = "https://google.com", Left = 514, Top = 10, Width = 145 };
            btnLaunch = new Button { Text = "Chrome 실행", Left = 664, Top = 9, Width = 78, Enabled = false };
            btnLaunch.Click += (s, e) => SendCommandAsync($"LAUNCH|{txtUrl.Text.Trim()}|CHROME");

            btnLaunchEdge = new Button { Text = "Edge 실행", Left = 746, Top = 9, Width = 72, Enabled = false, BackColor = Color.LightCyan };
            btnLaunchEdge.Click += (s, e) => SendCommandAsync($"LAUNCH|{txtUrl.Text.Trim()}|EDGE");

            btnCloseClean = new Button { Text = "창 끄기 + 정리", Left = 824, Top = 9, Width = 140, Enabled = false };
            btnCloseClean.Click += (s, e) => SendCommandAsync("CLOSE");

            chkAutoStream = new CheckBox { Text = "실시간 화면", Left = 970, Top = 12, Width = 92, Enabled = false };
            txtStatus = new TextBox { Text = "로그: 서버 대기 중", Dock = DockStyle.Bottom, Height = 26, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.WhiteSmoke, ForeColor = Color.DarkBlue, Font = new Font("맑은 고딕", 9.5f, FontStyle.Bold) };

            Label lblT = new Label { Text = "입력:", Left = 10, Top = 50, Width = 38 };
            txtSendText = new TextBox { Left = 50, Top = 46, Width = 230 };
            btnSendText = new Button { Text = "전송", Left = 285, Top = 45, Width = 50, Enabled = false };
            btnSendText.Click += (s, e) => { if (!string.IsNullOrEmpty(txtSendText.Text)) { SendCommandAsync($"TEXT|{txtSendText.Text}"); txtSendText.Clear(); } };

            btnEnter = new Button { Text = "Enter", Left = 340, Top = 45, Width = 52, Enabled = false };
            btnEnter.Click += (s, e) => SendCommandAsync("KEY|13");

            btnBackspace = new Button { Text = "Back", Left = 396, Top = 45, Width = 50, Enabled = false };
            btnBackspace.Click += (s, e) => SendCommandAsync("KEY|8");

            btnCopySel = new Button { Text = "선택복사", Left = 452, Top = 45, Width = 68, Enabled = false, BackColor = Color.LightYellow };
            btnCopySel.Click += (s, e) => SendCommandAsync("COPY");

            btnCopyAllSave = new Button { Text = "HTML 양식저장", Left = 524, Top = 45, Width = 95, Enabled = false, BackColor = Color.LightGreen };
            btnCopyAllSave.Click += (s, e) => { _isBusyTransfer = true; txtStatus.Text = "로그: 접힌 내용 펼침 및 HTML 수집 중 (잠시 대기)..."; SendCommandAsync("COPYALL"); };

            btnPasteKor = new Button { Text = "한글붙여넣기", Left = 623, Top = 45, Width = 88, Enabled = false, BackColor = Color.AliceBlue };
            btnPasteKor.Click += (s, e) => { if (!string.IsNullOrEmpty(txtSendText.Text)) { SendCommandAsync($"PASTE|{txtSendText.Text}"); txtSendText.Clear(); } };

            btnWUp = new Button { Text = "▲", Left = 716, Top = 45, Width = 28, Enabled = false };
            btnWUp.Click += (s, e) => SendCommandAsync("WHEEL|360");

            btnWDown = new Button { Text = "▼", Left = 747, Top = 45, Width = 28, Enabled = false };
            btnWDown.Click += (s, e) => SendCommandAsync("WHEEL|-360");

            btnDisconnectExit = new Button { Text = "연결 해제 (클라이언트 종료)", Left = 782, Top = 45, Width = 185, Enabled = false, BackColor = Color.MistyRose, Font = new Font("맑은 고딕", 9f, FontStyle.Bold) };
            btnDisconnectExit.Click += BtnDisconnectExit_Click;

            topPanel.Controls.AddRange(new Control[] { lblP, txtPort, btnStartServer, btnGenCfg, lblConnBadge, lblChromeBadge, lblU, txtUrl, btnLaunch, btnLaunchEdge, btnCloseClean, chkAutoStream, lblT, txtSendText, btnSendText, btnEnter, btnBackspace, btnCopySel, btnCopyAllSave, btnPasteKor, btnWUp, btnWDown, btnDisconnectExit });

            picScreen = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.Black };
            picScreen.Paint += PicScreen_Paint;
            picScreen.MouseDown += (s, e) => { ActiveControl = null; if (e.Button == MouseButtons.Left) { _dragStart = e.Location; _isDragging = true; } };
            picScreen.MouseUp += PicScreen_MouseUp;
            picScreen.MouseWheel += (s, e) => { if (!_isUserBusy) SendCommandAsync($"WHEEL|{e.Delta}"); };

            Controls.Add(picScreen);
            Controls.Add(topPanel);
            Controls.Add(txtStatus);
            FormClosing += (s, e) => { _isServerRunning = false; try { _listener?.Stop(); } catch { } lock (_netLock) { try { _connectedClient?.Close(); } catch { } } };
        }

        private void BtnGenCfg_Click(object sender, EventArgs e)
        {
            using (Form dlg = new Form { Text = "암호화 설정파일(agent_config.dat) 생성", Width = 360, Height = 150, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false })
            {
                Label lbl = new Label { Text = "서버 IP:포트 입력:", Left = 15, Top = 18, Width = 120 };
                TextBox txt = new TextBox { Text = $"127.0.0.1:{txtPort.Text.Trim()}", Left = 140, Top = 15, Width = 185 };
                Button btnOk = new Button { Text = "생성 및 저장", Left = 140, Top = 55, Width = 100, DialogResult = DialogResult.OK };
                dlg.Controls.AddRange(new Control[] { lbl, txt, btnOk });
                dlg.AcceptButton = btnOk;
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(txt.Text))
                {
                    string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "agent_config.dat");
                    PacketCrypto.EncryptConfigToFile(outPath, txt.Text.Trim());
                    txtStatus.Text = $"로그: 암호화 설정 생성됨 -> {outPath}";
                }
            }
        }

        private void BtnStartServer_Click(object sender, EventArgs e)
        {
            if (_isServerRunning || !int.TryParse(txtPort.Text, out int port)) return;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _isServerRunning = true;
            btnStartServer.Enabled = false;
            txtStatus.Text = $"로그: 포트 {port} 접속 대기 중...";
            new Thread(AcceptLoop) { IsBackground = true }.Start();
            new Thread(HeartbeatAndStreamLoop) { IsBackground = true }.Start();
        }

        private void BtnDisconnectExit_Click(object sender, EventArgs e)
        {
            btnDisconnectExit.Enabled = false;
            new Thread(() =>
            {
                lock (_netLock) { if (_stream != null && _connectedClient != null && _connectedClient.Connected) { try { PacketCrypto.SendEncryptedString(_stream, "EXIT"); PacketCrypto.ReceiveDecrypted(_stream); } catch { } } }
                SafeUiUpdate(() => DisconnectAndResetUi("클라이언트 완전 종료 및 연결 해제됨"));
            }) { IsBackground = true }.Start();
        }

        private void AcceptLoop()
        {
            while (_isServerRunning)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    lock (_netLock) { try { _connectedClient?.Close(); } catch { } _connectedClient = client; _stream = client.GetStream(); _stream.ReadTimeout = 60000; }
                    byte[] raw = PacketCrypto.ReceiveDecrypted(_stream);
                    string hello = raw != null ? Encoding.UTF8.GetString(raw) : "HELLO|READY|Unknown";
                    string[] hp = hello.Split('|');
                    _clientId = (hp.Length >= 3 && !string.IsNullOrWhiteSpace(hp[2])) ? hp[2].Trim() : "UnknownClient";
                    SafeUiUpdate(() => { lblConnBadge.Text = "● 연결됨"; lblConnBadge.ForeColor = Color.ForestGreen; txtStatus.Text = $"접속 PC: {_clientId} (데스크톱 화면 수신 중)"; SetControlsEnabled(true); chkAutoStream.Checked = true; });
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
                if (hasClient && !_isBusyTransfer)
                {
                    if (chkAutoStream.Checked) { RequestAndRenderFrame(); if (tick % 25 == 0) SendPingCheck(); }
                    else if (tick % 25 == 0) SendPingCheck();
                }
                tick++;
                Thread.Sleep(60);
            }
        }

        private void SendPingCheck()
        {
            lock (_netLock)
            {
                if (_stream == null || _connectedClient == null || !_connectedClient.Connected) return;
                try
                {
                    PacketCrypto.SendEncryptedString(_stream, "PING");
                    byte[] raw = PacketCrypto.ReceiveDecrypted(_stream);
                    if (raw == null) throw new IOException();
                    string pong = Encoding.UTF8.GetString(raw);
                    SafeUiUpdate(() =>
                    {
                        lblConnBadge.Text = "● 연결됨"; lblConnBadge.ForeColor = Color.ForestGreen;
                        if (pong.Contains("USER_BUSY"))
                        {
                            if (!_isUserBusy) { _isUserBusy = true; SetBrowserControlButtons(false); txtStatus.BackColor = Color.Moccasin; txtStatus.Text = "⚠ 알림: 대상 PC 사용자가 브라우저를 직접 이용 중입니다 (원격 제어 일시 중지 · 사용자 화면 표시 중)"; }
                            lblChromeBadge.Text = "[사용자 이용중]"; lblChromeBadge.ForeColor = Color.DarkOrange;
                        }
                        else
                        {
                            if (_isUserBusy) { _isUserBusy = false; SetBrowserControlButtons(true); txtStatus.BackColor = Color.WhiteSmoke; txtStatus.Text = "로그: 사용자 브라우저 이용 종료 감지 → 원격 제어 자동 재개됨"; }
                            lblChromeBadge.Text = pong.Contains("ACTIVE") ? "[브라우저: 실행됨]" : "[화면: 데스크톱]"; lblChromeBadge.ForeColor = pong.Contains("ACTIVE") ? Color.ForestGreen : Color.DimGray;
                        }
                    });
                }
                catch { SafeUiUpdate(() => DisconnectAndResetUi("연결 끊김 (클라이언트 종료됨)")); }
            }
        }

        private void PicScreen_Paint(object sender, PaintEventArgs e)
        {
            lock (_imgLock)
            {
                if (_currentFrame == null || picScreen.Width <= 0 || picScreen.Height <= 0) return;
                float imgRatio = (float)_currentFrame.Width / _currentFrame.Height;
                float boxRatio = (float)picScreen.Width / picScreen.Height;
                int drawW, drawH;
                if (boxRatio > imgRatio) { drawH = picScreen.Height; drawW = (int)(drawH * imgRatio); }
                else { drawW = picScreen.Width; drawH = (int)(drawW / imgRatio); }
                int offX = (picScreen.Width - drawW) / 2;
                int offY = (picScreen.Height - drawH) / 2;
                e.Graphics.InterpolationMode = InterpolationMode.Bilinear;
                e.Graphics.DrawImage(_currentFrame, offX, offY, drawW, drawH);
            }
        }

        private void RequestAndRenderFrame()
        {
            lock (_netLock)
            {
                if (_stream == null || _connectedClient == null || !_connectedClient.Connected) return;
                try
                {
                    PacketCrypto.SendEncryptedString(_stream, "CAPTURE");
                    byte[] raw = PacketCrypto.ReceiveDecrypted(_stream);
                    if (raw == null) throw new IOException();
                    if (raw.Length > 4 && raw[0] == (byte)'I' && raw[1] == (byte)'M' && raw[2] == (byte)'G' && raw[3] == (byte)'|')
                    {
                        using (MemoryStream ms = new MemoryStream(raw, 4, raw.Length - 4))
                        using (Image img = Image.FromStream(ms))
                        {
                            Bitmap bmp = new Bitmap(img);
                            lock (_imgLock)
                            {
                                _currentFrame?.Dispose();
                                _currentFrame = bmp;
                                _origImgSize = new Size(bmp.Width, bmp.Height);
                            }
                            SafeUiUpdate(() => picScreen.Invalidate());
                        }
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
                        PacketCrypto.SendEncryptedString(_stream, command);
                        byte[] raw = PacketCrypto.ReceiveDecrypted(_stream);
                        if (raw == null) throw new IOException();
                        string resp = Encoding.UTF8.GetString(raw);
                        SafeUiUpdate(() => HandleCommandResponse(resp));
                    }
                    catch { SafeUiUpdate(() => DisconnectAndResetUi("연결 끊김 (전송 실패)")); }
                }
            }) { IsBackground = true }.Start();
        }

        private void HandleCommandResponse(string resp)
        {
            if (resp.StartsWith("CLIP|"))
            {
                string txt = Encoding.UTF8.GetString(Convert.FromBase64String(resp.Substring(5)));
                if (!string.IsNullOrEmpty(txt)) Clipboard.SetText(txt);
                txtStatus.Text = string.IsNullOrEmpty(txt) ? "로그: 선택 텍스트 없음" : $"선택복사 완료({txt.Length}자)";
            }
            else if (resp.StartsWith("CLIPALL|"))
            {
                _isBusyTransfer = false;
                string txt = Encoding.UTF8.GetString(Convert.FromBase64String(resp.Substring(8)));
                string saveDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _clientId);
                Directory.CreateDirectory(saveDir);
                string filePath = Path.Combine(saveDir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".html");
                File.WriteAllText(filePath, txt, Encoding.UTF8);
                txtStatus.Text = $"전체저장 완료: {_clientId}\\{Path.GetFileName(filePath)} ({txt.Length}자)";
            }
            else if (resp.Contains("OK|LAUNCHED")) { lblChromeBadge.Text = "[브라우저: 실행됨]"; lblChromeBadge.ForeColor = Color.ForestGreen; txtStatus.Text = "로그: 숨김 브라우저 실행됨"; }
            else if (resp.Contains("OK|CLOSED")) { lblChromeBadge.Text = "[화면: 데스크톱]"; lblChromeBadge.ForeColor = Color.DimGray; txtStatus.Text = "로그: 창 종료 및 기록 정리됨"; }
            else { txtStatus.Text = $"로그: {resp}"; }
        }

        private Point MapToImageCoords(Point pt)
        {
            if (picScreen.Width <= 0 || picScreen.Height <= 0) return Point.Empty;
            float imgRatio = (float)_origImgSize.Width / _origImgSize.Height;
            float boxRatio = (float)picScreen.Width / picScreen.Height;
            int drawW, drawH, offX = 0, offY = 0;

            if (boxRatio > imgRatio)
            {
                drawH = picScreen.Height;
                drawW = (int)(drawH * imgRatio);
                offX = (picScreen.Width - drawW) / 2;
            }
            else
            {
                drawW = picScreen.Width;
                drawH = (int)(drawW / imgRatio);
                offY = (picScreen.Height - drawH) / 2;
            }

            int relX = Math.Max(0, Math.Min(drawW, pt.X - offX));
            int relY = Math.Max(0, Math.Min(drawH, pt.Y - offY));
            return new Point((int)((double)relX * _origImgSize.Width / drawW), (int)((double)relY * _origImgSize.Height / drawH));
        }

        private void PicScreen_MouseUp(object sender, MouseEventArgs e)
        {
            if (!_isDragging || _isUserBusy || e.Button != MouseButtons.Left || _currentFrame == null) return;
            _isDragging = false;
            Point p1 = MapToImageCoords(_dragStart);
            Point p2 = MapToImageCoords(e.Location);
            if (Math.Abs(p2.X - p1.X) > 6 || Math.Abs(p2.Y - p1.Y) > 6) SendCommandAsync($"DRAG|{p1.X}|{p1.Y}|{p2.X}|{p2.Y}");
            else SendCommandAsync($"CLICK|{p2.X}|{p2.Y}");
        }

        private void ServerForm_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (ActiveControl is TextBox || !_isServerRunning || _stream == null || _isUserBusy) return;
            if (!char.IsControl(e.KeyChar) && e.KeyChar != (char)124) { SendCommandAsync($"TEXT|{e.KeyChar}"); e.Handled = true; }
        }

        private void ServerForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (ActiveControl is TextBox || !_isServerRunning || _stream == null || _isUserBusy) return;
            int vk = (int)e.KeyCode;
            if (vk == 8 || vk == 9 || vk == 13 || vk == 27 || (vk >= 37 && vk <= 40) || vk == 46) { SendCommandAsync($"KEY|{vk}"); e.Handled = true; e.SuppressKeyPress = true; }
        }

        private void DisconnectAndResetUi(string reason)
        {
            _isBusyTransfer = false;
            lock (_netLock) { try { _connectedClient?.Close(); } catch { } _connectedClient = null; _stream = null; }
            lblConnBadge.Text = "● 미연결"; lblConnBadge.ForeColor = Color.Crimson;
            lblChromeBadge.Text = "[화면: 미연결]"; lblChromeBadge.ForeColor = Color.DimGray;
            txtStatus.Text = $"로그: {reason}";
            SetControlsEnabled(false);
        }

        private void SetBrowserControlButtons(bool enabled)
        {
            btnLaunch.Enabled = enabled; btnLaunchEdge.Enabled = enabled; btnCloseClean.Enabled = enabled;
            btnSendText.Enabled = enabled; btnEnter.Enabled = enabled; btnBackspace.Enabled = enabled;
            btnCopySel.Enabled = enabled; btnCopyAllSave.Enabled = enabled; btnPasteKor.Enabled = enabled;
            btnWUp.Enabled = enabled; btnWDown.Enabled = enabled;
        }

        private void SetControlsEnabled(bool enabled)
        {
            SetBrowserControlButtons(enabled);
            chkAutoStream.Enabled = enabled; btnDisconnectExit.Enabled = enabled;
            if (!enabled) chkAutoStream.Checked = false;
        }

        private void SafeUiUpdate(Action action) { if (!IsDisposed && IsHandleCreated) { try { if (InvokeRequired) BeginInvoke(action); else action(); } catch { } } }
    }
}
