namespace ControlCenter.Core;

/// <summary>
/// 内置密钥 - 与Agent.Client保持完全一致
/// 由 VersionKeyManager 统一管理和更新
/// </summary>
public static class BuiltInKeys
{
    /// <summary>
    /// 版本密钥（40字符）
    /// 用途：所有加密功能（通信、日志、配置、数据库）
    /// 必须与Agent.Client中的密钥完全一致
    /// 版本：v1.0.0
    /// </summary>
    public const string VersionKey = "Cnac&8%AdBtU419L#H90D&4rRZa6N5DVhTqUlvRq";
}

