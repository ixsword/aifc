namespace ControlCenter.Models;

/// <summary>
/// EA授权账号 - 用于获取授权并缓存（类似Steam维护账号）
/// </summary>
public class EAAuthAccount
{
    public int Id { get; set; }
    
    /// <summary>
    /// EA账号（邮箱）
    /// </summary>
    public string EaAccount { get; set; } = string.Empty;
    
    /// <summary>
    /// EA密码
    /// </summary>
    public string EaPassword { get; set; } = string.Empty;
    
    /// <summary>
    /// EA用户名（可选）
    /// </summary>
    public string? EaUsername { get; set; }
    
    /// <summary>
    /// EA Key（2FA密钥，可选）
    /// </summary>
    public string? EaKey { get; set; }
    
    /// <summary>
    /// 是否启用
    /// </summary>
    public bool IsActive { get; set; } = true;
    
    /// <summary>
    /// 最后使用时间
    /// </summary>
    public DateTime LastUsed { get; set; }
    
    /// <summary>
    /// 使用次数
    /// </summary>
    public int UsageCount { get; set; }
    
    /// <summary>
    /// 备注
    /// </summary>
    public string? Notes { get; set; }
}

