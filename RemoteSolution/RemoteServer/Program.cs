using System;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RemoteServer
{
    class Program
    {
        static WebSocket _agentSocket;
        static WebSocket _viewerSocket;

        static void Main(string[] args)
        {
            HttpListener listener = new HttpListener();
            listener.Prefixes.Add("http://+:8080/");
            listener.Start();
            Console.WriteLine("중앙 중계 서버 시작됨 (포트 8080)...");

            while (true)
            {
                var ctx = listener.GetContext();
                Task.Run(() => HandleContext(ctx));
            }
        }

        static async Task HandleContext(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;

            if (ctx.Request.IsWebSocketRequest)
            {
                var wsCtx = await ctx.AcceptWebSocketAsync(null);
                var ws = wsCtx.WebSocket;

                if (path == "/ws/agent")
                {
                    Console.WriteLine("[+] 클라이언트(Agent) 연결됨");
                    _agentSocket = ws;
                    await RelayLoop(ws, () => _viewerSocket);
                    Console.WriteLine("[-] 클라이언트(Agent) 연결 종료");
                }
                else if (path == "/ws/viewer")
                {
                    Console.WriteLine("[+] 관리자 뷰어 연결됨");
                    _viewerSocket = ws;
                    await RelayLoop(ws, () => _agentSocket);
                    Console.WriteLine("[-] 관리자 뷰어 연결 종료");
                }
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

        static async Task RelayLoop(WebSocket source, Func<WebSocket> targetSelector)
        {
            byte[] buffer = new byte[1024 * 512]; // 512KB 버퍼
            try
            {
                while (source.State == WebSocketState.Open)
                {
                    var result = await source.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    var target = targetSelector();
                    if (target != null && target.State == WebSocketState.Open)
                    {
                        await target.SendAsync(
                            new ArraySegment<byte>(buffer, 0, result.Count),
                            result.MessageType,
                            result.EndOfMessage,
                            CancellationToken.None);
                    }
                }
            }
            catch { }
        }

        static string GetViewerHtml()
        {
            return @"<!DOCTYPE html>
<html>
<head>
  <meta charset='utf-8'>
  <title>Central Remote Viewer</title>
  <style>
    body { background: #1e1e1e; color: #fff; font-family: sans-serif; text-align: center; margin: 0; padding: 10px; }
    canvas { border: 1px solid #555; cursor: crosshair; max-width: 100%; }
    .toolbar { margin-bottom: 10px; }
    input, button { padding: 6px 10px; font-size: 14px; }
  </style>
</head>
<body>
  <div class='toolbar'>
    <input type='text' id='txtInput' placeholder='전송할 텍스트...' onkeydown=""if(event.key==='Enter') sendText()"">
    <button onclick='sendText()'>전송</button>
    <button onclick=""sendCmd('KEY|13')"">Enter</button>
    <button onclick=""sendCmd('KEY|8')"">Backspace</button>
  </div>
  <canvas id='screen'></canvas>
  <script>
    const canvas = document.getElementById('screen');
    const ctx = canvas.getContext('2d');
    const ws = new WebSocket(`ws://${location.host}/ws/viewer`);
    ws.binaryType = 'blob';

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

    canvas.addEventListener('mousedown', (e) => {
      const rect = canvas.getBoundingClientRect();
      const x = Math.round((e.clientX - rect.left) * (canvas.width / rect.width));
      const y = Math.round((e.clientY - rect.top) * (canvas.height / rect.height));
      ws.send(`CLICK|${x}|${y}`);
    });

    function sendText() {
      const input = document.getElementById('txtInput');
      if (!input.value) return;
      ws.send(`TEXT|${input.value}`);
      input.value = '';
    }

    function sendCmd(cmd) { ws.send(cmd); }
  </script>
</body>
</html>";
        }
    }
}
