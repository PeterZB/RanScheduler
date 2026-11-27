using System.Security.Cryptography;
using System.Text;

namespace RanScheduler.Core.Util
{
    /// <summary>
    /// HTTP 任务凭据的加解密：认证加密（AES-GCM）+ 密钥轮换，密钥只从环境变量取。
    /// </summary>
    /// <remarks>
    /// 密文带版本前缀，两种格式并存：
    /// <list type="bullet">
    /// <item><c>v2:&lt;nonce&gt;:&lt;ciphertext&gt;:&lt;tag&gt;</c>，AES-GCM，当前写入的格式；</item>
    /// <item><c>&lt;iv&gt;:&lt;ciphertext&gt;</c>，旧的无认证标签 AES-CBC，只读，用于升级前落库的行。</item>
    /// </list>
    /// CBC 的密文可以被逐位改写而不被发现（改密文一位，明文就变一位），因此新写入一律走 GCM：
    /// 标签对不上直接抛异常，调用方不会拿着被改过的凭据去发请求。
    ///
    /// 密钥环来自 <c>RANSCHEDULER_HTTP_AUTH_KEYS</c>（逗号分隔；第一把用于加密，其余只用于解密，
    /// 轮换时把新密钥放最前面，旧密文仍可解）；没有它时退回单密钥的
    /// <c>RANSCHEDULER_HTTP_AUTH_KEY</c>。两者都没有就直接抛异常——不允许硬编码默认密钥回退。
    ///
    /// 密钥派生规则（右侧补零、超出截断到 32 字节）与旧实现一致，轮换前后的密文由同一批密钥解开。
    /// </remarks>
    public static class SimpleEncryptor
    {
        /// <summary>
        /// 密文能存进 <c>varchar(255)</c> 的明文 UTF-8 字节上限。
        /// </summary>
        /// <remarks>
        /// v2 密文长度 = <c>"v2:"</c>(3) + base64(12 字节 nonce)(16) + <c>":"</c>(1) +
        /// base64(明文)(4 × ceil(n/3)) + <c>":"</c>(1) + base64(16 字节标签)(24) = 45 + 4 × ceil(n/3)，
        /// 不超过 255 时 n ≤ 156。旧格式（CBC）能装到 159 字节，那是升级前就已经落库的长度。
        /// </remarks>
        public const int MaxPlaintextBytes = 156;

        private const string VersionPrefix = "v2:";
        private const string MultipleKeysVariable = "RANSCHEDULER_HTTP_AUTH_KEYS";
        private const string SingleKeyVariable = "RANSCHEDULER_HTTP_AUTH_KEY";

        /// <summary>GCM 的标准 nonce 长度（字节）。</summary>
        private const int NonceBytes = 12;

        /// <summary>GCM 认证标签长度（字节）。</summary>
        private const int TagBytes = 16;

        private static readonly Lazy<string[]> KeyRing = new(
            () => LoadKeyRing(
                Environment.GetEnvironmentVariable(MultipleKeysVariable),
                Environment.GetEnvironmentVariable(SingleKeyVariable)),
            isThreadSafe: true);

        /// <summary>
        /// 加密一段凭据（用密钥环里的第一把，即当前密钥）。
        /// </summary>
        /// <param name="plainText">明文；空值原样返回（未填写的凭据不产生密文）</param>
        /// <returns>带 <c>v2:</c> 前缀的密文</returns>
        /// <exception cref="InvalidOperationException">没有配置任何密钥</exception>
        public static string Encrypt(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
            {
                return plainText;
            }

            return EncryptWith(plainText, KeyRing.Value[0]);
        }

        /// <summary>
        /// 解密一段凭据。
        /// </summary>
        /// <param name="cipherText">
        /// 密文；不含 <c>:</c> 的值按明文原样返回（升级前落库的未加密行）
        /// </param>
        /// <returns>明文</returns>
        /// <exception cref="InvalidOperationException">没有配置任何密钥</exception>
        /// <exception cref="CryptographicException">所有密钥都解不开（含被篡改的密文）</exception>
        public static string Decrypt(string cipherText)
        {
            if (string.IsNullOrEmpty(cipherText) || !cipherText.Contains(':'))
            {
                return cipherText;
            }

            CryptographicException? failure = null;
            foreach (var key in KeyRing.Value)
            {
                try
                {
                    return DecryptWith(cipherText, key);
                }
                catch (CryptographicException ex)
                {
                    // 换下一把钥匙再试；全都失败才把最后一次的原因抛出去
                    failure = ex;
                }
            }

            throw new CryptographicException(
                "The value could not be decrypted with any configured key. If the key was rotated, " +
                $"keep the previous key in {MultipleKeysVariable} so existing rows stay readable.",
                failure);
        }

