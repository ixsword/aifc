namespace ControlCenter.Core;

/// <summary>
/// 版本信息
/// </summary>
public static class VersionInfo
{
    /// <summary>
    /// 当前版本号（格式：主版本.次版本.修订版本.构建号）
    /// </summary>
    public const string CurrentVersion = "1.0.0.0";
    
    /// <summary>
    /// 应用名称
    /// </summary>
    public const string AppName = "ControlCenter";
    
    /// <summary>
    /// 更新服务器URL（从配置读取或使用默认值）
    /// </summary>
    public static string GetUpdateServerUrl(SecureConfig? secureConfig = null)
    {
        // 优先从配置读取
        if (secureConfig != null)
        {
            var url = secureConfig.GetSecureValue("UpdateServerUrl");
            if (!string.IsNullOrEmpty(url))
            {
                return url;
            }
        }
        
        // 默认值
        return "http://update-server:8080/api/update";
    }
}

