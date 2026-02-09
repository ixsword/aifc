namespace ControlCenter.Core;

/// <summary>
/// 安全配置接口 - 用于统一配置管理
/// </summary>
public interface ISecureConfig
{
    T Get<T>(string key, T defaultValue = default!);
    void Set<T>(string key, T value);
}

