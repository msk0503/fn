using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SharedProtocol
{
    public enum PacketType : byte
    {
        Register = 0, BrowseReq = 1, BrowseRes = 2,
        FileStart = 3, FileChunk = 4, FileEnd = 5,
        DownloadReq = 6, DeleteReq = 7, ShellReq = 8, ShellRes = 9
    }

    public static class PacketHelper
    {
        private static readonly byte[] SharedKey = SHA256.HashData(Encoding.UTF8.GetBytes("MySecret_RemoteSystem_Key_2026!"));

        public static async Task SendPacketAsync(NetworkStream stream, PacketType type, byte[] payload, SemaphoreSlim? sendLock = null)
        {
            if (sendLock != null) await sendLock.WaitAsync();
            try
            {
                byte[] plain = new byte[1 + payload.Length];
                plain[0] = (byte)type;
                if (payload.Length > 0) Buffer.BlockCopy(payload, 0, plain, 1, payload.Length);

                byte[] encrypted = EncryptBytes(plain);
                byte[] lenHeader = BitConverter.GetBytes(encrypted.Length);

                await stream.WriteAsync(lenHeader, 0, 4);
                await stream.WriteAsync(encrypted, 0, encrypted.Length);
                await stream.FlushAsync();
            }
            finally
            {
                sendLock?.Release();
            }
        }

        public static async Task<byte[]?> ReadExactAsync(NetworkStream stream, int size)
        {
            if (size <= 0 || size > 10 * 1024 * 1024) return null;
            byte[] buf = new byte[size];
            int total = 0;
            while (total < size)
            {
                int r = await stream.ReadAsync(buf, total, size - total);
                if (r == 0) return null;
                total += r;
            }
            try { return size == 4 ? buf : DecryptBytes(buf); }
            catch { return null; }
        }

        private static byte[] EncryptBytes(byte[] data)
        {
            using Aes aes = Aes.Create();
            aes.Key = SharedKey;
            aes.GenerateIV();
            using MemoryStream ms = new MemoryStream();
            ms.Write(aes.IV, 0, aes.IV.Length);
            using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
            {
                cs.Write(data, 0, data.Length);
                cs.FlushFinalBlock();
            }
            return ms.ToArray();
        }

        private static byte[] DecryptBytes(byte[] encryptedData)
        {
            using Aes aes = Aes.Create();
            aes.Key = SharedKey;
            byte[] iv = new byte[16];
            Buffer.BlockCopy(encryptedData, 0, iv, 0, 16);
            aes.IV = iv;
            using MemoryStream ms = new MemoryStream();
            using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
            {
                cs.Write(encryptedData, 16, encryptedData.Length - 16);
                cs.FlushFinalBlock();
            }
            return ms.ToArray();
        }
    }

    public static class ConfigHelper
    {
        private static readonly byte[] ConfigKey = SHA256.HashData(Encoding.UTF8.GetBytes("Config_File_Secret_Key_2026!"));

        public static void SaveEncryptedConfig(string filePath, string serverAddress)
        {
            using Aes aes = Aes.Create();
            aes.Key = ConfigKey;
            aes.GenerateIV();
            using FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
            fs.Write(aes.IV, 0, aes.IV.Length);
            using CryptoStream cs = new CryptoStream(fs, aes.CreateEncryptor(), CryptoStreamMode.Write);
            byte[] plain = Encoding.UTF8.GetBytes(serverAddress.Trim());
            cs.Write(plain, 0, plain.Length);
            cs.FlushFinalBlock();
        }

        public static (string Host, int Port) LoadEncryptedConfig(string filePath)
        {
            byte[] allBytes = File.ReadAllBytes(filePath);
            using Aes aes = Aes.Create();
            aes.Key = ConfigKey;
            byte[] iv = new byte[16];
            Buffer.BlockCopy(allBytes, 0, iv, 0, 16);
            aes.IV = iv;
            using MemoryStream ms = new MemoryStream();
            using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
            {
                cs.Write(allBytes, 16, allBytes.Length - 16);
                cs.FlushFinalBlock();
            }
            string decrypted = Encoding.UTF8.GetString(ms.ToArray()).Trim();
            string[] parts = decrypted.Split(':');
            return (parts[0], parts.Length > 1 && int.TryParse(parts[1], out int p) ? p : 9000);
        }
    }
}
