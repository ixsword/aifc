namespace ControlCenter.Models;

/// <summary>
/// EA任务账号 - 用于执行游戏任务
/// </summary>
public class EATaskAccount : System.ComponentModel.INotifyPropertyChanged
{
    private TaskAccountStatus _status;
    private string? _currentHostId;
    
    public int Id { get; set; }
    
    /// <summary>
    /// Steam垫子号（配套使用）
    /// </summary>
    public string SteamAccount { get; set; } = string.Empty;
    
    /// <summary>
    /// Steam密码
    /// </summary>
    public string SteamPassword { get; set; } = string.Empty;
    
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
    /// 账号状态
    /// </summary>
    public TaskAccountStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }
    
    /// <summary>
    /// 状态文本（中文）
    /// </summary>
    public string StatusText => Status switch
    {
        TaskAccountStatus.Idle => "空闲",
        TaskAccountStatus.Running => "任务中",
        TaskAccountStatus.Completed => "任务完成",
        TaskAccountStatus.Error => "异常",
        _ => "未知"
    };
    
    /// <summary>
    /// 当前执行的主机ID
    /// </summary>
    public string? CurrentHostId
    {
        get => _currentHostId;
        set
        {
            if (_currentHostId != value)
            {
                _currentHostId = value;
                OnPropertyChanged(nameof(CurrentHostId));
            }
        }
    }
    
    /// <summary>
    /// 任务开始时间
    /// </summary>
    public DateTime? TaskStartTime { get; set; }
    
    /// <summary>
    /// 任务完成时间
    /// </summary>
    public DateTime? TaskCompleteTime { get; set; }
    
    /// <summary>
    /// 错误信息
    /// </summary>
    public string? ErrorMessage { get; set; }
    
    /// <summary>
    /// 备注
    /// </summary>
    public string? Notes { get; set; }
    
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    
    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// 任务账号状态
/// </summary>
public enum TaskAccountStatus
{
    /// <summary>
    /// 空闲（未启动任务）
    /// </summary>
    Idle,
    
    /// <summary>
    /// 任务中
    /// </summary>
    Running,
    
    /// <summary>
    /// 任务完成
    /// </summary>
    Completed,
    
    /// <summary>
    /// 异常
    /// </summary>
    Error
}

