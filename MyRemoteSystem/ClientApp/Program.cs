using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using SharedProtocol;

string baseDir = AppContext.BaseDirectory;
string configPath = Path.Combine(baseDir, "server.cfg");

if (!File.Exists(configPath))
{
    try { ConfigHelper.SaveEncryptedConfig(configPath, "127.0.0.1:9000"); } catch { }
}

while (true)
{
    try
    {
        var (serverIp, serverPort) = ConfigHelper.LoadEncryptedConfig(configPath);
        using TcpClient client = new TcpClient();
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        await client.ConnectAsync(serverIp, serverPort);

        var stream = client.GetStream();
        FileStream? curFile = null;

        string regInfo = $"{Environment.MachineName}|{RuntimeInformation.OSDescription}";
        await PacketHelper.SendPacketAsync(stream, PacketType.Register, Encoding.UTF8.GetBytes(regInfo));
        await SendBrowse(stream, "DRIVES");

        while (true)
        {
            var lb = await PacketHelper.ReadExactAsync(stream, 4);
            if (lb == null) break;
            var body = await PacketHelper.ReadExactAsync(stream, BitConverter.ToInt32(lb, 0));
            if (body == null) break;
            var type = (PacketType)body[0];
            var data = body[1..];

            if (type == PacketType.BrowseReq) {
                await SendBrowse(stream, Encoding.UTF8.GetString(data));
            } else if (type == PacketType.ShellReq) {
                string output = await RunShellCommand(Encoding.UTF8.GetString(data));
                await PacketHelper.SendPacketAsync(stream, PacketType.ShellRes, Encoding.UTF8.GetBytes(output));
            } else if (type == PacketType.FileStart) {
                var info = Encoding.UTF8.GetString(data).Split('|');
                curFile = new FileStream(Path.Combine(info[0], Path.GetFileName(info[1])), FileMode.Create, FileAccess.Write);
            } else if (type == PacketType.FileChunk && curFile != null) {
                await curFile.WriteAsync(data, 0, data.Length);
            } else if (type == PacketType.FileEnd) {
                curFile?.Close(); curFile = null;
            } else if (type == PacketType.DownloadReq) {
                string path = Encoding.UTF8.GetString(data);
                if (File.Exists(path)) {
                    var fi = new FileInfo(path);
                    await PacketHelper.SendPacketAsync(stream, PacketType.FileStart, Encoding.UTF8.GetBytes($"|{fi.Name}|{fi.Length}"));
                    byte[] buf = new byte[65536]; using var fs = new FileStream(path, FileMode.Open, FileAccess.Read); int r;
                    while ((r = await fs.ReadAsync(buf, 0, buf.Length)) > 0) await PacketHelper.SendPacketAsync(stream, PacketType.FileChunk, buf[..r]);
                    await PacketHelper.SendPacketAsync(stream, PacketType.FileEnd, Array.Empty<byte>());
                }
            } else if (type == PacketType.DeleteReq) {
                string path = Encoding.UTF8.GetString(data);
                if (File.Exists(path)) File.Delete(path);
                else if (Directory.Exists(path)) Directory.Delete(path, true);
            }
        }
    }
    catch { await Task.Delay(5000); }
}

static async Task SendBrowse(NetworkStream s, string reqPath) {
    var sb = new StringBuilder();
    try {
        if (string.IsNullOrWhiteSpace(reqPath) || reqPath == "DRIVES") {
            sb.AppendLine("DRIVES");
            foreach (var d in DriveInfo.GetDrives()) {
                try { if (d.IsReady) sb.AppendLine($"D|{d.Name.TrimEnd('\\', '/')}|0|"); } catch { }
            }
        } else {
            string path = reqPath.Length == 2 && reqPath[1] == ':' ? reqPath + "\\" : reqPath;
            var di = new DirectoryInfo(path);
            sb.AppendLine(di.FullName.Replace('\\', '/'));
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };

            // 폴더 최신순 정렬 (LastWriteTime 내림차순)
            var dirs = di.GetDirectories("*", opts).OrderByDescending(x => x.LastWriteTime).ToList();
            foreach (var d in dirs)
                sb.AppendLine($"D|{d.Name}|0|{d.LastWriteTime:yyyy-MM-dd HH:mm:ss}");

            // 파일 최신순 정렬 (LastWriteTime 내림차순)
            var files = di.GetFiles("*", opts).OrderByDescending(x => x.LastWriteTime).ToList();
            foreach (var f in files)
                sb.AppendLine($"F|{f.Name}|{f.Length}|{f.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
        }
    } catch (Exception ex) {
        sb.Clear();
        sb.AppendLine(reqPath.Replace('\\', '/'));
        sb.AppendLine($"F|[접근 오류: {ex.Message}]|0|");
    }
    await PacketHelper.SendPacketAsync(s, PacketType.BrowseRes, Encoding.UTF8.GetBytes(sb.ToString()));
}

static async Task<string> RunShellCommand(string cmd) {
    try {
        bool isWin = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var psi = new ProcessStartInfo {
            FileName = isWin ? "cmd.exe" : "/bin/bash",
            Arguments = isWin ? $"/c chcp 65001 > nul && {cmd}" : $"-c \"{cmd.Replace("\"", "\\\"")}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        string stdout = await proc.StandardOutput.ReadToEndAsync();
        string stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        string res = (stdout + stderr).Trim();
        return string.IsNullOrEmpty(res) ? "(출력 없음 - 실행 완료)" : res;
    } catch (Exception ex) {
        return "[실행 오류] " + ex.Message;
    }
}
