using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace ControlCenter.Core;

/// <summary>
/// 线程安全的加密JSON配置管理器
/// 特性：
/// 1. 整个文件AES-256-GCM加密，无法用工具直接打开
/// 2. 启动时一次性加载到内存，读取性能极高（O(1)哈希表查找）
/// 3. 写入时整个文件加密保存，性能远超SQL序列化
/// 4. 使用ReaderWriterLockSlim防止读写冲突
/// 5. 使用原子写入（先写临时文件再重命名）防止文件损坏
/// 6. 支持自动备份和灾难恢复
/// </summary>
public class SecureJsonConfig : ISecureConfig, IDisposable
{
    private readonly string _filePath;
    private readonly string _backupPath;
    private readonly byte[] _encryptionKey;
    private ConcurrentDictionary<string, object> _data;
    private readonly ReaderWriterLockSlim _rwLock = new(LockRecursionPolicy.SupportsRecursion);
    private bool _disposed = false;
    private int _saveInProgress = 0; // 防止重复保存

    // 预留：加密狗/VMP等商业化加密接口
    private static bool _isCommercialEncryptionEnabled = false;
    private static Func<byte[], byte[]>? _commercialEncryptFunc;
    private static Func<byte[], byte[]>? _commercialDecryptFunc;

    /// <summary>
    /// 设置商业化加密函数（加密狗/VMP等）
    /// </summary>
    public static void SetCommercialEncryption(Func<byte[], byte[]> encryptFunc, Func<byte[], byte[]> decryptFunc)
    {
        _isCommercialEncryptionEnabled = true;
        _commercialEncryptFunc = encryptFunc;
        _commercialDecryptFunc = decryptFunc;
    }

