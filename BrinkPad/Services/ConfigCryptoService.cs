using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace BrinkPad.Services
{
    [DataContract]
    public sealed class EncryptedConfigEnvelope
    {
        [DataMember(Order = 1)]
        public int FormatVersion { get; set; }

        [DataMember(Order = 2)]
        public string Algorithm { get; set; }

        [DataMember(Order = 3)]
        public int Iterations { get; set; }

        [DataMember(Order = 4)]
        public string SaltBase64 { get; set; }

        [DataMember(Order = 5)]
        public string IvBase64 { get; set; }

        [DataMember(Order = 6)]
        public string CiphertextBase64 { get; set; }

        [DataMember(Order = 7)]
        public string HmacSha256Base64 { get; set; }

        [DataMember(Order = 8)]
        public string PlaintextSha256Hex { get; set; }
    }

    /// <summary>
    /// Provides AES-256-CBC + HMAC-SHA256 authenticated encryption (PBKDF2-SHA256 key derivation),
    /// Windows DPAPI local user protection, and SHA-256 integrity hashing for BrinkPad configs.
    /// </summary>
    public static class ConfigCryptoService
    {
        private const int Pbkdf2Iterations = 100000;
        private const int SaltBytes = 16;
        private const int KeyBytes = 32;

        public static string ComputeSha256Hex(string utf8Text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(utf8Text ?? string.Empty);
            return ComputeSha256Hex(bytes);
        }

        public static string ComputeSha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data ?? new byte[0]);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static string EncryptWithPassphrase(string plaintextJson, string passphrase)
        {
            if (string.IsNullOrEmpty(passphrase))
            {
                throw new ArgumentException("Passphrase must not be empty.", "passphrase");
            }

            byte[] plainBytes = Encoding.UTF8.GetBytes(plaintextJson ?? string.Empty);
            byte[] salt = new byte[SaltBytes];
            byte[] iv = new byte[16];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(salt);
                rng.GetBytes(iv);
            }

            byte[] encKey;
            byte[] macKey;
            DeriveKeys(passphrase, salt, Pbkdf2Iterations, out encKey, out macKey);

            byte[] cipherBytes;
            using (var aes = new AesManaged())
            {
                aes.KeySize = 256;
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;

                using (var ms = new MemoryStream())
                using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plainBytes, 0, plainBytes.Length);
                    cs.FlushFinalBlock();
                    cipherBytes = ms.ToArray();
                }
            }

            byte[] macInput = BuildMacPayload(salt, iv, cipherBytes);
            byte[] tag;
            using (var hmac = new HMACSHA256(macKey))
            {
                tag = hmac.ComputeHash(macInput);
            }

            var envelope = new EncryptedConfigEnvelope
            {
                FormatVersion = 1,
                Algorithm = "AES-256-CBC+HMAC-SHA256",
                Iterations = Pbkdf2Iterations,
                SaltBase64 = Convert.ToBase64String(salt),
                IvBase64 = Convert.ToBase64String(iv),
                CiphertextBase64 = Convert.ToBase64String(cipherBytes),
                HmacSha256Base64 = Convert.ToBase64String(tag),
                PlaintextSha256Hex = ComputeSha256Hex(plainBytes)
            };

            var ser = new DataContractJsonSerializer(typeof(EncryptedConfigEnvelope));
            using (var outMs = new MemoryStream())
            {
                ser.WriteObject(outMs, envelope);
                return Encoding.UTF8.GetString(outMs.ToArray());
            }
        }

        public static string DecryptWithPassphrase(string envelopeJson, string passphrase)
        {
            if (string.IsNullOrEmpty(passphrase))
            {
                throw new ArgumentException("Passphrase must not be empty.", "passphrase");
            }

            EncryptedConfigEnvelope env;
            var ser = new DataContractJsonSerializer(typeof(EncryptedConfigEnvelope));
            using (var inMs = new MemoryStream(Encoding.UTF8.GetBytes(envelopeJson ?? string.Empty)))
            {
                env = ser.ReadObject(inMs) as EncryptedConfigEnvelope;
            }
            if (env == null || string.IsNullOrEmpty(env.SaltBase64) || string.IsNullOrEmpty(env.IvBase64) ||
                string.IsNullOrEmpty(env.CiphertextBase64) || string.IsNullOrEmpty(env.HmacSha256Base64))
            {
                throw new CryptographicException("Invalid encrypted BrinkPad config envelope.");
            }

            byte[] salt = Convert.FromBase64String(env.SaltBase64);
            byte[] iv = Convert.FromBase64String(env.IvBase64);
            byte[] cipherBytes = Convert.FromBase64String(env.CiphertextBase64);
            byte[] expectedTag = Convert.FromBase64String(env.HmacSha256Base64);
            int iterations = env.Iterations > 0 ? env.Iterations : Pbkdf2Iterations;

            byte[] encKey;
            byte[] macKey;
            DeriveKeys(passphrase, salt, iterations, out encKey, out macKey);

            byte[] macInput = BuildMacPayload(salt, iv, cipherBytes);
            byte[] actualTag;
            using (var hmac = new HMACSHA256(macKey))
            {
                actualTag = hmac.ComputeHash(macInput);
            }

            if (!FixedTimeEquals(expectedTag, actualTag))
            {
                throw new CryptographicException("Authentication failed: wrong passphrase or tampered file.");
            }

            byte[] plainBytes;
            using (var aes = new AesManaged())
            {
                aes.KeySize = 256;
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = encKey;
                aes.IV = iv;

                using (var ms = new MemoryStream())
                using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(cipherBytes, 0, cipherBytes.Length);
                    cs.FlushFinalBlock();
                    plainBytes = ms.ToArray();
                }
            }

            if (!string.IsNullOrEmpty(env.PlaintextSha256Hex))
            {
                string actualHash = ComputeSha256Hex(plainBytes);
                if (!string.Equals(actualHash, env.PlaintextSha256Hex, StringComparison.OrdinalIgnoreCase))
                {
                    throw new CryptographicException("SHA-256 integrity verification failed.");
                }
            }

            return Encoding.UTF8.GetString(plainBytes);
        }

        public static string ProtectLocalStringDpapi(string plaintext)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(plaintext ?? string.Empty);
            byte[] protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }

        public static string UnprotectLocalStringDpapi(string base64Cipher)
        {
            byte[] protectedBytes = Convert.FromBase64String(base64Cipher ?? string.Empty);
            byte[] bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }

        private static void DeriveKeys(string passphrase, byte[] salt, int iterations, out byte[] encKey, out byte[] macKey)
        {
            using (var kdf = new Rfc2898DeriveBytes(passphrase, salt, iterations, HashAlgorithmName.SHA256))
            {
                byte[] derived = kdf.GetBytes(KeyBytes * 2);
                encKey = new byte[KeyBytes];
                macKey = new byte[KeyBytes];
                Buffer.BlockCopy(derived, 0, encKey, 0, KeyBytes);
                Buffer.BlockCopy(derived, KeyBytes, macKey, 0, KeyBytes);
            }
        }

        private static byte[] BuildMacPayload(byte[] salt, byte[] iv, byte[] cipher)
        {
            var buf = new byte[salt.Length + iv.Length + cipher.Length];
            Buffer.BlockCopy(salt, 0, buf, 0, salt.Length);
            Buffer.BlockCopy(iv, 0, buf, salt.Length, iv.Length);
            Buffer.BlockCopy(cipher, 0, buf, salt.Length + iv.Length, cipher.Length);
            return buf;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }
    }
}
