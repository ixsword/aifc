using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ControlCenter.Core;

/// <summary>
/// 安全日志记录器
/// 开发阶段：详细记录所有信息
/// 发布版本：减少敏感信息，可选择加密日志
/// </summary>
public class SecureLogger
{
    private readonly string _logDirectory;
    private readonly bool _isDevelopment;
    private readonly bool _encryptLogs;
    private readonly object _lockObject = new();
    private readonly byte[] _logEncryptionKey;

    // 敏感信息关键词（发布版本需要脱敏）
    private static readonly string[] SensitiveKeywords = 
    {
        "password", "pwd", "pass", "secret", "key", "token",
        "account", "username", "email", "phone", "credit",
        "steam", "ea", "auth", "login", "credential"
    };

    // 二进制日志格式标识
    private static readonly byte[] MagicHeader = Encoding.ASCII.GetBytes("AGL1");
    private const byte LogFormatVersion = 1;

    public SecureLogger(string logDirectory = "logs", bool isDevelopment = true, bool encryptLogs = false)
    {
        // 單文件發布時，使用可執行文件所在目錄
        var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        if (string.IsNullOrEmpty(baseDirectory))
        {
            // 備用方案：使用可執行文件路徑
            baseDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? Directory.GetCurrentDirectory();
        }
        
        _logDirectory = Path.Combine(baseDirectory, logDirectory);
        _isDevelopment = isDevelopment;
        
        // 根据全局调试开关决定是否加密日志
        _encryptLogs = encryptLogs;
        
        // 生成日志加密密钥
        _logEncryptionKey = DeriveLogKey();
        
        if (!Directory.Exists(_logDirectory))
        {
            Directory.CreateDirectory(_logDirectory);
        }
    }

    private byte[] DeriveLogKey()
    {
        // 直接使用版本密钥（不再使用机器码）
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(Encoding.UTF8.GetBytes(BuiltInKeys.VersionKey + "LogKey"));
    }

    /// <summary>
    /// 记录日志
    /// </summary>
    public void Log(LogLevel level, string category, string message, Exception? exception = null)
    {
        lock (_lockObject)
        {
            var timestamp = DateTime.Now;
            var logEntry = BuildLogEntry(level, category, message, exception, timestamp);
            
            var logFile = Path.Combine(_logDirectory, $"agent_{timestamp:yyyyMMdd}.log");
            if (_encryptLogs)
            {
                // 二进制方式写入加密日志
                WriteEncryptedEntry(logFile, logEntry + Environment.NewLine);
            }
            else
            {
                // 明文文本日志
                var logContent = logEntry + Environment.NewLine;
                File.AppendAllText(logFile, logContent, Encoding.UTF8);
            }
        }
    }

