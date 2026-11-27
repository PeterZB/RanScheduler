using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using RanScheduler.Core.Util;

namespace RanScheduler.Core.Tests;

/// <summary>
/// HTTP 任务凭据的加解密：认证加密、旧格式兼容、密钥轮换。
/// </summary>
/// <remarks>
/// 这里只测不依赖环境变量的那几个内部入口（<c>EncryptWith</c>/<c>DecryptWith</c>/<c>LoadKeyRing</c>）：
/// 密钥环是进程级静态状态，用环境变量驱动会让用例互相干扰，而密钥的解析规则本身可以单独测。
/// </remarks>
public class SimpleEncryptorTests
{
    private const string CurrentKey = "current-key-0123456789abcdef";
    private const string PreviousKey = "previous-key-0123456789abcde";

    [Fact]
    public void Encrypt_emits_a_versioned_authenticated_ciphertext()
    {
        var cipherText = SimpleEncryptor.EncryptWith("s3cret-password", CurrentKey);

        cipherText.Should().StartWith("v2:", "版本前缀让解密端知道该走哪种格式");
        cipherText.Split(':').Should().HaveCount(4, "v2 密文是 v2:nonce:ciphertext:tag");
        SimpleEncryptor.DecryptWith(cipherText, CurrentKey).Should().Be("s3cret-password");
    }

    [Fact]
    public void Encrypt_produces_a_different_ciphertext_every_time()
    {
        var first = SimpleEncryptor.EncryptWith("same-input", CurrentKey);
        var second = SimpleEncryptor.EncryptWith("same-input", CurrentKey);

        first.Should().NotBe(second, "每次都生成新的 nonce");
        SimpleEncryptor.DecryptWith(second, CurrentKey).Should().Be("same-input");
    }

    [Fact]
    public void Decrypt_rejects_a_tampered_ciphertext()
    {
        var cipherText = SimpleEncryptor.EncryptWith("s3cret-password", CurrentKey);
        var parts = cipherText.Split(':');

        // 翻掉密文里的一位：无标签的 CBC 会解出一段被改过的明文，GCM 必须直接拒绝
        var payload = Convert.FromBase64String(parts[2]);
        payload[0] ^= 0x01;
        var tampered = $"{parts[0]}:{parts[1]}:{Convert.ToBase64String(payload)}:{parts[3]}";

        Action decrypt = () => SimpleEncryptor.DecryptWith(tampered, CurrentKey);

        decrypt.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_rejects_a_tampered_tag()
    {
        var cipherText = SimpleEncryptor.EncryptWith("s3cret-password", CurrentKey);
        var parts = cipherText.Split(':');

        var tag = Convert.FromBase64String(parts[3]);
        tag[0] ^= 0x01;
        var tampered = $"{parts[0]}:{parts[1]}:{parts[2]}:{Convert.ToBase64String(tag)}";

        Action decrypt = () => SimpleEncryptor.DecryptWith(tampered, CurrentKey);

        decrypt.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_fails_with_the_wrong_key()
    {
        var cipherText = SimpleEncryptor.EncryptWith("s3cret-password", CurrentKey);

        Action decrypt = () => SimpleEncryptor.DecryptWith(cipherText, PreviousKey);

        decrypt.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_still_reads_the_legacy_unauthenticated_cbc_format()
    {
        // 按升级前的实现造一条密文：AES-CBC + 随机 IV，base64(iv):base64(ciphertext)
        var legacy = EncryptLegacyCbc("legacy-password", CurrentKey);

        legacy.Should().NotStartWith("v2:");
        SimpleEncryptor.DecryptWith(legacy, CurrentKey).Should().Be("legacy-password");
    }

    [Fact]
    public void Decrypt_through_the_key_ring_accepts_the_previous_key_after_rotation()
    {
        // 轮换场景：新密钥排在最前（用于加密），旧密钥留在环里（用于解开已落库的行）
        var ring = SimpleEncryptor.LoadKeyRing($"{CurrentKey},{PreviousKey}", null);

        var writtenBeforeRotation = SimpleEncryptor.EncryptWith("old-row", PreviousKey);
        var writtenAfterRotation = SimpleEncryptor.EncryptWith("new-row", ring[0]);

        ring[0].Should().Be(CurrentKey, "第一把是当前用于加密的密钥");
        DecryptWithRing(ring, writtenBeforeRotation).Should().Be("old-row");
        DecryptWithRing(ring, writtenAfterRotation).Should().Be("new-row");
    }

    [Fact]
    public void LoadKeyRing_prefers_the_multiple_key_variable_and_falls_back_to_the_single_one()
    {
        SimpleEncryptor.LoadKeyRing($" {CurrentKey} , {PreviousKey} ", "ignored")
            .Should().Equal(new[] { CurrentKey, PreviousKey }, "多密钥取值优先，且两边的空白会被去掉");

        SimpleEncryptor.LoadKeyRing(null, $" {CurrentKey} ").Should().Equal(new[] { CurrentKey });

        Action missing = () => SimpleEncryptor.LoadKeyRing(null, "   ");
        missing.Should().Throw<InvalidOperationException>("没有密钥时直接报错，而不是回退到某个默认密钥");
    }

    [Fact]
    public void MaxPlaintextBytes_matches_the_varchar_255_column()
    {
        var longest = new string('x', SimpleEncryptor.MaxPlaintextBytes);
        var tooLong = new string('x', SimpleEncryptor.MaxPlaintextBytes + 1);

        SimpleEncryptor.EncryptWith(longest, CurrentKey).Length.Should().BeLessThanOrEqualTo(255);
        SimpleEncryptor.EncryptWith(tooLong, CurrentKey).Length.Should().BeGreaterThan(255);
    }

    /// <summary>
    /// 用密钥环逐把试解，复现 <see cref="SimpleEncryptor.Decrypt(string)"/> 的轮换语义。
    /// </summary>
    private static string DecryptWithRing(string[] keys, string cipherText)
    {
        foreach (var key in keys)
        {
            try
            {
                return SimpleEncryptor.DecryptWith(cipherText, key);
            }
            catch (CryptographicException)
            {
                // 试下一把
            }
        }

        throw new CryptographicException("no key in the ring could decrypt the value");
    }

    /// <summary>
    /// 按升级前的实现写一条无标签密文，用来验证旧行仍可读。
    /// </summary>
    private static string EncryptLegacyCbc(string plainText, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key.PadRight(32).Substring(0, 32));
        aes.GenerateIV();

        using var encryptor = aes.CreateEncryptor();
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var encrypted = encryptor.TransformFinalBlock(bytes, 0, bytes.Length);

        return Convert.ToBase64String(aes.IV) + ":" + Convert.ToBase64String(encrypted);
    }
}
