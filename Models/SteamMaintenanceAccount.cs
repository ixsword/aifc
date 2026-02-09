namespace ControlCenter.Models;

/// <summary>
/// Steam维护账号 - 用于游戏安装和更新
/// </summary>
public class SteamMaintenanceAccount
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime LastUsed { get; set; }
    public int UsageCount { get; set; }
    public string? Notes { get; set; }
}

