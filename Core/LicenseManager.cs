using System;
using System.Security.Cryptography;
using System.Text;

namespace ControlCenter.Core;

/// <summary>
/// 注册码管理器（与 Agent.Client 完全一致）
/// 使用版本密钥 + 机器码生成和验证注册码
/// 注意：机器码只用于注册码功能，不参与其他加密
/// </summary>
public static class LicenseManager
{
    /// <summary>
    /// 生成注册码
    /// 算法：多轮哈希 + 时间戳混淆 + 校验位
    /// </summary>
    /// <param name="machineCode">机器码（硬件绑定）</param>
    /// <param name="versionKey">版本密钥（来自 BuiltInKeys）</param>
    /// <param name="expiryDays">有效期天数（0表示永久）</param>
    /// <returns>注册码格式：XXXX-XXXX-XXXX-XXXX-XXXX</returns>
    public static string GenerateLicense(string machineCode, string versionKey, int expiryDays = 0)
    {
        // 1. 计算过期时间戳（Unix时间戳，天为单位）
        var expiryTimestamp = expiryDays > 0 
            ? DateTimeOffset.UtcNow.AddDays(expiryDays).ToUnixTimeSeconds() / 86400 
            : 0; // 0表示永久

        // 2. 组合原始数据：版本密钥 + 机器码 + 过期时间
        var rawData = $"{versionKey}|{machineCode}|{expiryTimestamp}";

        // 3. 多轮哈希增强安全性
        byte[] hash = Encoding.UTF8.GetBytes(rawData);
        for (int i = 0; i < 10000; i++)
        {
            using var sha512 = SHA512.Create();
            hash = sha512.ComputeHash(hash);
        }

        // 4. 提取前20字节（160位）
        var licenseBytes = new byte[20];
        Array.Copy(hash, 0, licenseBytes, 0, 20);

        // 5. 嵌入过期时间戳（4字节）到第8-11位置
        var expiryBytes = BitConverter.GetBytes((uint)expiryTimestamp);
        Array.Copy(expiryBytes, 0, licenseBytes, 8, 4);

        // 6. 计算校验位（最后2字节）
        var checksum = CalculateChecksum(licenseBytes, 0, 18);
        licenseBytes[18] = checksum[0];
        licenseBytes[19] = checksum[1];

        // 7. Base32编码（比Base64更易读，避免0OIl等混淆字符）
        var base32 = Base32Encode(licenseBytes);

        // 8. 格式化为：XXXX-XXXX-XXXX-XXXX-XXXX（5组，每组4字符）
        return $"{base32.Substring(0, 4)}-{base32.Substring(4, 4)}-{base32.Substring(8, 4)}-{base32.Substring(12, 4)}-{base32.Substring(16, 4)}";
    }

    /// <summary>
    /// 验证注册码
    /// </summary>
    /// <param name="licenseKey">用户输入的注册码</param>
    /// <param name="versionKey">版本密钥（来自 BuiltInKeys）</param>
    /// <returns>验证结果</returns>
    public static LicenseValidationResult ValidateLicense(string licenseKey, string versionKey)
    {
        try
        {
            // 1. 移除分隔符并转大写
            var cleanKey = licenseKey.Replace("-", "").Replace(" ", "").ToUpperInvariant();
            if (cleanKey.Length != 32) // Base32编码的20字节 = 32字符
            {
                return new LicenseValidationResult { IsValid = false, ErrorMessage = "注册码格式错误（长度不正确）" };
            }

            // 2. Base32解码
            byte[] licenseBytes;
            try
            {
                licenseBytes = Base32Decode(cleanKey);
            }
            catch
            {
                return new LicenseValidationResult { IsValid = false, ErrorMessage = "注册码格式错误（解码失败）" };
            }

            // 3. 验证校验位
            var expectedChecksum = CalculateChecksum(licenseBytes, 0, 18);
            if (licenseBytes[18] != expectedChecksum[0] || licenseBytes[19] != expectedChecksum[1])
            {
                return new LicenseValidationResult { IsValid = false, ErrorMessage = "注册码无效（校验失败）" };
            }

            // 4. 提取过期时间戳
            var expiryTimestamp = BitConverter.ToUInt32(licenseBytes, 8);

            // 5. 检查是否过期
            if (expiryTimestamp > 0) // 0表示永久
            {
                var currentDays = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 86400;
                if (currentDays > expiryTimestamp)
                {
                    return new LicenseValidationResult 
                    { 
                        IsValid = false, 
                        ErrorMessage = "注册码已过期",
                        ExpiryDate = DateTimeOffset.FromUnixTimeSeconds(expiryTimestamp * 86400).DateTime
                    };
                }
            }

            // 6. 获取当前机器码
            var machineCode = Utils.MachineCodeGenerator.GetMachineCode();

            // 7. 重新生成注册码并对比
            var expectedKey = GenerateLicense(machineCode, versionKey, 0); // 先生成永久的
            var expectedBytes = Base32Decode(expectedKey.Replace("-", ""));

            // 比对前8字节和第12-18字节（跳过嵌入的时间戳）
            bool match = true;
            for (int i = 0; i < 8; i++)
            {
                if (licenseBytes[i] != expectedBytes[i])
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                for (int i = 12; i < 18; i++)
                {
                    if (licenseBytes[i] != expectedBytes[i])
                    {
                        match = false;
                        break;
                    }
                }
            }

            if (!match)
            {
                return new LicenseValidationResult { IsValid = false, ErrorMessage = "注册码与当前机器不匹配" };
            }

            // 8. 验证成功
            return new LicenseValidationResult 
            { 
                IsValid = true, 
                ErrorMessage = "验证成功",
                ExpiryDate = expiryTimestamp > 0 
                    ? DateTimeOffset.FromUnixTimeSeconds(expiryTimestamp * 86400).DateTime
                    : DateTime.MaxValue,
                IsLifetime = expiryTimestamp == 0
            };
        }
        catch (Exception ex)
        {
            return new LicenseValidationResult { IsValid = false, ErrorMessage = $"验证异常: {ex.Message}" };
        }
    }

