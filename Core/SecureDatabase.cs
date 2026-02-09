using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ControlCenter.Core
{
    /// <summary>
    /// 安全数据库管理器
    /// 使用AES-256加密 + 内存数据库，避免明文数据暴露
    /// </summary>
    public class SecureDatabase : IDisposable
    {
        private SqliteConnection? _connection;
        private readonly string _encryptedDbPath;
        private readonly byte[] _encryptionKey;
        private bool _disposed = false;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="encryptedDbPath">加密数据库文件路径</param>
        /// <param name="encryptionKey">加密密钥（32字节，256位）</param>
        public SecureDatabase(string encryptedDbPath, byte[] encryptionKey)
        {
            if (encryptionKey == null || encryptionKey.Length != 32)
            {
                throw new ArgumentException("加密密钥必须为32字节（256位）", nameof(encryptionKey));
            }

            _encryptedDbPath = encryptedDbPath;
            _encryptionKey = encryptionKey;
        }

        /// <summary>
        /// 获取数据库连接（内存数据库，不写入磁盘）
        /// </summary>
        public SqliteConnection GetConnection()
        {
            if (_connection != null)
            {
                return _connection;
            }

            // 创建内存数据库连接
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            // 如果加密文件存在，解密并加载到内存
            if (File.Exists(_encryptedDbPath))
            {
                LoadEncryptedDatabase();
            }
            else
            {
                // 首次使用，初始化数据库结构
                InitializeDatabaseSchema();
            }

            return _connection;
        }

        /// <summary>
        /// 保存数据库（加密后写入磁盘）
        /// </summary>
        public void Save()
        {
            if (_connection == null || _connection.State != System.Data.ConnectionState.Open)
            {
                throw new InvalidOperationException("数据库连接未打开");
            }

            try
            {
                // 1. 将内存数据库备份到临时内存流
                using var memoryStream = new MemoryStream();
                BackupDatabaseToStream(_connection, memoryStream);

                // 2. 加密数据库内容
                var plainBytes = memoryStream.ToArray();
                var encryptedBytes = EncryptDatabase(plainBytes);

                // 3. 原子性写入加密文件（先写临时文件，再替换）
                var tempPath = _encryptedDbPath + ".tmp";
                File.WriteAllBytes(tempPath, encryptedBytes);

                // 4. 替换旧文件（原子操作，避免写入失败导致数据丢失）
                if (File.Exists(_encryptedDbPath))
                {
                    var backupPath = _encryptedDbPath + ".bak";
                    File.Copy(_encryptedDbPath, backupPath, true);
                    File.Delete(_encryptedDbPath);
                }
                File.Move(tempPath, _encryptedDbPath);

                // 清理内存中的明文数据
                Array.Clear(plainBytes, 0, plainBytes.Length);
            }
            catch (Exception ex)
            {
                throw new Exception("保存数据库失败", ex);
            }
        }

        /// <summary>
        /// 加载加密数据库到内存
        /// </summary>
        private void LoadEncryptedDatabase()
        {
            try
            {
                // 1. 读取加密文件
                var encryptedBytes = File.ReadAllBytes(_encryptedDbPath);

                // 2. 解密数据库内容
                var decryptedBytes = DecryptDatabase(encryptedBytes);

                // 3. 从字节数组恢复数据库到内存
                using var memoryStream = new MemoryStream(decryptedBytes);
                RestoreDatabaseFromStream(_connection!, memoryStream);

                // 4. 立即清理内存中的明文数据（降低被内存扫描的风险）
                Array.Clear(decryptedBytes, 0, decryptedBytes.Length);
                Array.Clear(encryptedBytes, 0, encryptedBytes.Length);
            }
            catch (CryptographicException ex)
            {
                throw new Exception("数据库解密失败，密钥可能不正确", ex);
            }
            catch (Exception ex)
            {
                throw new Exception("加载数据库失败", ex);
            }
        }

        /// <summary>
        /// 加密数据库（AES-256-GCM）
        /// </summary>
        private byte[] EncryptDatabase(byte[] plainBytes)
        {
            using var aes = new AesGcm(_encryptionKey);
            
            // 生成随机Nonce（12字节，推荐长度）
            var nonce = new byte[AesGcm.NonceByteSizes.MaxSize];
            RandomNumberGenerator.Fill(nonce);

            // 分配密文缓冲区（明文长度 + 认证标签16字节）
            var cipherBytes = new byte[plainBytes.Length];
            var tag = new byte[AesGcm.TagByteSizes.MaxSize]; // 16字节

            // 加密
            aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

            // 格式：[Nonce 12字节][Tag 16字节][Cipher 数据]
            var result = new byte[nonce.Length + tag.Length + cipherBytes.Length];
            Buffer.BlockCopy(nonce, 0, result, 0, nonce.Length);
            Buffer.BlockCopy(tag, 0, result, nonce.Length, tag.Length);
            Buffer.BlockCopy(cipherBytes, 0, result, nonce.Length + tag.Length, cipherBytes.Length);

            return result;
        }

        /// <summary>
        /// 解密数据库（AES-256-GCM）
        /// </summary>
        private byte[] DecryptDatabase(byte[] encryptedBytes)
        {
            if (encryptedBytes.Length < AesGcm.NonceByteSizes.MaxSize + AesGcm.TagByteSizes.MaxSize)
            {
                throw new CryptographicException("加密数据格式无效");
            }

            using var aes = new AesGcm(_encryptionKey);

            // 解析格式：[Nonce 12字节][Tag 16字节][Cipher 数据]
            var nonce = new byte[AesGcm.NonceByteSizes.MaxSize];
            var tag = new byte[AesGcm.TagByteSizes.MaxSize];
            var cipherBytes = new byte[encryptedBytes.Length - nonce.Length - tag.Length];

            Buffer.BlockCopy(encryptedBytes, 0, nonce, 0, nonce.Length);
            Buffer.BlockCopy(encryptedBytes, nonce.Length, tag, 0, tag.Length);
            Buffer.BlockCopy(encryptedBytes, nonce.Length + tag.Length, cipherBytes, 0, cipherBytes.Length);

            // 解密
            var plainBytes = new byte[cipherBytes.Length];
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);

            return plainBytes;
        }

        /// <summary>
        /// 将内存数据库备份到流
        /// </summary>
        private void BackupDatabaseToStream(SqliteConnection connection, Stream stream)
        {
            // SQLite BACKUP API（通过命令备份）
            using var backupConnection = new SqliteConnection("Data Source=:memory:");
            backupConnection.Open();

            // 将主数据库内容备份到新内存数据库
            connection.BackupDatabase(backupConnection);

            // 将备份的数据库序列化到流
            // 注意：这里需要使用SQLite的序列化功能
            // SQLite 3.27.0+ 支持 VACUUM INTO 命令
            using var command = connection.CreateCommand();
            command.CommandText = "VACUUM INTO @path";
            command.Parameters.AddWithValue("@path", ":memory:");
            
            // 由于SQLite不支持直接VACUUM到流，我们使用替代方案
            // 创建临时内存文件系统数据库，然后读取字节
            SerializeDatabaseToStream(connection, stream);
        }

        /// <summary>
        /// 从流恢复数据库到内存连接
        /// </summary>
        private void RestoreDatabaseFromStream(SqliteConnection connection, Stream stream)
        {
            // 使用SQLite的反序列化功能
            DeserializeDatabaseFromStream(connection, stream);
        }

        /// <summary>
        /// 序列化数据库到流（自定义实现）
        /// </summary>
        private void SerializeDatabaseToStream(SqliteConnection connection, Stream stream)
        {
            using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true);
            
            // 写入Schema
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var sql = reader.GetString(0);
                    writer.WriteLine(sql + ";");
                }
            } // cmd 和 reader 在这里自动关闭
            
            // 获取所有表名
            var tables = new System.Collections.Generic.List<string>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
                using var tableReader = cmd.ExecuteReader();
                while (tableReader.Read())
                {
                    tables.Add(tableReader.GetString(0));
                }
            } // cmd 和 tableReader 在这里自动关闭
            
            // 写入每个表的数据
            foreach (var table in tables)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = $"SELECT * FROM {table}";
                using var dataReader = cmd.ExecuteReader();
                
                while (dataReader.Read())
                {
                    var values = new object[dataReader.FieldCount];
                    dataReader.GetValues(values);
                    
                    // 正确处理 SQL 值：NULL、数字、字符串
                    var formattedValues = values.Select(v =>
                    {
                        if (v == null || v == DBNull.Value)
                            return "NULL";
                        if (v is string str)
                            return $"'{str.Replace("'", "''")}'";  // 转义单引号
                        if (v is bool b)
                            return b ? "1" : "0";
                        if (v is DateTime dt)
                            return $"'{dt:yyyy-MM-dd HH:mm:ss}'";
                        return v.ToString();  // 数字直接返回
                    });
                    
                    var insertSql = $"INSERT INTO {table} VALUES ({string.Join(",", formattedValues)});";
                    writer.WriteLine(insertSql);
                }
            } // 每次循环的 cmd 和 dataReader 都会自动关闭
            
            writer.Flush();
        }

        /// <summary>
        /// 从流反序列化数据库
        /// </summary>
        private void DeserializeDatabaseFromStream(SqliteConnection connection, Stream stream)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var allSql = reader.ReadToEnd();
            
            // 按分号分割 SQL 语句
            var statements = allSql.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            
            using var transaction = connection.BeginTransaction();
            try
            {
                foreach (var statement in statements)
                {
                    var trimmedSql = statement.Trim();
                    if (string.IsNullOrWhiteSpace(trimmedSql)) continue;
                    
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = trimmedSql;
                    cmd.ExecuteNonQuery();
                }
                
                transaction.Commit();
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        /// <summary>
        /// 初始化数据库结构（首次使用）
        /// </summary>
        private void InitializeDatabaseSchema()
        {
            using var command = _connection!.CreateCommand();
            
            // 任务账号表
            command.CommandText = @"
                CREATE TABLE IF NOT EXISTS TaskAccount (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SteamAccount TEXT NOT NULL,
                    SteamPassword TEXT NOT NULL,
                    EaAccount TEXT NOT NULL,
                    EaPassword TEXT NOT NULL,
                    EaKey TEXT,
                    Status TEXT DEFAULT 'pending',
                    RemoteHost TEXT,
                    TaskStartTime TEXT,
                    TaskCompleteTime TEXT,
                    ErrorMessage TEXT,
                    Notes TEXT,
                    CreatedAt TEXT DEFAULT CURRENT_TIMESTAMP,
                    UpdatedAt TEXT DEFAULT CURRENT_TIMESTAMP
                );

                -- EA授权账号表
                CREATE TABLE IF NOT EXISTS EAAuthAccount (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    EaAccount TEXT NOT NULL UNIQUE,
                    EaPassword TEXT NOT NULL,
                    EaKey TEXT,
                    IsActive INTEGER DEFAULT 1,
                    CreatedAt TEXT DEFAULT CURRENT_TIMESTAMP,
                    UpdatedAt TEXT DEFAULT CURRENT_TIMESTAMP
                );

                -- Steam账号表
                CREATE TABLE IF NOT EXISTS SteamAccount (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SteamAccount TEXT NOT NULL UNIQUE,
                    SteamPassword TEXT NOT NULL,
                    Status TEXT DEFAULT 'active',
                    LastUsed TEXT,
                    Notes TEXT,
                    CreatedAt TEXT DEFAULT CURRENT_TIMESTAMP,
                    UpdatedAt TEXT DEFAULT CURRENT_TIMESTAMP
                );

                -- 主机信息表
                CREATE TABLE IF NOT EXISTS HostInfo (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    HostId TEXT NOT NULL UNIQUE,
                    HostName TEXT,
                    IpAddress TEXT,
                    Port INTEGER,
                    Status TEXT DEFAULT 'offline',
                    LastHeartbeat TEXT,
                    CreatedAt TEXT DEFAULT CURRENT_TIMESTAMP,
                    UpdatedAt TEXT DEFAULT CURRENT_TIMESTAMP
                );

                -- EA授权缓存表
                CREATE TABLE IF NOT EXISTS EAAuthorization (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    EaAccount TEXT NOT NULL UNIQUE,
                    EaPassword TEXT,
                    EaKey TEXT,
                    Remid TEXT,
                    Sid TEXT,
                    AccessToken TEXT,
                    OriginSessionKey TEXT,
                    PlayerName TEXT,
                    UserId TEXT,
                    PersonaId TEXT,
                    TokenTime TEXT,
                    CreatedAt TEXT DEFAULT CURRENT_TIMESTAMP,
                    UpdatedAt TEXT DEFAULT CURRENT_TIMESTAMP
                );

                -- 创建索引
                CREATE INDEX IF NOT EXISTS idx_task_account_status ON TaskAccount(Status);
                CREATE INDEX IF NOT EXISTS idx_ea_auth_account ON EAAuthAccount(EaAccount);
                CREATE INDEX IF NOT EXISTS idx_steam_account ON SteamAccount(SteamAccount);
                CREATE INDEX IF NOT EXISTS idx_host_id ON HostInfo(HostId);
            ";
            
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;

            // 关闭连接前保存数据
            if (_connection != null && _connection.State == System.Data.ConnectionState.Open)
            {
                try
                {
                    Save();
                }
                catch
                {
                    // 保存失败不影响关闭
                }

                _connection.Close();
                _connection.Dispose();
            }

            // 清理加密密钥（降低内存泄露风险）
            if (_encryptionKey != null)
            {
                Array.Clear(_encryptionKey, 0, _encryptionKey.Length);
            }

            _disposed = true;
        }
    }
}