    private string BuildLogEntry(LogLevel level, string category, string message, Exception? exception, DateTime timestamp)
    {
        var sb = new StringBuilder();
        sb.Append($"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}]");
        sb.Append($"[{level}]");
        sb.Append($"[{category}]");

        // 处理消息
        var processedMessage = _isDevelopment ? message : SanitizeMessage(message);
        sb.Append($" {processedMessage}");

        // 异常信息（开发阶段详细，发布版本简化）
        if (exception != null)
        {
            if (_isDevelopment)
            {
                sb.Append($" | Exception: {exception.GetType().Name}");
                sb.Append($" | Message: {exception.Message}");
                sb.Append($" | StackTrace: {exception.StackTrace}");
            }
            else
            {
                sb.Append($" | Error: {exception.GetType().Name}");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 脱敏处理（发布版本）
    /// </summary>
    private string SanitizeMessage(string message)
    {
        if (_isDevelopment) return message;

        var sanitized = message;
        
        // 移除敏感关键词后的内容
        foreach (var keyword in SensitiveKeywords)
        {
            // 使用正则表达式匹配并替换敏感信息
            var pattern = $@"{keyword}\s*[:=]\s*([^\s,;}}]+)";
            sanitized = Regex.Replace(
                sanitized, 
                pattern, 
                $"{keyword}=***", 
                RegexOptions.IgnoreCase);
        }

        return sanitized;
    }

    /// <summary>
    /// 将一条日志以二进制加密形式写入文件：
    /// [MagicHeader(4)][Version(1)] + 重复的 [Length(4, little-endian)][EncryptedBytes]
    /// EncryptedBytes = IV || Cipher
    /// </summary>
    private void WriteEncryptedEntry(string logFile, string content)
    {
        using var fs = new FileStream(logFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);

        // 新文件写入头部
        if (fs.Length == 0)
        {
            fs.Write(MagicHeader, 0, MagicHeader.Length);
            fs.WriteByte(LogFormatVersion);
        }

        fs.Seek(0, SeekOrigin.End);

        var encrypted = EncryptLogContentToBytes(content);
        var lengthBytes = BitConverter.GetBytes(encrypted.Length);
        fs.Write(lengthBytes, 0, lengthBytes.Length);
        fs.Write(encrypted, 0, encrypted.Length);
    }

    /// <summary>
    /// 加密日志内容，返回二进制（IV + Cipher）
    /// </summary>
    private byte[] EncryptLogContentToBytes(string content)
    {
        using var aes = Aes.Create();
        aes.Key = _logEncryptionKey;
        aes.Mode = CipherMode.CBC;
        aes.GenerateIV();

        using var encryptor = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(content);
        var cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);

        var result = new byte[aes.IV.Length + cipherBytes.Length];
        Array.Copy(aes.IV, 0, result, 0, aes.IV.Length);
        Array.Copy(cipherBytes, 0, result, aes.IV.Length, cipherBytes.Length);
        return result;
    }

    // 旧的基于字符串的EncryptLogContent/DecryptLogContent暂时保留，用于兼容之前的ENCRYPTED:日志

    /// <summary>
    /// 解密日志内容（用于日志查看工具）
    /// 已废弃：请使用基于机器码的解密方式
    /// </summary>
    [Obsolete("请使用 DecryptLogContentByMachineCode 方法")]
    public static string DecryptLogContent(string encryptedContent, string machineName, string userName)
    {
        if (!encryptedContent.StartsWith("ENCRYPTED:"))
        {
            return encryptedContent; // 未加密
        }

        try
        {
            var data = Convert.FromBase64String(encryptedContent.Substring("ENCRYPTED:".Length));
            
            // 生成相同的密钥（旧方式，仅用于兼容旧日志）
            var machineInfo = $"{machineName}{userName}LogKey";
            using var sha256 = SHA256.Create();
            var key = sha256.ComputeHash(Encoding.UTF8.GetBytes(machineInfo));

            // 提取IV和密文
            using var aes = Aes.Create();
            aes.Key = key;
            aes.Mode = CipherMode.CBC;
            
            var iv = new byte[aes.BlockSize / 8];
            var cipherBytes = new byte[data.Length - iv.Length];
            Array.Copy(data, 0, iv, 0, iv.Length);
            Array.Copy(data, iv.Length, cipherBytes, 0, cipherBytes.Length);
            
            aes.IV = iv;

            using var decryptor = aes.CreateDecryptor();
            var plainBytes = decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return "[解密失败] " + encryptedContent;
        }
    }

    /// <summary>
    /// 基于机器码解密日志内容（新方式）
    /// </summary>
    public static string DecryptLogContentByMachineCode(string encryptedContent, string machineCode)
    {
        if (!encryptedContent.StartsWith("ENCRYPTED:"))
        {
            return encryptedContent; // 未加密
        }

        try
        {
            var data = Convert.FromBase64String(encryptedContent.Substring("ENCRYPTED:".Length));
            
            // 基于机器码生成密钥
            var keyMaterial = $"{machineCode}LogKey";
            using var sha256 = SHA256.Create();
            var key = sha256.ComputeHash(Encoding.UTF8.GetBytes(keyMaterial));

            // 提取IV和密文
            using var aes = Aes.Create();
            aes.Key = key;
            aes.Mode = CipherMode.CBC;
            
            var iv = new byte[aes.BlockSize / 8];
            var cipherBytes = new byte[data.Length - iv.Length];
            Array.Copy(data, 0, iv, 0, iv.Length);
            Array.Copy(data, iv.Length, cipherBytes, 0, cipherBytes.Length);
            
            aes.IV = iv;

            using var decryptor = aes.CreateDecryptor();
            var plainBytes = decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return "[解密失败] " + encryptedContent;
        }
    }

    /// <summary>
    /// 清理旧日志文件
    /// </summary>
    public void CleanOldLogs(int keepDays = 30)
    {
        lock (_lockObject)
        {
            if (!Directory.Exists(_logDirectory)) return;

            var cutoffDate = DateTime.Now.AddDays(-keepDays);
            var files = Directory.GetFiles(_logDirectory, "agent_*.log");

            foreach (var file in files)
            {
                var fileInfo = new FileInfo(file);
                if (fileInfo.CreationTime < cutoffDate)
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // 忽略删除失败
                    }
                }
            }
        }
    }
}

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error
}