    /// <summary>
    /// 获取当前机器的机器码（用于生成注册码）
    /// </summary>
    public static string GetMachineCode()
    {
        return Utils.MachineCodeGenerator.GetMachineCode();
    }

    /// <summary>
    /// 计算校验位（CRC16）
    /// </summary>
    private static byte[] CalculateChecksum(byte[] data, int offset, int length)
    {
        ushort crc = 0xFFFF;
        for (int i = offset; i < offset + length; i++)
        {
            crc ^= (ushort)(data[i] << 8);
            for (int j = 0; j < 8; j++)
            {
                if ((crc & 0x8000) != 0)
                    crc = (ushort)((crc << 1) ^ 0x1021);
                else
                    crc <<= 1;
            }
        }
        return new byte[] { (byte)(crc >> 8), (byte)(crc & 0xFF) };
    }

    /// <summary>
    /// Base32编码（RFC 4648，避免0OIl等混淆字符）
    /// </summary>
    private static string Base32Encode(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var result = new StringBuilder();
        
        int buffer = 0;
        int bitsLeft = 0;
        
        foreach (byte b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            
            while (bitsLeft >= 5)
            {
                int index = (buffer >> (bitsLeft - 5)) & 0x1F;
                result.Append(alphabet[index]);
                bitsLeft -= 5;
            }
        }
        
        if (bitsLeft > 0)
        {
            int index = (buffer << (5 - bitsLeft)) & 0x1F;
            result.Append(alphabet[index]);
        }
        
        return result.ToString();
    }

    /// <summary>
    /// Base32解码
    /// </summary>
    private static byte[] Base32Decode(string encoded)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var result = new System.Collections.Generic.List<byte>();
        
        int buffer = 0;
        int bitsLeft = 0;
        
        foreach (char c in encoded.ToUpperInvariant())
        {
            int value = alphabet.IndexOf(c);
            if (value < 0) throw new FormatException($"Invalid Base32 character: {c}");
            
            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            
            if (bitsLeft >= 8)
            {
                result.Add((byte)(buffer >> (bitsLeft - 8)));
                bitsLeft -= 8;
            }
        }
        
        return result.ToArray();
    }
}

/// <summary>
/// 注册码验证结果
/// </summary>
public class LicenseValidationResult
{
    /// <summary>
    /// 是否有效
    /// </summary>
    public bool IsValid { get; set; }

    /// <summary>
    /// 错误消息
    /// </summary>
    public string ErrorMessage { get; set; } = "";

    /// <summary>
    /// 过期日期（DateTime.MaxValue表示永久）
    /// </summary>
    public DateTime ExpiryDate { get; set; }

    /// <summary>
    /// 是否为永久授权
    /// </summary>
    public bool IsLifetime { get; set; }

    /// <summary>
    /// 剩余天数
    /// </summary>
    public int RemainingDays
    {
        get
        {
            if (IsLifetime) return int.MaxValue;
            var remaining = (ExpiryDate - DateTime.Now).Days;
            return remaining > 0 ? remaining : 0;
        }
    }
}

