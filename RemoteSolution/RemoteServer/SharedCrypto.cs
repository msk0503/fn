using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RemoteShared
{
    public class ClientConfig
    {
        public string ServerIp { get; set; }
        public int ServerPort { get; set; }
        public string SessionKey { get; set; }
    }

    public static class CryptoHelper
    {
        // config.dat 파일 자체를 보호하기 위한 내장 고정 키 (배포 전 고유 문자열로 변경 권장)
        private static readonly byte[] ConfigMasterKey = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes("MASTER_CONFIG_KEY_2026_CHANGE_ME"));

        // 1. 설정 객체를 암호화된 config.dat 바이트로 변환 (서버에서 파일 생성용)
        public static byte[] EncryptConfig(ClientConfig cfg)
        {
            string plain = $"{cfg.ServerIp}|{cfg.ServerPort}|{cfg.SessionKey}";
            return EncryptBytes(Encoding.UTF8.GetBytes(plain), ConfigMasterKey);
        }

        // 2. 암호화된 config.dat 파일을 읽어 설정 객체로 복호화 (클라이언트 실행용)
        public static ClientConfig DecryptConfigFile(string filePath)
        {
            byte[] cipherBytes = File.ReadAllBytes(filePath);
            byte[] plainBytes = DecryptBytes(cipherBytes, ConfigMasterKey);
            string[] parts = Encoding.UTF8.GetString(plainBytes).Split('|');
            if (parts.Length != 3) throw new Exception("손상된 설정 파일입니다.");

            return new ClientConfig
            {
                ServerIp = parts[0],
                ServerPort = int.Parse(parts[1]),
                SessionKey = parts[2]
            };
        }

        // 3. 통신 패킷용 AES-256-CBC 암호화 (랜덤 IV 16바이트를 앞에 부착)
        public static byte[] EncryptPacket(byte[] data, string sessionKey)
        {
            byte[] keyBytes = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(sessionKey));
            return EncryptBytes(data, keyBytes);
        }

        // 4. 통신 패킷용 AES-256-CBC 복호화
        public static byte[] DecryptPacket(byte[] packet, string sessionKey)
        {
            byte[] keyBytes = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(sessionKey));
            return DecryptBytes(packet, keyBytes);
        }

        private static byte[] EncryptBytes(byte[] plainBytes, byte[] key)
        {
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Key = key;
                aes.GenerateIV();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                using (MemoryStream ms = new MemoryStream())
                {
                    ms.Write(aes.IV, 0, aes.IV.Length); // 앞 16바이트에 IV 저장
                    using (CryptoStream cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                    {
                        cs.Write(plainBytes, 0, plainBytes.Length);
                        cs.FlushFinalBlock();
                    }
                    return ms.ToArray();
                }
            }
        }

        private static byte[] DecryptBytes(byte[] cipherBytes, byte[] key)
        {
            using (Aes aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Key = key;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                byte[] iv = new byte[16];
                Array.Copy(cipherBytes, 0, iv, 0, 16);
                aes.IV = iv;

                using (MemoryStream ms = new MemoryStream())
                {
                    using (CryptoStream cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                    {
                        cs.Write(cipherBytes, 16, cipherBytes.Length - 16);
                        cs.FlushFinalBlock();
                    }
                    return ms.ToArray();
                }
            }
        }
    }
}
