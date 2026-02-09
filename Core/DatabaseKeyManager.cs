using System;
using System.Security.Cryptography;
using System.Text;

namespace ControlCenter.Core
{
    /// <summary>
    /// 数据库加密密钥管理器
    /// 直接使用版本密钥（不再使用机器码）
    /// </summary>
    public static class DatabaseKeyManager
    {
        /// <summary>
        /// 获取数据库加密密钥（直接使用版本密钥）
        /// </summary>
        /// <returns>32字节（256位）AES密钥</returns>
        public static byte[] GetDatabaseKey()
        {
            try
            {
                // 直接使用版本密钥派生（不再使用机器码）
                using var sha256 = SHA256.Create();
                return sha256.ComputeHash(Encoding.UTF8.GetBytes(BuiltInKeys.VersionKey + "DatabaseKey"));
            }
            catch (Exception ex)
            {
                throw new Exception("生成数据库加密密钥失败", ex);
            }
        }

        /// <summary>
        /// 验证密钥是否有效（用于测试）
        /// </summary>
        public static bool ValidateKey(byte[] key)
        {
            if (key == null) return false;
            if (key.Length != 32) return false; // AES-256需要32字节
            
            // 检查密钥是否全为0（无效）
            var allZero = true;
            foreach (var b in key)
            {
                if (b != 0)
                {
                    allZero = false;
                    break;
                }
            }
            
            return !allZero;
        }

        /// <summary>
        /// 生成新的随机密钥（用于测试或特殊场景）
        /// </summary>
        public static byte[] GenerateRandomKey()
        {
            var key = new byte[32];
            RandomNumberGenerator.Fill(key);
            return key;
        }
    }
}

