using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RemoteShared;

namespace RemoteServer
{
    class Program
    {
        static WebSocket _agentSocket;
        static WebSocket _viewerSocket;
        static string _activeSessionKey = "MySecretSessionKey2026";

        static void Main(string[] args)
        {
            if (args.Length == 4 && args[0] == "--gen-config")
            {
                var cfg = new ClientConfig { ServerIp = args[1], ServerPort = int.Parse(args[2]), SessionKey = args[3] };
                File.WriteAllBytes("config.dat", CryptoHelper.EncryptConfig(cfg));
                Console.WriteLine("[완료] 암호화된 config.dat 파일이 생성되었습니다.");
                return;
            }

            if (args.Length >= 1) _activeSessionKey = args[0];

            HttpListener listener = new HttpListener();
            listener.Prefixes.Add("http://+:8080/");
            listener.Start();
            Console.WriteLine($"Full-Desktop 암호화 중계 서버 시작됨 (포트 8080) | 키: {_activeSessionKey}");

            while (true)
            {
                var ctx = listener.GetContext();
                Task.Run(() => HandleContext(ctx));
            }
        }

        static async Task HandleContext(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;
            try
            {
                if (ctx.Request.IsWebSocketRequest)
                {
                    var wsCtx = await ctx.AcceptWebSocketAsync(null);
                    var ws = wsCtx.WebSocket;

                    if (path == "/ws/agent")
                    {
                        Console.WriteLine("[+] 전체 데스크톱 에이전트 연결됨");
                        _agentSocket = ws;
                        await AgentToViewerLoop(ws);
                        Console.WriteLine("[-] 에이전트 연결 종료");
                    }
                    else if (path == "/ws/viewer")
                    {
                        Console.WriteLine("[+] 관리자 뷰어 연결됨");
                        _viewerSocket = ws;
                        await ViewerToAgentLoop(ws);
                        Console.WriteLine("[-] 관리자 뷰어 연결 종료");
                    }
                }
                else if (path == "/download-config")
                {
                    string ip = ctx.Request.QueryString["ip"] ?? "127.0.0.1";
                    int port = int.Parse(ctx.Request.QueryString["port"] ?? "8080");
                    string key = ctx.Request.QueryString["key"] ?? _activeSessionKey;
                    _activeSessionKey = key;

                    byte[] encryptedConfig = CryptoHelper.EncryptConfig(new ClientConfig
                    {
                        ServerIp = ip,
                        ServerPort = port,
                        SessionKey = key
                    });

                    ctx.Response.ContentType = "application/octet-stream";
                    ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"config.dat\"");
                    ctx.Response.OutputStream.Write(encryptedConfig, 0, encryptedConfig.Length);
                    ctx.Response.Close();
                }
                else if (path == "/")
                {
                    byte[] html = Encoding.UTF8.GetBytes(GetViewerHtml());
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.OutputStream.Write(html, 0, html.Length);
                    ctx.Response.Close();
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
            }
            catch { try { ctx.Response.Close(); } catch { } }
        }