        /// <summary>
        /// 解析密钥环。
        /// </summary>
        /// <param name="multiple">逗号分隔的多密钥取值；为空时用单密钥</param>
        /// <param name="single">单密钥取值</param>
        /// <returns>非空的密钥数组，第一个是当前用于加密的密钥</returns>
        /// <exception cref="InvalidOperationException">两者都没有给出可用密钥</exception>
        internal static string[] LoadKeyRing(string? multiple, string? single)
        {
            var keys = (multiple ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (keys.Length > 0)
            {
                return keys;
            }

            if (!string.IsNullOrWhiteSpace(single))
            {
                return new[] { single.Trim() };
            }

            throw new InvalidOperationException(
                $"Environment variable '{MultipleKeysVariable}' (comma separated, current key first) or " +
                $"'{SingleKeyVariable}' is required for HTTP auth encryption. " +
                "Set a 32-character secret key before starting the application.");
        }

        /// <summary>
        /// 用指定密钥加密。
        /// </summary>
        /// <param name="plainText">明文</param>
        /// <param name="key">密钥（派生规则同旧实现）</param>
        /// <returns>带版本前缀的密文</returns>
        internal static string EncryptWith(string plainText, string key)
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
            var plaintext = Encoding.UTF8.GetBytes(plainText);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagBytes];

            using (var aes = new AesGcm(DeriveKey(key), TagBytes))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag);
            }

            return $"{VersionPrefix}{Convert.ToBase64String(nonce)}:" +
                   $"{Convert.ToBase64String(ciphertext)}:" +
                   $"{Convert.ToBase64String(tag)}";
        }

        /// <summary>
        /// 用指定密钥解密。
        /// </summary>
        /// <param name="cipherText">v2 密文，或旧的无标签 CBC 密文</param>
        /// <param name="key">密钥</param>
        /// <returns>明文</returns>
        /// <exception cref="CryptographicException">密钥不对，或 v2 密文被改动过</exception>
        /// <exception cref="FormatException">密文格式不认识</exception>
        internal static string DecryptWith(string cipherText, string key)
        {
            if (cipherText.StartsWith(VersionPrefix, StringComparison.Ordinal))
            {
                return DecryptGcm(cipherText[VersionPrefix.Length..], key);
            }

            return DecryptLegacyCbc(cipherText, key);
        }

        /// <summary>
        /// 用旧实现的规则派生 32 字节密钥：右侧补零、超出则截断。
        /// </summary>
        private static byte[] DeriveKey(string key) =>
            Encoding.UTF8.GetBytes(key.PadRight(32).Substring(0, 32));

        private static string DecryptGcm(string payload, string key)
        {
            var parts = payload.Split(':');
            if (parts.Length != 3)
            {
                throw new FormatException("A v2 ciphertext must be 'v2:<nonce>:<ciphertext>:<tag>'.");
            }

            var nonce = Convert.FromBase64String(parts[0]);
            var ciphertext = Convert.FromBase64String(parts[1]);
            var tag = Convert.FromBase64String(parts[2]);

            if (nonce.Length != NonceBytes || tag.Length != TagBytes)
            {
                throw new FormatException("A v2 ciphertext must carry a 12-byte nonce and a 16-byte tag.");
            }

            var plaintext = new byte[ciphertext.Length];
            using (var aes = new AesGcm(DeriveKey(key), TagBytes))
            {
                // 标签不匹配时这里抛 CryptographicException：被改过的密文不会变成可用的凭据
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }

            return Encoding.UTF8.GetString(plaintext);
        }

        /// <summary>
        /// 解开升级前写入的无标签 AES-CBC 密文。
        /// </summary>
        /// <remarks>
        /// 只为历史行保留：这种格式没有完整性校验，因此只读不写。
        /// </remarks>
        private static string DecryptLegacyCbc(string cipherText, string key)
        {
            var parts = cipherText.Split(':');
            if (parts.Length != 2)
            {
                throw new FormatException(
                    "Unrecognized ciphertext format: expected 'v2:<nonce>:<ciphertext>:<tag>' or the legacy '<iv>:<ciphertext>'.");
            }

            var iv = Convert.FromBase64String(parts[0]);
            var encrypted = Convert.FromBase64String(parts[1]);

            using var aes = Aes.Create();
            aes.Key = DeriveKey(key);
            aes.IV = iv;
            using var decryptor = aes.CreateDecryptor();
            var bytes = decryptor.TransformFinalBlock(encrypted, 0, encrypted.Length);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
