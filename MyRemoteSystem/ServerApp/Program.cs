using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SharedProtocol;

string crashLog = Path.Combine(AppContext.BaseDirectory, "server_crash.log");
string historyLog = Path.Combine(AppContext.BaseDirectory, "connection_history.log");
object logLock = new();

void WriteHistory(string action, ClientSession s) {
    string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{action}] ID={s.Id} | PC={s.PcName} | IP={s.Ip} | OS={s.OsInfo}\n";
    lock (logLock) { try { File.AppendAllText(historyLog, line, Encoding.UTF8); } catch { } }
}

AppDomain.CurrentDomain.UnhandledException += (s, e) => {
    try { File.AppendAllText(crashLog, $"[{DateTime.Now}] {e.ExceptionObject}\n"); } catch { }
};

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

string dlDir = Path.Combine(AppContext.BaseDirectory, "ServerDownloads");
Directory.CreateDirectory(dlDir);

ConcurrentDictionary<string, ClientSession> clients = new();
ConcurrentDictionary<string, TaskCompletionSource<string>> dlWaiters = new();

var listener = new TcpListener(IPAddress.Any, 9000);
listener.Start();

_ = Task.Run(async () => {
    while (true) {
        try {
            var tcp = await listener.AcceptTcpClientAsync();
            string tempId = "CONN_" + Guid.NewGuid().ToString("N")[..4];
            var session = new ClientSession {
                Id = tempId, Tcp = tcp,
                Ip = tcp.Client.RemoteEndPoint?.ToString() ?? "Unknown",
                ConnectedAt = DateTime.Now.ToString("HH:mm:ss")
            };
            _ = HandleClient(session);
        } catch { await Task.Delay(500); }
    }
});