        static async Task AgentToViewerLoop(WebSocket agentWs)
        {
            byte[] buffer = new byte[1024 * 1024];
            while (agentWs.State == WebSocketState.Open)
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    WebSocketReceiveResult res;
                    do
                    {
                        res = await agentWs.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (res.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buffer, 0, res.Count);
                    } while (!res.EndOfMessage);

                    try
                    {
                        byte[] decryptedJpeg = CryptoHelper.DecryptPacket(ms.ToArray(), _activeSessionKey);
                        if (_viewerSocket != null && _viewerSocket.State == WebSocketState.Open)
                        {
                            await _viewerSocket.SendAsync(new ArraySegment<byte>(decryptedJpeg), WebSocketMessageType.Binary, true, CancellationToken.None);
                        }
                    }
                    catch { }
                }
            }
        }

        static async Task ViewerToAgentLoop(WebSocket viewerWs)
        {
            byte[] buffer = new byte[4096];
            while (viewerWs.State == WebSocketState.Open)
            {
                var res = await viewerWs.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                if (res.MessageType == WebSocketMessageType.Close) break;

                if (_agentSocket != null && _agentSocket.State == WebSocketState.Open)
                {
                    byte[] plainCmd = new byte[res.Count];
                    Array.Copy(buffer, 0, plainCmd, 0, res.Count);
                    byte[] encryptedCmd = CryptoHelper.EncryptPacket(plainCmd, _activeSessionKey);
                    await _agentSocket.SendAsync(new ArraySegment<byte>(encryptedCmd), WebSocketMessageType.Binary, true, CancellationToken.None);
                }
            }
        }

        static string GetViewerHtml()
        {
            return @"<!DOCTYPE html>
<html>
<head>
  <meta charset='utf-8'>
  <title>Full Virtual Desktop RDP</title>
  <style>
    body { background: #141414; color: #eee; font-family: sans-serif; text-align: center; margin: 0; padding: 8px; }
    .panel { background: #222; padding: 8px; margin-bottom: 8px; border-radius: 5px; display: inline-block; }
    canvas { border: 1px solid #444; cursor: default; max-width: 98vw; max-height: calc(100vh - 65px); width: auto; height: auto; display: block; margin: 0 auto; outline: none; }
    input, button { padding: 5px 8px; font-size: 13px; margin: 2px; }
  </style>
</head>
<body>
  <div class='panel'>
    <strong>[설정 파일 발급]</strong>
    IP: <input type='text' id='cfgIp' value='127.0.0.1' size='12'>
    Port: <input type='text' id='cfgPort' value='8080' size='5'>
    Key: <input type='text' id='cfgKey' value='MySecretSessionKey2026' size='16'>
    <button onclick='downloadConfig()'>config.dat 생성</button>
    |
    <button onclick=""ws.send('KEY|91')"">Win키(시작)</button>
    <button onclick=""ws.send('KEY|13')"">Enter</button>
    <button onclick=""ws.send('KEY|8')"">Backspace</button>
    <button onclick=""ws.send('KEY|27')"">ESC</button>
  </div>
  <canvas id='screen' tabindex='0' oncontextmenu='return false;'></canvas>
  <script>
    const canvas = document.getElementById('screen');
    const ctx = canvas.getContext('2d');
    const ws = new WebSocket(`ws://${location.host}/ws/viewer`);
    ws.binaryType = 'blob';
    let isDragging = false;

    ws.onmessage = (e) => {
      if (e.data instanceof Blob) {
        const url = URL.createObjectURL(e.data);
        const img = new Image();
        img.onload = () => {
          if (canvas.width !== img.width) { canvas.width = img.width; canvas.height = img.height; }
          ctx.drawImage(img, 0, 0);
          URL.revokeObjectURL(url);
        };
        img.src = url;
      }
    };

    function getPos(e) {
      const rect = canvas.getBoundingClientRect();
      return {
        x: Math.round((e.clientX - rect.left) * (canvas.width / rect.width)),
        y: Math.round((e.clientY - rect.top) * (canvas.height / rect.height))
      };
    }

    canvas.addEventListener('mousedown', (e) => {
      canvas.focus();
      isDragging = true;
      const p = getPos(e);
      ws.send(`MDOWN|${e.button}|${p.x}|${p.y}`);
    });

    canvas.addEventListener('mouseup', (e) => {
      isDragging = false;
      const p = getPos(e);
      ws.send(`MUP|${e.button}|${p.x}|${p.y}`);
    });

    canvas.addEventListener('mousemove', (e) => {
      if (!isDragging) return;
      const p = getPos(e);
      ws.send(`MMOVE|1|${p.x}|${p.y}`);
    });

    canvas.addEventListener('wheel', (e) => {
      e.preventDefault();
      const p = getPos(e);
      ws.send(`WHEEL|${e.deltaY}|${p.x}|${p.y}`);
    });

    canvas.addEventListener('keydown', (e) => {
      e.preventDefault();
      if (e.key.length === 1) {
        ws.send(`TEXT|${e.key}`);
      } else {
        ws.send(`KEY|${e.keyCode}`);
      }
    });

    function downloadConfig() {
      const ip = encodeURIComponent(document.getElementById('cfgIp').value);
      const port = encodeURIComponent(document.getElementById('cfgPort').value);
      const key = encodeURIComponent(document.getElementById('cfgKey').value);
      location.href = `/download-config?ip=${ip}&port=${port}&key=${key}`;
    }
  </script>
</body>
</html>";
        }
    }
}
