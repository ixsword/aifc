using System.Data.SQLite;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ControlCenter.Core;

/// <summary>
/// 安全配置管理器 - 使用SQLite加密存储敏感数据
/// </summary>
public class SecureConfig : IDisposable
{
    private readonly string _dbPath;
    private SQLiteConnection? _connection;
    private readonly byte[] _encryptionKey;
    private bool _disposed = false;

    public SecureConfig(string dbPath = "config.db")
    {
        _dbPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dbPath);
        _encryptionKey = DeriveKeyFromMachine();
        InitializeDatabase();
    }

    private byte[] DeriveKeyFromMachine()
    {
        var machineInfo = $"{Environment.MachineName}{Environment.UserName}";
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(Encoding.UTF8.GetBytes(machineInfo));
    }

    private void InitializeDatabase()
    {
        var connectionString = $"Data Source={_dbPath};Version=3;";
        _connection = new SQLiteConnection(connectionString);
        _connection.Open();
        
        // 创建配置表
        var createTableSql = @"
            CREATE TABLE IF NOT EXISTS Config (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL,
                Category TEXT,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP,
                UpdatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            )";
        
        using var command = new SQLiteCommand(createTableSql, _connection);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// 获取配置值（自动解密）
    /// </summary>
    public string? GetSecureValue(string key, string? category = null)
    {
        if (_connection == null) return null;
        
        try
        {
            var sql = "SELECT Value FROM Config WHERE Key = @Key";
            if (!string.IsNullOrEmpty(category))
            {
                sql += " AND Category = @Category";
            }
            
            using var command = new SQLiteCommand(sql, _connection);
            command.Parameters.AddWithValue("@Key", key);
            if (!string.IsNullOrEmpty(category))
            {
                command.Parameters.AddWithValue("@Category", category);
            }
            
            var result = command.ExecuteScalar();
            if (result == null) return null;
            
            var encryptedValue = result.ToString();
            return Decrypt(encryptedValue);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 设置配置值（自动加密）
    /// </summary>
    public void SetSecureValue(string key, string value, string? category = null)
    {
        if (_connection == null) return;
        
        try
        {
            var encryptedValue = Encrypt(value);
            var sql = @"
                INSERT OR REPLACE INTO Config (Key, Value, Category, UpdatedAt)
                VALUES (@Key, @Value, @Category, CURRENT_TIMESTAMP)";
            
            using var command = new SQLiteCommand(sql, _connection);
            command.Parameters.AddWithValue("@Key", key);
            command.Parameters.AddWithValue("@Value", encryptedValue);
            command.Parameters.AddWithValue("@Category", category ?? "");
            command.ExecuteNonQuery();
        }
        catch
        {
            // 忽略错误
        }
    }

    private string Encrypt(string plaintext)
    {
        // 简化加密（实际应使用AES）
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = _encryptionKey;
        aes.GenerateIV();
        
        using var encryptor = aes.CreateEncryptor();
        using var ms = new MemoryStream();
        ms.Write(aes.IV, 0, aes.IV.Length);
        
        using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
        using (var sw = new StreamWriter(cs))
        {
            sw.Write(plaintext);
        }
        
        return Convert.ToBase64String(ms.ToArray());
    }

    private string Decrypt(string ciphertext)
    {
        try
        {
            var data = Convert.FromBase64String(ciphertext);
            using var aes = System.Security.Cryptography.Aes.Create();
            aes.Key = _encryptionKey;
            
            var iv = new byte[16];
            Array.Copy(data, 0, iv, 0, 16);
            aes.IV = iv;
            
            using var decryptor = aes.CreateDecryptor();
            using var ms = new MemoryStream(data, 16, data.Length - 16);
            using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
            using var sr = new StreamReader(cs);
            
            return sr.ReadToEnd();
        }
        catch
        {
            // 解密失败，可能是明文或密钥不匹配
            // 如果看起来像URL（包含://），则认为是明文，直接返回
            if (ciphertext.Contains("://") || ciphertext.Contains("\\") || ciphertext.Contains("/"))
            {
                return ciphertext;
            }
            
            // 否则返回空字符串，避免显示密文
            System.Diagnostics.Debug.WriteLine($"[SecureConfig] 解密失败，密文: {ciphertext}");
            return string.Empty;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection?.Close();
        _connection?.Dispose();
    }
}