    public SecureJsonConfig(string fileName = "config.bin")
    {
        // 确定基础目录（多重备用方案）
        string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                baseDirectory = Path.GetDirectoryName(processPath) ?? Directory.GetCurrentDirectory();
            }
        }
        
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = Directory.GetCurrentDirectory();
        }
        
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new InvalidOperationException("无法确定应用程序基础目录");
        }

        _filePath = Path.Combine(baseDirectory, fileName);
        _backupPath = _filePath + ".bak";
        _encryptionKey = DeriveKeyFromVersionKey();
        _data = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        
        Load();
    }

    private byte[] DeriveKeyFromVersionKey()
    {
        // 使用版本密钥派生AES-256密钥（32字节）
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(Encoding.UTF8.GetBytes(BuiltInKeys.VersionKey));
    }

    /// <summary>
    /// 启动时加载配置（带自动恢复机制）
    /// </summary>
    private void Load()
    {
        _rwLock.EnterWriteLock();
        try
        {
            // 尝试加载主文件
            if (File.Exists(_filePath))
            {
                try
                {
                    LoadFromFile(_filePath);
                    return;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureJsonConfig] 主配置文件损坏: {ex.Message}，尝试恢复备份...");
                }
            }

            // 主文件不存在或损坏，尝试加载备份
            if (File.Exists(_backupPath))
            {
                try
                {
                    LoadFromFile(_backupPath);
                    // 备份恢复成功，立即保存为主文件
                    SaveInternal();
                    System.Diagnostics.Debug.WriteLine("[SecureJsonConfig] 已从备份恢复配置");
                    return;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureJsonConfig] 备份文件也损坏: {ex.Message}");
                }
            }

            // 所有文件都不可用，初始化为空配置
            _data = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            System.Diagnostics.Debug.WriteLine("[SecureJsonConfig] 初始化为空配置");
        }
        finally
        {
            _rwLock.ExitWriteLock();
        }
    }

    private void LoadFromFile(string filePath)
    {
        byte[] encryptedData = File.ReadAllBytes(filePath);
        byte[] decryptedData = DecryptData(encryptedData);
        string json = Encoding.UTF8.GetString(decryptedData);
        
        var deserializedData = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
        if (deserializedData == null)
        {
            _data = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            return;
        }

        // 转换JsonElement为实际对象
        var tempData = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in deserializedData)
        {
            tempData[kvp.Key] = ConvertJsonElement(kvp.Value);
        }
        _data = tempData;
    }

    private object ConvertJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.TryGetInt64(out var longValue) ? longValue : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null!,
            JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonElement).ToList(),
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => p.Name, p => ConvertJsonElement(p.Value)),
            _ => element.ToString()
        };
    }

    /// <summary>
    /// 获取配置值（泛型，带默认值）
    /// </summary>
    public T? Get<T>(string key, T? defaultValue = default)
    {
        _rwLock.EnterReadLock();
        try
        {
            if (!_data.TryGetValue(key, out var value))
            {
                return defaultValue;
            }

            // 类型转换
            if (value is T typedValue)
            {
                return typedValue;
            }

            // 如果是 JsonElement，使用 JsonSerializer 反序列化
            if (value is JsonElement jsonElement)
            {
                try
                {
                    return JsonSerializer.Deserialize<T>(jsonElement.GetRawText());
                }
                catch
                {
                    return defaultValue;
                }
            }

            // 如果是任何复杂类型（Dictionary、List等从JSON转换来的），重新序列化再反序列化
            // 这样可以正确处理类型转换，如 List<object> -> List<AccountInfo>
            if (value is Dictionary<string, object> || value is System.Collections.IList || value is IEnumerable<object>)
            {
                try
                {
                    string json = JsonSerializer.Serialize(value);
                    return JsonSerializer.Deserialize<T>(json);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[SecureJsonConfig] 反序列化失败 key={key}, type={typeof(T).Name}, error={ex.Message}");
                    return defaultValue;
                }
            }

            // 尝试基本类型转换
            try
            {
                return (T)Convert.ChangeType(value, typeof(T));
            }
            catch
            {
                return defaultValue;
            }
        }
        finally
        {
            _rwLock.ExitReadLock();
        }
    }

    /// <summary>
    /// 获取字符串配置（最常用）
    /// </summary>
    public string? GetString(string key, string? defaultValue = null)
    {
        return Get(key, defaultValue);
    }

    /// <summary>
    /// 获取整数配置
    /// </summary>
    public int GetInt(string key, int defaultValue = 0)
    {
        return Get(key, defaultValue);
    }

    /// <summary>
    /// 获取布尔配置
    /// </summary>
    public bool GetBool(string key, bool defaultValue = false)
    {
        return Get(key, defaultValue);
    }

    /// <summary>
    /// 设置配置值（自动保存）
    /// </summary>
    public void Set<T>(string key, T value)
    {
        _rwLock.EnterWriteLock();
        try
        {
            _data[key] = value!;
        }
        finally
        {
            _rwLock.ExitWriteLock();
        }

        // 写入锁外保存，提高并发性能
        Save();
    }

    /// <summary>
    /// 批量设置配置值（只保存一次，提高性能）
    /// </summary>
    public void SetBatch(Dictionary<string, object> values)
    {
        _rwLock.EnterWriteLock();
        try
        {
            foreach (var kvp in values)
            {
                _data[kvp.Key] = kvp.Value;
            }
        }
        finally
        {
            _rwLock.ExitWriteLock();
        }

        Save();
    }

    /// <summary>
    /// 删除配置
    /// </summary>
    public void Delete(string key)
    {
        _rwLock.EnterWriteLock();
        try
        {
            _data.TryRemove(key, out _);
        }
        finally
        {
            _rwLock.ExitWriteLock();
        }

        Save();
    }

    /// <summary>
    /// 获取所有键
    /// </summary>
    public IEnumerable<string> GetAllKeys()
    {
        _rwLock.EnterReadLock();
        try
        {
            return _data.Keys.ToList();
        }
        finally
        {
            _rwLock.ExitReadLock();
        }
    }

    /// <summary>
    /// 检查键是否存在
    /// </summary>
    public bool ContainsKey(string key)
    {
        _rwLock.EnterReadLock();
        try
        {
            return _data.ContainsKey(key);
        }
        finally
        {
            _rwLock.ExitReadLock();
        }
    }

    /// <summary>
    /// 保存配置到磁盘（原子写入 + 自动备份）
    /// </summary>
    public void Save()
    {
        // 防止多个线程同时保存（性能优化）
        if (Interlocked.CompareExchange(ref _saveInProgress, 1, 0) != 0)
        {
            return; // 已有保存任务在执行，跳过
        }

        try
        {
            SaveInternal();
        }
        finally
        {
            Interlocked.Exchange(ref _saveInProgress, 0);
        }
    }

    private void SaveInternal()
    {
        _rwLock.EnterReadLock();
        Dictionary<string, object> snapshot;
        try
        {
            // 快照当前数据（减少锁持有时间）
            snapshot = new Dictionary<string, object>(_data, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _rwLock.ExitReadLock();
        }

        // 序列化为JSON
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        string json = JsonSerializer.Serialize(snapshot, options);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);

        // 加密
        byte[] encryptedData = EncryptData(jsonBytes);

        // 原子写入：先写临时文件，再重命名（防止写入过程中断导致文件损坏）
        string tempPath = _filePath + ".tmp";
        File.WriteAllBytes(tempPath, encryptedData);

        // 如果主文件存在，先备份
        if (File.Exists(_filePath))
        {
            File.Copy(_filePath, _backupPath, overwrite: true);
        }

        // 原子替换
        File.Move(tempPath, _filePath, overwrite: true);
    }

    private byte[] EncryptData(byte[] plainData)
    {
        // 如果启用了商业化加密，先使用商业化加密
        if (_isCommercialEncryptionEnabled && _commercialEncryptFunc != null)
        {
            plainData = _commercialEncryptFunc(plainData);
        }

        // 使用AES-256-GCM加密（更安全，带身份验证）
        using var aes = new AesGcm(_encryptionKey);
        
        // 生成随机Nonce（12字节推荐）
        byte[] nonce = new byte[AesGcm.NonceByteSizes.MaxSize];
        RandomNumberGenerator.Fill(nonce);
        
        // 准备输出缓冲区
        byte[] ciphertext = new byte[plainData.Length];
        byte[] tag = new byte[AesGcm.TagByteSizes.MaxSize];
        
        // 加密
        aes.Encrypt(nonce, plainData, ciphertext, tag);
        
        // 组合：Nonce(12) + Tag(16) + Ciphertext
        byte[] result = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, result, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, result, nonce.Length + tag.Length, ciphertext.Length);
        
        return result;
    }

    private byte[] DecryptData(byte[] encryptedData)
    {
        const int nonceSize = 12;
        const int tagSize = 16;
        
        // 提取Nonce、Tag和Ciphertext
        byte[] nonce = new byte[nonceSize];
        byte[] tag = new byte[tagSize];
        byte[] ciphertext = new byte[encryptedData.Length - nonceSize - tagSize];
        
        Buffer.BlockCopy(encryptedData, 0, nonce, 0, nonceSize);
        Buffer.BlockCopy(encryptedData, nonceSize, tag, 0, tagSize);
        Buffer.BlockCopy(encryptedData, nonceSize + tagSize, ciphertext, 0, ciphertext.Length);
        
        // 解密
        using var aes = new AesGcm(_encryptionKey);
        byte[] plainData = new byte[ciphertext.Length];
        aes.Decrypt(nonce, ciphertext, tag, plainData);
        
        // 如果启用了商业化加密，再使用商业化解密
        if (_isCommercialEncryptionEnabled && _commercialDecryptFunc != null)
        {
            plainData = _commercialDecryptFunc(plainData);
        }
        
        return plainData;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        
        // 确保最后一次保存完成
        Save();
        
        _rwLock.Dispose();
    }
}