async Task HandleClient(ClientSession session) {
    var s = session.Tcp.GetStream();
    FileStream? fs = null;
    string? savePath = null;
    try {
        while (true) {
            var lb = await PacketHelper.ReadExactAsync(s, 4);
            if (lb == null) break;
            var body = await PacketHelper.ReadExactAsync(s, BitConverter.ToInt32(lb, 0));
            if (body == null) break;
            var type = (PacketType)body[0];
            var data = body[1..];

            if (type == PacketType.Register) {
                var info = Encoding.UTF8.GetString(data).Split('|');
                session.PcName = info[0];
                session.OsInfo = info.Length > 1 ? info[1] : "";
                string desiredId = session.PcName;
                int suffix = 1;
                while (clients.ContainsKey(desiredId)) desiredId = $"{session.PcName}_{++suffix}";
                session.Id = desiredId;
                clients[session.Id] = session;
                WriteHistory("접속", session);
                session.AppendShell($"[SYSTEM] {session.Id} ({session.OsInfo}) 연결 완료\n");
            } else if (type == PacketType.BrowseRes) {
                session.BrowseData = Encoding.UTF8.GetString(data);
                session.BrowseSeq++;
            } else if (type == PacketType.FileStart) {
                var info = Encoding.UTF8.GetString(data).Split('|');
                string clientDir = Path.Combine(dlDir, session.Id);
                Directory.CreateDirectory(clientDir);
                savePath = Path.Combine(clientDir, Path.GetFileName(info[1]));
                fs = new FileStream(savePath, FileMode.Create, FileAccess.Write);
            } else if (type == PacketType.FileChunk && fs != null) {
                await fs.WriteAsync(data, 0, data.Length);
            } else if (type == PacketType.FileEnd) {
                fs?.Close(); fs = null;
                if (savePath != null && dlWaiters.TryRemove(session.Id, out var tcs)) tcs.TrySetResult(savePath);
            } else if (type == PacketType.ShellRes) {
                session.AppendShell(Encoding.UTF8.GetString(data) + "\n");
            }
        }
    } catch { } finally {
        fs?.Close();
        if (clients.TryRemove(session.Id, out _)) WriteHistory("해제", session);
        session.Tcp.Close();
    }
}
app.MapGet("/", () => Results.Content("""
<!DOCTYPE html><html lang="ko"><head><meta charset="utf-8"><title>Remote Command Center</title>
<style>
:root{--bg:#0f1117;--panel:#161b22;--border:#30363d;--accent:#2f81f7;--accent-hover:#58a6ff;--green:#238636;--red:#da3633;--text:#e6edf3;--muted:#8b949e}
*{box-sizing:border-box;margin:0;padding:0}
body{font-family:'Segoe UI',system-ui,sans-serif;background:var(--bg);color:var(--text);height:100vh;display:flex;flex-direction:column;overflow:hidden}
header{background:var(--panel);border-bottom:1px solid var(--border);padding:12px 20px;display:flex;justify-content:space-between;align-items:center}
.brand{display:flex;align-items:center;gap:10px;font-weight:700;font-size:16px}
.badge{background:rgba(47,129,247,0.15);color:var(--accent-hover);padding:3px 8px;border-radius:12px;font-size:12px;border:1px solid rgba(47,129,247,0.4)}
.cfg-box{display:flex;gap:8px;align-items:center}
input[type=text]{background:#0d1117;border:1px solid var(--border);color:var(--text);padding:6px 10px;border-radius:6px;font-size:13px;outline:none}
input[type=text]:focus{border-color:var(--accent)}
button{background:var(--accent);color:#fff;border:none;padding:6px 12px;border-radius:6px;font-size:13px;font-weight:500;cursor:pointer;transition:0.15s}
button:hover{background:var(--accent-hover)}
button.sec{background:#21262d;border:1px solid var(--border);color:var(--text)}
button.sec:hover{background:#30363d}
button.green{background:var(--green)}
button.del{background:transparent;color:#f85149;border:1px solid rgba(248,81,73,0.3);padding:4px 8px;font-size:12px}
button.del:hover{background:var(--red);color:#fff}
.layout{display:flex;flex:1;overflow:hidden}
aside{width:280px;background:var(--panel);border-right:1px solid var(--border);display:flex;flex-direction:column}
.aside-hd{padding:14px 16px;font-size:12px;font-weight:600;color:var(--muted);border-bottom:1px solid var(--border);display:flex;justify-content:space-between}
.client-list{flex:1;overflow-y:auto;padding:10px;display:flex;flex-direction:column;gap:8px}
.c-card{background:#0d1117;border:1px solid var(--border);border-radius:8px;padding:12px;cursor:pointer;transition:0.15s}
.c-card:hover{border-color:var(--muted)}
.c-card.active{border-color:var(--accent);background:rgba(47,129,247,0.08)}
.c-top{display:flex;align-items:center;gap:8px;font-weight:600;font-size:14px;margin-bottom:4px}
.dot{width:8px;height:8px;border-radius:50%;background:#3fb950;box-shadow:0 0 6px #3fb950}
.c-meta{font-size:11px;color:var(--muted);line-height:1.5}
main{flex:1;display:flex;flex-direction:column;padding:14px;overflow:hidden;gap:10px}
.tabs{display:flex;gap:8px;border-bottom:1px solid var(--border);padding-bottom:10px;align-items:center;justify-content:space-between}
.tab-btns{display:flex;gap:8px}
.tab-btn{background:#21262d;border:1px solid var(--border);color:var(--muted);padding:8px 18px;border-radius:8px;font-size:14px;font-weight:600;cursor:pointer}
.tab-btn.active{background:var(--accent);border-color:var(--accent);color:#fff}
.panel{flex:1;background:var(--panel);border:1px solid var(--border);border-radius:10px;display:none;flex-direction:column;overflow:hidden}
.panel.active{display:flex}
.toolbar{padding:10px 14px;background:#0d1117;border-bottom:1px solid var(--border);display:flex;gap:8px;align-items:center}
.upload-bar{padding:8px 14px;background:rgba(47,129,247,0.04);border-bottom:1px solid var(--border);display:flex;justify-content:space-between;align-items:center;font-size:12px}
.table-wrap{flex:1;overflow-y:auto}
table{width:100%;border-collapse:collapse;font-size:13px}
th{position:sticky;top:0;background:var(--panel);color:var(--muted);font-weight:600;text-align:left;padding:10px 14px;border-bottom:1px solid var(--border);font-size:12px}
td{padding:8px 14px;border-bottom:1px solid rgba(48,54,61,0.5)}
tr:hover td{background:rgba(255,255,255,0.02)}
.dir-link{background:none;border:none;color:var(--accent-hover);font-weight:500;padding:0;text-align:left;font-size:13px;cursor:pointer}
.dir-link:hover{text-decoration:underline;background:none}
#shellOut{flex:1;background:#090b10;color:#c9d1d9;padding:16px;overflow-y:auto;font-family:'Cascadia Code','Consolas',monospace;font-size:13px;line-height:1.55;white-space:pre-wrap}
.quick-cmds{padding:8px 14px;background:#0d1117;border-top:1px solid var(--border);display:flex;gap:6px;flex-wrap:wrap;align-items:center}
.chip{background:#21262d;border:1px solid var(--border);color:var(--muted);padding:4px 10px;border-radius:4px;font-size:12px;cursor:pointer}
.chip:hover{color:var(--text);border-color:var(--muted)}
.term-in{padding:12px 14px;background:#0d1117;border-top:1px solid var(--border);display:flex;gap:8px}
</style></head>
<body>
<header>
  <div class="brand">🛡️ REMOTE COMMAND CENTER <span class="badge">AES-256</span></div>
  <div class="cfg-box">
    <button class="sec" onclick="location.href='/api/history'">📜 접속이력 다운로드</button>
    <input type="text" id="cfgAddr" value="127.0.0.1:9000" style="width:170px">
    <button class="green" onclick="dlConfig()">🔑 server.cfg</button>
  </div>
</header>
<div class="layout">
  <aside>
    <div class="aside-hd"><span>접속 클라이언트</span><span id="cnt">0</span></div>
    <div class="client-list" id="clientList"></div>
  </aside>
  <main>
    <div class="tabs">
      <div class="tab-btns">
        <button id="tabBtnFiles" class="tab-btn active" onclick="switchTab('files')">🗂️ 원격 파일 탐색기 (최신순)</button>
        <button id="tabBtnShell" class="tab-btn" onclick="switchTab('shell')">💻 원격 쉘 터미널</button>
      </div>
      <div style="font-size:13px;color:var(--muted)">선택 대상: <b id="curTarget" style="color:var(--accent-hover)">미선택</b></div>
    </div>
    <section id="panelFiles" class="panel active">
      <div class="toolbar">
        <button class="sec" onclick="browse('DRIVES')">💽 드라이브</button>
        <button class="sec" onclick="goParent()">⬆️ 상위</button>
        <input type="text" id="curPath" style="flex:1" readonly>
        <input type="text" id="filterIn" placeholder="🔍 현재 폴더 검색..." style="width:180px" oninput="renderFiles()">
        <button class="sec" onclick="browse(document.getElementById('curPath').value)">🔄 새로고침</button>
      </div>
      <div class="upload-bar">
        <input type="file" id="fIn" style="font-size:12px">
        <button onclick="upFile()">⬆️ 현재 경로에 업로드</button>
      </div>
      <div class="table-wrap">
        <table><thead><tr><th>이름 (최신 수정순)</th><th style="width:160px">수정 일시</th><th style="width:100px">크기</th><th style="width:120px">작업</th></tr></thead><tbody id="fileTb"></tbody></table>
      </div>
    </section>
    <section id="panelShell" class="panel">
      <div id="shellOut">좌측 목록에서 제어할 클라이언트를 선택하세요.</div>
      <div class="quick-cmds">
        <span style="font-size:11px;color:var(--muted)">빠른 명령:</span>
        <span class="chip" onclick="quickCmd('whoami')">whoami</span>
        <span class="chip" onclick="quickCmd('hostname')">hostname</span>
        <span class="chip" onclick="quickCmd('ipconfig')">ipconfig</span>
        <span class="chip" onclick="quickCmd('dir /o-d')">dir (최신순)</span>
        <span class="chip" onclick="quickCmd('tasklist')">tasklist</span>
        <button class="sec" style="margin-left:auto;padding:3px 10px;font-size:11px" onclick="document.getElementById('shellOut').innerText=''">화면 지우기</button>
      </div>
      <div class="term-in">
        <input type="text" id="shIn" placeholder="명령어 입력 후 Enter (↑/↓ 이전 명령)" style="flex:1;font-family:monospace" onkeydown="handleTermKey(event)">
        <button onclick="runShell()">실행</button>
      </div>
    </section>
  </main>
</div>
<script>
let selectedId = "", lastSeq = -1, cachedLines = [], cmdHist = [], histIdx = -1;
function switchTab(name){
  document.getElementById('tabBtnFiles').classList.toggle('active', name === 'files');
  document.getElementById('tabBtnShell').classList.toggle('active', name === 'shell');
  document.getElementById('panelFiles').classList.toggle('active', name === 'files');
  document.getElementById('panelShell').classList.toggle('active', name === 'shell');
  if(name === 'shell') document.getElementById('shIn').focus();
}
function dlConfig(){
  const a = document.getElementById("cfgAddr").value.trim();
  if(a) location.href = "/api/genconfig?addr=" + encodeURIComponent(a);
}
async function refresh(){
  try {
    const list = await (await fetch('/api/clients')).json();
    document.getElementById('cnt').innerText = list.length + ' 대';
    if(!selectedId && list.length > 0) selectClient(list[0].id);
    const box = document.getElementById('clientList');
    box.innerHTML = '';
    if(list.length === 0){
      box.innerHTML = '<div style="color:var(--muted);font-size:12px;text-align:center;margin-top:30px">대기 중인 클라이언트 없음</div>';
      return;
    }
    list.forEach(c => {
      const div = document.createElement('div');
      div.className = 'c-card' + (c.id === selectedId ? ' active' : '');
      div.onclick = () => selectClient(c.id);
      div.innerHTML = `<div class="c-top"><span class="dot"></span><span>${c.id}</span></div><div class="c-meta">💻 ${c.os}<br>🌐 ${c.ip} · 🕒 ${c.connectedAt}</div>`;
      box.appendChild(div);
    });
    if(!selectedId) return;
    const detail = await (await fetch('/api/detail?id=' + encodeURIComponent(selectedId))).json();
    const sh = document.getElementById('shellOut');
    if(sh.innerText !== detail.shell){ sh.innerText = detail.shell; sh.scrollTop = sh.scrollHeight; }
    if(detail.browse && detail.seq !== lastSeq){
      lastSeq = detail.seq;
      cachedLines = detail.browse.replace(/\r/g, '').split('\n');
      document.getElementById('curPath').value = cachedLines[0] || '';
      renderFiles();
    }
  } catch(e) { console.error(e); }
}
function renderFiles(){
  const tb = document.getElementById('fileTb');
  tb.innerHTML = '';
  if(!cachedLines.length) return;
  const curDir = cachedLines[0], kw = document.getElementById('filterIn').value.toLowerCase();
  let dirs = [], files = [];
  for(let i=1; i<cachedLines.length; i++){
    if(!cachedLines[i]) continue;
    const p = cachedLines[i].split('|');
    const item = { type: p[0], name: p[1], size: Number(p[2]||0), mtime: p[3]||'' };
    if(kw && !item.name.toLowerCase().includes(kw)) continue;
    if(item.type === 'D') dirs.push(item); else files.push(item);
  }
  dirs.sort((a, b) => b.mtime.localeCompare(a.mtime));
  files.sort((a, b) => b.mtime.localeCompare(a.mtime));
  [...dirs, ...files].forEach(item => {
    const full = curDir === 'DRIVES' ? item.name + '/' : (curDir.endsWith('/') ? curDir + item.name : curDir + '/' + item.name);
    const tr = document.createElement('tr');
    if(item.type === 'D'){
      const td1 = document.createElement('td'), btn = document.createElement('button');
      btn.className = 'dir-link'; btn.textContent = '📁 ' + item.name; btn.onclick = () => browse(full);
      td1.appendChild(btn);
      const td2 = document.createElement('td'); td2.style.color = 'var(--muted)'; td2.textContent = item.mtime || '-';
      const td3 = document.createElement('td'); td3.style.color = 'var(--muted)'; td3.textContent = '폴더';
      const td4 = document.createElement('td');
      if(curDir !== 'DRIVES'){
        const db = document.createElement('button'); db.className = 'del'; db.textContent = '삭제'; db.onclick = () => delItem(full);
        td4.appendChild(db);
      }
      tr.append(td1, td2, td3, td4);
    } else {
      const td1 = document.createElement('td'); td1.textContent = '📄 ' + item.name;
      const td2 = document.createElement('td'); td2.style.color = 'var(--muted)'; td2.textContent = item.mtime || '-';
      const td3 = document.createElement('td'); td3.style.color = 'var(--muted)'; td3.textContent = formatBytes(item.size);
      const td4 = document.createElement('td');
      const dlb = document.createElement('button'); dlb.className = 'sec'; dlb.style.padding = '4px 8px'; dlb.style.fontSize = '12px'; dlb.textContent = '다운'; dlb.onclick = () => dl(full);
      const delb = document.createElement('button'); delb.className = 'del'; delb.style.marginLeft = '4px'; delb.textContent = '삭제'; delb.onclick = () => delItem(full);
      td4.append(dlb, delb); tr.append(td1, td2, td3, td4);
    }
    tb.appendChild(tr);
  });
  if(tb.children.length === 0) tb.innerHTML = '<tr><td colspan="4" style="text-align:center;color:var(--muted);padding:20px">항목이 없습니다.</td></tr>';
}
function formatBytes(b){ if(b===0) return '0 B'; const k=1024, s=['B','KB','MB','GB','TB'], i=Math.floor(Math.log(b)/Math.log(k)); return parseFloat((b/Math.pow(k,i)).toFixed(1))+' '+s[i]; }
function selectClient(id){ selectedId = id; lastSeq = -1; document.getElementById('curTarget').innerText = id; browse('DRIVES'); }
async function browse(path){ if(selectedId){ document.getElementById('filterIn').value=''; await fetch(`/api/browse?id=${encodeURIComponent(selectedId)}&path=${encodeURIComponent(path)}`,{method:'POST'}); setTimeout(refresh, 200); } }
function goParent(){ let p = document.getElementById('curPath').value.replace(/\\/g,'/'); if(!p||p==='DRIVES'||p==='/') return browse('DRIVES'); if(p.length>1&&p.endsWith('/')) p=p.slice(0,-1); if(p.endsWith(':')) return browse('DRIVES'); const i=p.lastIndexOf('/'); browse(i<=0?'DRIVES':p.substring(0,i)); }
async function upFile(){ const f=document.getElementById('fIn').files[0], dir=document.getElementById('curPath').value; if(!selectedId||!f||!dir||dir==='DRIVES') return alert('업로드할 하위 폴더와 파일을 선택하세요.'); const fd=new FormData(); fd.append('file',f); await fetch(`/api/upload?id=${encodeURIComponent(selectedId)}&dir=${encodeURIComponent(dir)}`,{method:'POST',body:fd}); document.getElementById('fIn').value=''; browse(dir); }
function dl(fullPath){ if(selectedId) location.href=`/api/download?id=${encodeURIComponent(selectedId)}&path=${encodeURIComponent(fullPath)}`; }
async function delItem(fullPath){ const dir=document.getElementById('curPath').value; if(selectedId && confirm(fullPath+' 삭제할까요?')){ await fetch(`/api/delete?id=${encodeURIComponent(selectedId)}&path=${encodeURIComponent(fullPath)}`,{method:'POST'}); setTimeout(()=>browse(dir), 300); } }
function quickCmd(c){ document.getElementById('shIn').value = c; runShell(); }
function handleTermKey(e){ if(e.key==='Enter') runShell(); else if(e.key==='ArrowUp' && cmdHist.length){ histIdx = Math.max(0, histIdx-1); e.target.value = cmdHist[histIdx]; } else if(e.key==='ArrowDown' && cmdHist.length){ histIdx = Math.min(cmdHist.length, histIdx+1); e.target.value = cmdHist[histIdx]||''; } }
async function runShell(){ const inp=document.getElementById('shIn'), cmd=inp.value.trim(); if(!selectedId||!cmd) return; cmdHist.push(cmd); histIdx = cmdHist.length; inp.value=''; await fetch(`/api/shell?id=${encodeURIComponent(selectedId)}&cmd=${encodeURIComponent(cmd)}`,{method:'POST'}); setTimeout(refresh, 300); }
setInterval(refresh, 1000); refresh();
</script></body></html>
""", "text/html"));
app.MapGet("/api/clients", () => Results.Ok(clients.Values.Select(c => new { id = c.Id, os = c.OsInfo, ip = c.Ip, connectedAt = c.ConnectedAt })));
app.MapGet("/api/detail", (string id) => clients.TryGetValue(id, out var c) ? Results.Ok(new { browse = c.BrowseData, seq = c.BrowseSeq, shell = c.ShellLog }) : Results.NotFound());
app.MapPost("/api/browse", async (string id, string path) => { if (clients.TryGetValue(id, out var c)) await PacketHelper.SendPacketAsync(c.Tcp.GetStream(), PacketType.BrowseReq, Encoding.UTF8.GetBytes(path), c.SendLock); return Results.Ok(); });
app.MapPost("/api/shell", async (string id, string cmd) => { if (clients.TryGetValue(id, out var c)) { c.AppendShell($"\n> {cmd}\n"); await PacketHelper.SendPacketAsync(c.Tcp.GetStream(), PacketType.ShellReq, Encoding.UTF8.GetBytes(cmd), c.SendLock); } return Results.Ok(); });
app.MapPost("/api/upload", async (string id, string dir, HttpRequest req) => {
    if (!clients.TryGetValue(id, out var c)) return Results.BadRequest();
    var f = (await req.ReadFormAsync()).Files["file"]; if (f == null) return Results.BadRequest();
    var s = c.Tcp.GetStream();
    await PacketHelper.SendPacketAsync(s, PacketType.FileStart, Encoding.UTF8.GetBytes($"{dir}|{f.FileName}|{f.Length}"), c.SendLock);
    using var fs = f.OpenReadStream(); byte[] buf = new byte[65536]; int r;
    while ((r = await fs.ReadAsync(buf, 0, buf.Length)) > 0) await PacketHelper.SendPacketAsync(s, PacketType.FileChunk, buf[..r], c.SendLock);
    await PacketHelper.SendPacketAsync(s, PacketType.FileEnd, Array.Empty<byte>(), c.SendLock);
    return Results.Ok();
});
app.MapGet("/api/download", async (string id, string path) => {
    if (!clients.TryGetValue(id, out var c)) return Results.NotFound();
    var tcs = new TaskCompletionSource<string>(); dlWaiters[id] = tcs;
    await PacketHelper.SendPacketAsync(c.Tcp.GetStream(), PacketType.DownloadReq, Encoding.UTF8.GetBytes(path), c.SendLock);
    return Results.File(await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30)), "application/octet-stream", Path.GetFileName(path));
});
app.MapPost("/api/delete", async (string id, string path) => { if (clients.TryGetValue(id, out var c)) await PacketHelper.SendPacketAsync(c.Tcp.GetStream(), PacketType.DeleteReq, Encoding.UTF8.GetBytes(path), c.SendLock); return Results.Ok(); });
app.MapGet("/api/genconfig", (string addr) => { string tmp = Path.GetTempFileName(); ConfigHelper.SaveEncryptedConfig(tmp, addr); return Results.File(tmp, "application/octet-stream", "server.cfg"); });
app.MapGet("/api/history", () => File.Exists(historyLog) ? Results.File(historyLog, "text/plain; charset=utf-8", "connection_history.log") : Results.Text("접속 이력이 없습니다."));

app.Run("http://localhost:8080");

class ClientSession {
    public string Id { get; set; } = "";
    public string PcName { get; set; } = "";
    public string OsInfo { get; set; } = "";
    public string Ip { get; set; } = "";
    public string ConnectedAt { get; set; } = "";
    public TcpClient Tcp { get; set; } = null!;
    public SemaphoreSlim SendLock { get; } = new(1, 1);
    public string BrowseData { get; set; } = "";
    public int BrowseSeq { get; set; } = 0;
    public string ShellLog { get; private set; } = "";
    public void AppendShell(string text) { ShellLog += text; if (ShellLog.Length > 15000) ShellLog = ShellLog[^12000..]; }
}
