namespace ControlCenter.Models;

/// <summary>
/// 更新信息
/// </summary>
public class UpdateInfo
{
    public bool HasUpdate { get; set; }
    public string LatestVersion { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string FileHash { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public bool ForceUpdate { get; set; }
}

