namespace ControlCenter.Models;

/// <summary>
/// Agent主机信息
/// </summary>
public class AgentHost : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;
    private HostStatus _status;
    private string? _currentTask;
    private string _name = string.Empty;
    private string _ipAddress = string.Empty;
    private DateTime _lastHeartbeat;
    
    public string Id { get; set; } = Guid.NewGuid().ToString();
    
    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged(nameof(Name));
            }
        }
    }
    
    public string IpAddress
    {
        get => _ipAddress;
        set
        {
            if (_ipAddress != value)
            {
                _ipAddress = value;
                OnPropertyChanged(nameof(IpAddress));
            }
        }
    }
    
    public int Port { get; set; } = 8888;
    
    public HostStatus Status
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
    /// 最后心跳时间
    /// </summary>
    public DateTime LastHeartbeat
    {
        get => _lastHeartbeat;
        set
        {
            if (_lastHeartbeat != value)
            {
                _lastHeartbeat = value;
                OnPropertyChanged(nameof(LastHeartbeat));
            }
        }
    }
    
    public string? GameInstallPath { get; set; }
    public string? SteamPath { get; set; }
    public bool IsBusy { get; set; }
    
    public string? CurrentTask
    {
        get => _currentTask;
        set
        {
            if (_currentTask != value)
            {
                _currentTask = value;
                OnPropertyChanged(nameof(CurrentTask));
            }
        }
    }
    
    /// <summary>
    /// 正在执行的账号（EA账号）
    /// </summary>
    public string? CurrentAccount { get; set; }
    
    /// <summary>
    /// 是否选中（用于批量操作）
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
            }
        }
    }
    
    /// <summary>
    /// 状态文本（中文）
    /// </summary>
    public string StatusText => Status switch
    {
        HostStatus.Online => "在线",
        HostStatus.Offline => "离线",
        HostStatus.Busy => "忙碌",
        HostStatus.Error => "错误",
        _ => "未知"
    };
    
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    
    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// 主机状态
/// </summary>
public enum HostStatus
{
    Online,
    Offline,
    Busy,
    Error
}

