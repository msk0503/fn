using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DesktopChromeServer
{
    public static class PacketCrypto
    {
        // 32바이트(256비트) 사전 공유 암호화 키
        private static readonly byte[] Key = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes("DesktopChrome_SecretKey_2026!@#"));

        public static void SendEncrypted(NetworkStream ns, byte[] plainData)
        {
            using (Aes aes = Aes.Create())
            {
                aes.Key = Key;
                aes.GenerateIV();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                using (MemoryStream ms = new MemoryStream())
                {
                    ms.Write(aes.IV, 0, aes.IV.Length); // 16바이트 IV 선두 배치
                    using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                    {
                        cs.Write(plainData, 0, plainData.Length);
                        cs.FlushFinalBlock();
                    }
                    byte[] encrypted = ms.ToArray();
                    byte[] lenPrefix = BitConverter.GetBytes(encrypted.Length);
                    ns.Write(lenPrefix, 0, 4);
                    ns.Write(encrypted, 0, encrypted.Length);
                    ns.Flush();
                }
            }
        }

        public static void SendEncryptedString(NetworkStream ns, string text)
        {
            SendEncrypted(ns, Encoding.UTF8.GetBytes(text));
        }

        public static byte[] ReceiveDecrypted(NetworkStream ns)
        {
            byte[] lenBuf = ReadExact(ns, 4);
            if (lenBuf == null) return null;

            int packetLen = BitConverter.ToInt32(lenBuf, 0);
            if (packetLen <= 16 || packetLen > 20 * 1024 * 1024) return null;

            byte[] encrypted = ReadExact(ns, packetLen);
            if (encrypted == null) return null;

            using (Aes aes = Aes.Create())
            {
                aes.Key = Key;
                byte[] iv = new byte[16];
                Array.Copy(encrypted, 0, iv, 0, 16);
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                using (MemoryStream ms = new MemoryStream())
                using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(encrypted, 16, encrypted.Length - 16);
                    cs.FlushFinalBlock();
                    return ms.ToArray();
                }
            }
        }

        public static void EncryptConfigToFile(string filePath, string plainConfig)
        {
            byte[] plainBytes = Encoding.UTF8.GetBytes(plainConfig);
            byte[] cfgKey = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes("CfgVault_MasterKey_2026_Secure!"));
            using (Aes aes = Aes.Create())
            {
                aes.Key = cfgKey;
                aes.GenerateIV();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                byte[] cipher;
                using (MemoryStream ms = new MemoryStream())
                using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plainBytes, 0, plainBytes.Length);
                    cs.FlushFinalBlock();
                    cipher = ms.ToArray();
                }
                byte[] payload = new byte[16 + cipher.Length];
                Array.Copy(aes.IV, 0, payload, 0, 16);
                Array.Copy(cipher, 0, payload, 16, cipher.Length);
                using (var hmac = new HMACSHA256(cfgKey))
                {
                    byte[] tag = hmac.ComputeHash(payload);
                    byte[] finalBlob = new byte[tag.Length + payload.Length];
                    Array.Copy(tag, 0, finalBlob, 0, 32);
                    Array.Copy(payload, 0, finalBlob, 32, payload.Length);
                    File.WriteAllBytes(filePath, finalBlob);
                }
            }
        }

        public static string DecryptConfigFromFile(string filePath)
        {
            byte[] blob = File.ReadAllBytes(filePath);
            if (blob.Length <= 48) throw new InvalidDataException();
            byte[] cfgKey = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes("CfgVault_MasterKey_2026_Secure!"));
            byte[] tag = new byte[32];
            byte[] payload = new byte[blob.Length - 32];
            Array.Copy(blob, 0, tag, 0, 32);
            Array.Copy(blob, 32, payload, 0, payload.Length);
            using (var hmac = new HMACSHA256(cfgKey))
            {
                byte[] expected = hmac.ComputeHash(payload);
                for (int i = 0; i < 32; i++) if (tag[i] != expected[i]) throw new CryptographicException("Tampered");
            }
            using (Aes aes = Aes.Create())
            {
                aes.Key = cfgKey;
                byte[] iv = new byte[16];
                Array.Copy(payload, 0, iv, 0, 16);
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (MemoryStream ms = new MemoryStream())
                using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(payload, 16, payload.Length - 16);
                    cs.FlushFinalBlock();
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
        }

        private static byte[] ReadExact(NetworkStream ns, int size)
        {
            byte[] buf = new byte[size];
            int total = 0;
            while (total < size)
            {
                int read = ns.Read(buf, total, size - total);
                if (read <= 0) return null;
                total += read;
            }
            return buf;
        }
    }
}
