using System.Collections.ObjectModel;
using System.Net.Sockets;
using System.IO;
using System.Windows;
using System.Windows.Data;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;
using ControlCenter.Communication;
using ControlCenter.Core;
using ControlCenter.Models;
using ControlCenter.Services;
using ControlCenter.UI;
using ControlCenter.Windows;

namespace ControlCenter;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly ObservableCollection<AgentHost> _hosts = new();
    private readonly Services.DatabaseService? _databaseService;
    private readonly SteamMaintenanceAccountService _steamAccountService;
    private readonly EATaskAccountService _eaTaskAccountService;
    private readonly EAAuthAccountService _eaAuthAccountService;
    private readonly GameInstallService _gameInstallService;
    private readonly EncryptedTcpServer? _tcpServer;
    private readonly Core.SecureConfig? _secureConfig;
    private readonly Core.SecureLogger? _secureLogger;
    private readonly Services.UpdateService? _updateService;
    private readonly Services.MessageHandlerService _messageHandler; // ✅ 新增消息处理器
    private readonly Dictionary<string, TcpClient> _agentConnections = new(); // agentId -> TcpClient
    private readonly Dictionary<string, NetworkStream> _agentStreams = new(); // agentId -> NetworkStream
    private TrayIcon? _trayIcon;
    public Windows.ScreenWallWindow? ScreenWallWindow { get; set; } // ✅ 改为 public 属性
    
    // ✅ 添加集合锁对象，彻底解决线程安全问题
    private readonly object _hostsLock = new object();
    private readonly object _accountsLock = new object();
    
    // ✅ 全局任务状态管理器（替代事件回调）
    private readonly Core.TaskStateManager _taskState = Core.TaskStateManager.Instance;
    
    // 屏幕墙事件
    public event Action<string, byte[], int, int>? ScreenFrameReceived;  // hostId, imageData, width, height
    public event Action<string, string, bool>? AgentStatusChanged;  // hostId, status, isOnline

    public MainWindow(Services.DatabaseService? databaseService = null, Core.SecureLogger? secureLogger = null)
    {
        InitializeComponent();
        
        // ✅ 启用集合同步 - 彻底解决 CollectionView 线程错误
        BindingOperations.EnableCollectionSynchronization(_hosts, _hostsLock);
        
        // 初始化日志系统
        _secureLogger = secureLogger ?? new Core.SecureLogger("logs");
        _secureLogger.Log(Core.LogLevel.Info, "System", "MainWindow 初始化中...");
        
        // 初始化消息处理器
        _messageHandler = new Services.MessageHandlerService(_secureLogger);
        SubscribeToMessageEvents();
        
        // 初始化安全配置
        _secureConfig = new Core.SecureConfig("config.db");
        
        // 初始化数据库服务（如果未提供则创建）
        if (databaseService == null)
        {
            try
            {
                var dbKey = Core.DatabaseKeyManager.GetDatabaseKey();
                _databaseService = new Services.DatabaseService("control.db", dbKey);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"初始化数据库失败: {ex.Message}\n\n某些功能可能不可用。", 
                    "警告", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else
        {
            _databaseService = databaseService;
        }
        
        // 初始化服务（传递数据库服务）
        _steamAccountService = _databaseService != null 
            ? new SteamMaintenanceAccountService(_databaseService) 
            : new SteamMaintenanceAccountService(new Services.DatabaseService("control.db", Core.DatabaseKeyManager.GetDatabaseKey()));
        _eaTaskAccountService = _databaseService != null 
            ? new EATaskAccountService(_databaseService) 
            : new EATaskAccountService(new Services.DatabaseService("control.db", Core.DatabaseKeyManager.GetDatabaseKey()));
        _eaAuthAccountService = _databaseService != null 
            ? new EAAuthAccountService(_databaseService) 
            : new EAAuthAccountService(new Services.DatabaseService("control.db", Core.DatabaseKeyManager.GetDatabaseKey()));
        _gameInstallService = new GameInstallService(_steamAccountService);
        _updateService = new Services.UpdateService(_secureConfig);
        
        // 订阅更新可用事件（手动更新模式）
        _updateService.UpdateAvailable += OnUpdateAvailable;
        
        // 启动后台更新检查
        _updateService.StartBackgroundCheck();
        
        // 初始化TCP服务器
        _tcpServer = new EncryptedTcpServer(BuiltInKeys.VersionKey);
        _tcpServer.AgentConnected += OnAgentConnected;
        _tcpServer.AgentDisconnected += OnAgentDisconnected;
        _tcpServer.MessageReceived += OnMessageReceived;
        
        // 启动服务器
        _tcpServer.Start(8888);
        
        // 初始化UI
        HostDataGrid.ItemsSource = _hosts;
        EAAccountDataGrid.ItemsSource = _eaTaskAccountService.Accounts;
        
        // ✅ 为EA账号集合也启用同步
        BindingOperations.EnableCollectionSynchronization(_eaTaskAccountService.Accounts, _accountsLock);
        
        // 加载设置
        LoadSettings();
        
        // 加载主机列表
        LoadHostList();
        
        // 启动时重置异常状态的账号
        ResetAbnormalAccountStatusOnStartup();
        
        // 创建托盘图标
        _trayIcon = new TrayIcon(this);
        
        // 主窗口关闭时隐藏到托盘
        Closing += MainWindow_Closing;
        
        AddLog("系统", "Control Center 已启动，监听端口 8888", LogLevel.Info);
    }
    
    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 取消关闭，隐藏到托盘
        e.Cancel = true;
        Hide();
    }
    
    /// <summary>
    /// 更新可用事件处理（手动更新模式）
    /// </summary>
    private void OnUpdateAvailable(Models.UpdateInfo updateInfo)
    {
        // 在UI线程中显示更新提示
        Dispatcher.Invoke(() =>
        {
            var message = $"发现新版本: {updateInfo.LatestVersion}\n\n";
            if (!string.IsNullOrEmpty(updateInfo.ReleaseNotes))
            {
                message += $"更新说明:\n{updateInfo.ReleaseNotes}\n\n";
            }
            message += "是否立即更新？";
            
            var result = MessageBox.Show(
                message,
                "发现新版本",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information
            );
            
            if (result == MessageBoxResult.Yes)
            {
                // 用户确认更新，开始下载并应用
                AddLog("更新", $"用户确认更新，开始下载新版本: {updateInfo.LatestVersion}", LogLevel.Info);
                _ = Task.Run(async () =>
                {
                    await DownloadAndApplyUpdateAsync(updateInfo);
                });
            }
        });
    }
    
    /// <summary>
    /// 下载并应用更新
    /// </summary>
    private async Task DownloadAndApplyUpdateAsync(Models.UpdateInfo updateInfo)
    {
        if (_updateService == null) return;
        
        try
        {
            var progress = new Progress<double>(percent =>
            {
                Dispatcher.Invoke(() =>
                {
                    AddLog("更新", $"下载进度: {percent:F2}%", LogLevel.Info);
                });
            });
            
            var updateFile = await _updateService.DownloadUpdateAsync(updateInfo, progress);
            if (updateFile != null)
            {
                Dispatcher.Invoke(() =>
                {
                    AddLog("更新", "更新文件下载完成，准备应用更新", LogLevel.Info);
                });
                
                _updateService.ApplyUpdate(updateFile);
                
                await Task.Delay(2000);
                Dispatcher.Invoke(() => Application.Current.Shutdown());
            }
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() =>
            {
                AddLog("更新", $"更新失败: {ex.Message}", LogLevel.Error);
            });
        }
    }
    
    /// <summary>
    /// 启动时重置异常状态的账号
    /// </summary>
    private void ResetAbnormalAccountStatusOnStartup()
    {
        try
        {
            // ✅ 确保在UI线程中执行
            Dispatcher.Invoke(() =>
            {
                int resetCount = 0;
                foreach (var account in _eaTaskAccountService.Accounts)
                {
                    // 如果账号状态是 Running，说明程序异常退出时任务未完成
                    if (account.Status == TaskAccountStatus.Running)
                    {
                        account.Status = TaskAccountStatus.Error;
                        account.ErrorMessage = "程序重启，任务状态异常";
                        account.CurrentHostId = null;
                        _eaTaskAccountService.UpdateAccount(account);
                        resetCount++;
                    }
                }
                
                if (resetCount > 0)
                {
                    _eaTaskAccountService.RefreshAccounts();
                    AddLog("启动", $"已自动修复 {resetCount} 个异常状态的账号", LogLevel.Info);
                }
            });
        }
        catch (Exception ex)
        {
            AddLog("启动", $"重置异常状态失败: {ex.Message}", LogLevel.Error);
        }
    }
    
    /// <summary>
    /// 加载设置
    /// </summary>
    private void LoadSettings()
    {
        try
        {
            // 获取更新地址（已自动解密）
            var updateUrl = _secureConfig?.GetSecureValue("UpdateServerUrl");
            
            // 如果解密失败或为空，使用默认值
            // 判断是否为Base64密文（解密失败的情况）
            if (string.IsNullOrEmpty(updateUrl) || IsBase64String(updateUrl))
            {
                updateUrl = "http://127.0.0.1:8080/api/update";
                AddLog("设置", "更新地址解密失败或为空，使用默认值", LogLevel.Warn);
            }
            
            UpdateServerUrlTextBox.Text = updateUrl;
            
            // 加载自动更新设置（默认true）
            var autoUpdate = _secureConfig?.GetSecureValue("AutoUpdate");
            AutoUpdateCheckBox.IsChecked = autoUpdate != "false";
            
            // 加载EA授权缓存设置
            var enableEAAuthCache = _secureConfig?.GetSecureValue("EnableEAAuthCache", "ea");
            if (enableEAAuthCache != null)
            {
                EnableEAAuthCacheCheckBox.IsChecked = enableEAAuthCache == "true";
            }
        }
        catch (Exception ex)
        {
            AddLog("设置", $"加载设置失败: {ex.Message}", LogLevel.Error);
        }
    }
    
    /// <summary>
    /// 加载主机列表
    /// </summary>
    private void LoadHostList()
    {
        try
        {
            var hostsJson = _secureConfig?.GetSecureValue("HostList");
            if (!string.IsNullOrEmpty(hostsJson))
            {
                var hosts = System.Text.Json.JsonSerializer.Deserialize<List<AgentHost>>(hostsJson);
                if (hosts != null)
                {
                    foreach (var host in hosts)
                    {
                        // 加载的主机默认为离线状态
                        host.Status = HostStatus.Offline;
                        host.IsBusy = false;
                        host.CurrentTask = null;
                        _hosts.Add(host);
                    }
                    AddLog("系统", $"已加载 {hosts.Count} 个主机", LogLevel.Info);
                }
            }
        }
        catch (Exception ex)
        {
            AddLog("系统", $"加载主机列表失败: {ex.Message}", LogLevel.Error);
        }
    }
    
    /// <summary>
    /// 保存主机列表
    /// </summary>
    private void SaveHostList()
    {
        try
        {
            var hostsJson = System.Text.Json.JsonSerializer.Serialize(_hosts.ToList());
            _secureConfig?.SetSecureValue("HostList", hostsJson);
            AddLog("系统", $"已保存 {_hosts.Count} 个主机", LogLevel.Info);
        }
        catch (Exception ex)
        {
            AddLog("系统", $"保存主机列表失败: {ex.Message}", LogLevel.Error);
        }
    }
    
    /// <summary>
    /// 判断字符串是否为Base64格式（用于检测密文）
    /// </summary>
    private bool IsBase64String(string str)
    {
        if (string.IsNullOrEmpty(str)) return false;
        
        // Base64字符串长度必须是4的倍数
        if (str.Length % 4 != 0) return false;
        
        // Base64只包含A-Z, a-z, 0-9, +, /, =
        foreach (char c in str)
        {
            if (!char.IsLetterOrDigit(c) && c != '+' && c != '/' && c != '=')
            {
                return false;
            }
        }
        
        // 如果字符串看起来像URL（包含://），则不是Base64
        if (str.Contains("://"))
        {
            return false;
        }
        
        return true;
    }
    
    /// <summary>
    /// 获取在线主机列表（用于屏幕墙）
    /// </summary>
    public List<AgentHost> GetOnlineHosts()
    {
        // ✅ 返回所有状态为Online的主机（不管是否IsBusy）
        // Status表示连接状态，IsBusy表示是否在执行任务
        return _hosts.Where(h => h.Status == HostStatus.Online).ToList();
    }
    
    /// <summary>
    /// 发送启动屏幕推流命令
    /// </summary>
    public async void SendStartScreenStreamCommand(string hostId, int intervalMs, int quality)
    {
        if (!_agentConnections.ContainsKey(hostId))
            return;

        try
        {
            var stream = _agentStreams[hostId];
            var data = new Dictionary<string, object>
            {
                ["intervalMs"] = intervalMs,
                ["quality"] = quality
            };
            
            var message = Communication.ControlProtocol.CreateMessage(
                Communication.ControlProtocol.CommandType.StartScreenStream, 
                data);
            
            await _tcpServer!.SendMessageAsync(stream, message);
            AddLog("屏幕墙", $"已发送启动推流命令到 {hostId} (间隔:{intervalMs}ms, 质量:{quality})", LogLevel.Info);
        }
        catch (Exception ex)
        {
            AddLog("屏幕墙", $"发送启动推流命令失败: {ex.Message}", LogLevel.Error);
        }
    }
    
    /// <summary>
    /// 发送停止屏幕推流命令
    /// </summary>
    public async void SendStopScreenStreamCommand(string hostId)
    {
        if (!_agentConnections.ContainsKey(hostId))
            return;

        try
        {
            var stream = _agentStreams[hostId];
            var message = Communication.ControlProtocol.CreateMessage(
                Communication.ControlProtocol.CommandType.StopScreenStream, 
                new Dictionary<string, object>());
            
            await _tcpServer!.SendMessageAsync(stream, message);
            AddLog("屏幕墙", $"已发送停止推流命令到 {hostId}", LogLevel.Info);
        }
        catch (Exception ex)
        {
            AddLog("屏幕墙", $"发送停止推流命令失败: {ex.Message}", LogLevel.Error);
        }
    }

    private void ScreenWall_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // ✅ 检查窗口是否存在且可见
            if (ScreenWallWindow != null && ScreenWallWindow.IsVisible)
            {
                // 窗口已打开，激活它
                ScreenWallWindow.Activate();
                AddLog("屏幕墙", "屏幕墙窗口已激活", LogLevel.Info);
                return;
            }
            
            // ✅ 创建新窗口
            ScreenWallWindow = new Windows.ScreenWallWindow(this);
            
            // ✅ 订阅窗口关闭事件，清理引用
            ScreenWallWindow.Closed += (s, args) =>
            {
                ScreenWallWindow = null;
                AddLog("屏幕墙", "屏幕墙窗口已关闭", LogLevel.Info);
            };
            
            ScreenWallWindow.Show();
            AddLog("屏幕墙", "屏幕墙窗口已打开", LogLevel.Info);
        }
        catch (Exception ex)
        {
            AddLog("屏幕墙", $"打开屏幕墙窗口失败: {ex.Message}", LogLevel.Error);
            MessageBox.Show($"打开屏幕墙窗口失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SteamMaintenanceButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new SteamMaintenanceWindow(_steamAccountService)
        {
            Owner = this
        };
        window.ShowDialog();
    }
    
    private void EAAuthAccountButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new Windows.EAAuthAccountWindow(_eaAuthAccountService)
        {
            Owner = this
        };
        window.ShowDialog();
    }

    #region 顶部快捷按钮
    
    private void RefreshHosts_Click(object sender, RoutedEventArgs e)
    {
        // ✅ 刷新主机列表（必须在UI线程中）
        Dispatcher.Invoke(() =>
        {
            foreach (var host in _hosts)
            {
                if (!_agentConnections.ContainsKey(host.Id))
                {
                    host.Status = HostStatus.Offline;
                }
            }
        });
        AddLog("系统", "主机列表已刷新", LogLevel.Info);
    }
    
    private void SelectAllHosts_Click(object sender, RoutedEventArgs e)
    {
        HostDataGrid.SelectAll();
        AddLog("系统", $"已选择 {HostDataGrid.SelectedItems.Count} 台主机", LogLevel.Info);
    }
    
    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        HostDataGrid.UnselectAll();
    }
    
    #endregion
    
    #region 右键菜单事件处理
    
    private void HostDataGrid_ContextMenuOpening(object sender, RoutedEventArgs e)
    {
        // 根据选中项数量动态调整菜单项文本
        var selectedCount = HostDataGrid.SelectedItems.Count;
        if (selectedCount == 0)
        {
            // 没有选中项，可以隐藏菜单或显示提示
            // 注意：WPF的ContextMenu会自动处理，这里只是记录日志
            return;
        }
        
        // 可以在这里动态修改菜单项文本，例如：
        // if (selectedCount > 1) { menuItem.Header = $"批量安装游戏 ({selectedCount}台)"; }
        AddLog("UI", $"右键菜单：已选择 {selectedCount} 台主机", LogLevel.Debug);
    }
    
    // 游戏维护
    private async void ContextMenu_InstallGame_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("安装游戏", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.InstallGame);
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_UpdateGame_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("更新游戏", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.UpdateGame);
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_CheckGameStatus_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("检查游戏状态", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetStatus);
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    // 任务执行（自动分配账号）
    private async void ContextMenu_StartSBC_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("启动SBC任务", async (host) =>
        {
            // 获取下一个可用账号
            var account = _eaTaskAccountService.GetNextAvailableAccount();
            if (account == null)
            {
                AddLog("任务", $"主机 {host.Name} 没有可用的EA账号", LogLevel.Warn);
                return false;
            }
            
            // 设置账号状态为任务中
            _eaTaskAccountService.SetAccountRunning(account.Id, host.Id);
            host.CurrentAccount = account.EaAccount;
            
            var message = CreateTaskMessage("SBC", account);
            
            var result = await SendCommandToAgentAsync(host.Id, message);
            if (!result)
            {
                // 如果发送失败，重置账号状态
                _eaTaskAccountService.ResetAccountToIdle(account.Id);
                host.CurrentAccount = null;
            }
            
            return result;
        });
    }
    
    private async void ContextMenu_StartTest_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("启动测试任务", async (host) =>
        {
            // 获取下一个可用账号
            var account = _eaTaskAccountService.GetNextAvailableAccount();
            if (account == null)
            {
                AddLog("任务", $"主机 {host.Name} 没有可用的EA账号", LogLevel.Warn);
                return false;
            }
            
            // 设置账号状态为任务中
            _eaTaskAccountService.SetAccountRunning(account.Id, host.Id);
            host.CurrentAccount = account.EaAccount;
            
            var message = CreateTaskMessage("Test", account);
            
            var result = await SendCommandToAgentAsync(host.Id, message);
            if (!result)
            {
                // 如果发送失败，重置账号状态
                _eaTaskAccountService.ResetAccountToIdle(account.Id);
                host.CurrentAccount = null;
            }
            
            return result;
        });
    }
    
    private async void ContextMenu_StartTransfer_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("启动转会任务", async (host) =>
        {
            // 获取下一个可用账号
            var account = _eaTaskAccountService.GetNextAvailableAccount();
            if (account == null)
            {
                AddLog("任务", $"主机 {host.Name} 没有可用的EA账号", LogLevel.Warn);
                return false;
            }
            
            // 设置账号状态为任务中
            _eaTaskAccountService.SetAccountRunning(account.Id, host.Id);
            host.CurrentAccount = account.EaAccount;
            
            var message = CreateTaskMessage("Transfer", account);
            
            var result = await SendCommandToAgentAsync(host.Id, message);
            if (!result)
            {
                // 如果发送失败，重置账号状态
                _eaTaskAccountService.ResetAccountToIdle(account.Id);
                host.CurrentAccount = null;
            }
            
            return result;
        });
    }
    
    private async void ContextMenu_StopTask_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("停止任务", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.StopTask);
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    // 系统操作
    private async void ContextMenu_StartSteam_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("启动Steam", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetStatus, new Dictionary<string, object>
            {
                ["action"] = "startSteam"
            });
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_LoginSteam_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("登录Steam", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetStatus, new Dictionary<string, object>
            {
                ["action"] = "loginSteam"
            });
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_GetEAAuth_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("获取EA授权", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetStatus, new Dictionary<string, object>
            {
                ["action"] = "getEAAuth"
            });
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_StartGame_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("启动游戏", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetStatus, new Dictionary<string, object>
            {
                ["action"] = "startGame"
            });
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_GetStatus_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("获取状态", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetStatus);
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    private async void ContextMenu_GetScreenshot_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteOnSelectedHostsAsync("获取截图", async (host) =>
        {
            var message = ControlProtocol.CreateMessage(ControlProtocol.CommandType.GetScreenshot);
            return await SendCommandToAgentAsync(host.Id, message);
        });
    }
    
    /// <summary>
    /// 在选中的主机上执行操作（支持一个、多个、全部）
    /// </summary>
    private async Task ExecuteOnSelectedHostsAsync(string operationName, Func<AgentHost, Task<bool>> action)
    {
        var selectedHosts = GetSelectedHosts();
        
        if (selectedHosts.Count == 0)
        {
            // 如果没有选中，询问是否对所有在线主机执行
            var result = MessageBox.Show(
                "未选择主机，是否对所有在线主机执行此操作？",
                "确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question
            );
            
            if (result == MessageBoxResult.Yes)
            {
                selectedHosts = GetAllOnlineHosts();
            }
            else
            {
                return;
            }
        }
        
        if (selectedHosts.Count == 0)
        {
            MessageBox.Show("没有可用的主机", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        AddLog("任务", $"开始{operationName}，共 {selectedHosts.Count} 台主机", LogLevel.Info);
        
        var successCount = 0;
        var failCount = 0;
        
        foreach (var host in selectedHosts)
        {
            if (host.Status != HostStatus.Online)
            {
                AddLog("任务", $"主机 {host.Name} 不在线，跳过", LogLevel.Warn);
                failCount++;
                continue;
            }
            
            try
            {
                var success = await action(host);
                if (success)
                 {
                    successCount++;
                    // ✅ 必须在UI线程中修改主机状态
                    await Dispatcher.InvokeAsync(() =>
                    {
                        host.IsBusy = true;
                        host.CurrentTask = operationName;
                    });
                }
                else
                {
                    failCount++;
                }
            }
            catch (Exception ex)
            {
                AddLog("任务", $"主机 {host.Name} {operationName}失败: {ex.Message}", LogLevel.Error);
                failCount++;
            }
        }
        
        AddLog("任务", $"{operationName}完成：成功 {successCount} 台，失败 {failCount} 台", LogLevel.Info);
        
        if (selectedHosts.Count == 1)
        {
            // 单个主机操作，不显示消息框
            return;
        }
        
        MessageBox.Show(
            $"{operationName}完成\n成功: {successCount} 台\n失败: {failCount} 台",
            "操作完成",
            MessageBoxButton.OK,
            successCount > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning
        );
    }
    
    #endregion

    // 批量操作已移至右键菜单，这里保留作为快捷方式（可选）
    
    /// <summary>
    /// 创建任务消息（包含EA授权缓存配置）
    /// </summary>
    private ControlProtocol.Message CreateTaskMessage(string taskType, Models.EATaskAccount account)
    {
        var parameters = new Dictionary<string, object>
        {
            ["taskType"] = taskType,
            ["steamAccount"] = account.SteamAccount ?? "",
            ["steamPassword"] = account.SteamPassword ?? "",
            ["eaAccount"] = account.EaAccount,
            ["eaPassword"] = account.EaPassword,
            ["eaKey"] = account.EaKey ?? ""
        };
                  
        // 获取EA授权缓存配置
        var enableEAAuthCache = EnableEAAuthCacheCheckBox?.IsChecked ?? false;
        parameters["enableEAAuthCache"] = enableEAAuthCache;
        
        // 如果启用缓存，获取EA授权账号信息
        if (enableEAAuthCache && _eaAuthAccountService != null)
        {
            var authAccount = _eaAuthAccountService.GetNextAvailableAccount();
            if (authAccount != null)         
            {
                parameters["authEaAccount"] = authAccount.EaAccount;
                parameters["authEaPassword"] = authAccount.EaPassword;
                parameters["authEaKey"] = authAccount.EaKey ?? "";
                AddLog("任务", $"已配置EA授权缓存账号: {authAccount.EaAccount}", LogLevel.Info);
            }
            else
            {
                AddLog("任务", "EA授权缓存已启用，但未配置授权账号", LogLevel.Warn);
            }
        }
        
        return ControlProtocol.CreateMessage(ControlProtocol.CommandType.StartTask, parameters);
    }
    
    /// <summary>
    /// 发送命令到Agent
    /// </summary>
    private async Task<bool> SendCommandToAgentAsync(string hostId, ControlProtocol.Message message)
    {
        try
        {
            var targetHost = _hosts.FirstOrDefault(h => h.Id == hostId);
            var hostName = targetHost?.Name ?? hostId;
            
            if (!_agentStreams.TryGetValue(hostId, out var stream))
            {
                AddLog("通信", $"主机 {hostName} 未连接，无法发送命令", LogLevel.Error);
                return false;
            }
            
            if (_tcpServer == null)
            {
                AddLog("通信", "TCP服务器未初始化", LogLevel.Error);
                return false;
            }
            
            AddLog("通信", $"向主机 {hostName} 发送命令: {message.Cmd}", LogLevel.Info);
            
            await _tcpServer.SendMessageAsync(stream, message);
            
            AddLog("通信", $"命令 {message.Cmd} 已发送到主机 {hostName}", LogLevel.Debug);
            return true;
        }
        catch (Exception ex)
        {
            var targetHost = _hosts.FirstOrDefault(h => h.Id == hostId);
            var hostName = targetHost?.Name ?? hostId;
            AddLog("通信", $"发送命令到主机 {hostName} 失败: {ex.Message}", LogLevel.Error);
            System.Diagnostics.Debug.WriteLine($"[MainWindow] 发送命令异常: {ex}");
            return false;
        }
    }
    
    /// <summary>
    /// 获取选中的主机列表
    /// </summary>
    private List<AgentHost> GetSelectedHosts()
    {
        var selected = new List<AgentHost>();
        foreach (var item in HostDataGrid.SelectedItems)
        {
            if (item is AgentHost host)
            {
                selected.Add(host);
            }
        }
        return selected;
    }
    
    /// <summary>
    /// 获取所有在线主机
    /// </summary>
    private List<AgentHost> GetAllOnlineHosts()
    {
        return _hosts.Where(h => h.Status == HostStatus.Online).ToList();
    }
    
    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        // 保存更新服务器地址
        var updateUrl = UpdateServerUrlTextBox.Text;
        if (!string.IsNullOrEmpty(updateUrl))
        {
            _secureConfig?.SetSecureValue("UpdateServerUrl", updateUrl, "update");
            AddLog("设置", $"更新服务器地址已保存: {updateUrl}", LogLevel.Info);
        }
        
        // 手动检查更新
        AddLog("更新", "开始检查更新...", LogLevel.Info);
        _ = Task.Run(async () =>
        {
            if (_updateService == null) return;
            
            try
            {
                var updateInfo = await _updateService.CheckUpdateAsync();
                if (updateInfo != null && updateInfo.HasUpdate)
                {
                    Dispatcher.Invoke(() =>
                    {
                        var message = $"发现新版本: {updateInfo.LatestVersion}\n\n";
                        if (!string.IsNullOrEmpty(updateInfo.ReleaseNotes))
                        {
                            message += $"更新说明:\n{updateInfo.ReleaseNotes}\n\n";
                        }
                        message += "是否立即更新？";
                        
                        var result = MessageBox.Show(
                            message,
                            "发现新版本",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information
                        );
                        
                        if (result == MessageBoxResult.Yes)
                        {
                            AddLog("更新", $"用户确认更新，开始下载新版本: {updateInfo.LatestVersion}", LogLevel.Info);
                            _ = Task.Run(async () =>
                            {
                                await DownloadAndApplyUpdateAsync(updateInfo);
                            });
                        }
                    });
                }
                else
                {
                    Dispatcher.Invoke(() =>
                    {
                        AddLog("更新", "当前已是最新版本", LogLevel.Info);
                        MessageBox.Show("当前已是最新版本", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    AddLog("更新", $"检查更新失败: {ex.Message}", LogLevel.Error);
                    MessageBox.Show($"检查更新失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            }
        });
    }
    
    // ========== EA账号管理 ==========
    
    /// <summary>
    /// 导入账号（----分隔）
    /// </summary>
    private void ImportAccountsFromText_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            Title = "选择账号文件"
        };
        
        if (dialog.ShowDialog() == true)
        {
            try
            {
                var lines = System.IO.File.ReadAllLines(dialog.FileName);
                int importedCount = 0;
                
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    
                    // 格式：Steam账号----Steam密码----EA账号----EA密码----EA用户名----EA Key
                    var parts = line.Split(new[] { "----" }, StringSplitOptions.None);
                    if (parts.Length >= 4)
                    {
                        var account = new EATaskAccount
                        {
                            SteamAccount = parts[0].Trim(),
                            SteamPassword = parts[1].Trim(),
                            EaAccount = parts[2].Trim(),
                            EaPassword = parts[3].Trim(),
                            EaUsername = parts.Length > 4 ? parts[4].Trim() : null,
                            EaKey = parts.Length > 5 ? parts[5].Trim() : null,
                            Status = TaskAccountStatus.Idle
                        };
                        
                        _eaTaskAccountService.AddAccount(account);
                        importedCount++;
                    }
                }
                
                MessageBox.Show($"成功导入 {importedCount} 个账号", "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
                AddLog("账号管理", $"从文件导入 {importedCount} 个EA账号", LogLevel.Info);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                AddLog("账号管理", $"导入账号失败: {ex.Message}", LogLevel.Error);
            }
        }
    }
    
    /// <summary>
    /// 导入账号（Excel）
    /// </summary>
    private void ImportAccountsFromExcel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Excel文件 (*.xlsx;*.xls)|*.xlsx;*.xls|所有文件 (*.*)|*.*",
            Title = "选择Excel文件"
        };
        
        if (dialog.ShowDialog() == true)
        {
            try
            {
                // 使用EPPlus或ClosedXML读取Excel
                // 这里使用简单的CSV解析方式（如果Excel是CSV格式）
                // 实际项目中应该使用EPPlus或ClosedXML库
                MessageBox.Show("Excel导入功能需要安装EPPlus或ClosedXML库。\n\n当前版本暂不支持Excel导入，请使用文本文件导入（----分隔）。", 
                    "功能提示", MessageBoxButton.OK, MessageBoxImage.Information);
                
                // TODO: 实现Excel导入
                // 第一列：EA账号
                // 第二列：EA密码
                // 第三列：EA Key
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                AddLog("账号管理", $"导入账号失败: {ex.Message}", LogLevel.Error);
            }
        }
    }
    
    /// <summary>
    /// 添加EA账号
    /// </summary>
    private void AddEAAccount_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Windows.EAAccountDialog
        {
            Owner = this
        };
        
        if (dialog.ShowDialog() == true)
        {
            _eaTaskAccountService.AddAccount(dialog.Account);
            AddLog("账号管理", $"添加EA账号: {dialog.Account.EaAccount}", LogLevel.Info);
        }
    }
    
    /// <summary>
    /// 编辑EA账号
    /// </summary>
    private void EditEAAccount_Click(object sender, RoutedEventArgs e)
    {
        var selected = EAAccountDataGrid.SelectedItem as EATaskAccount;
        if (selected == null)
        {
            MessageBox.Show("请先选择一个账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        var dialog = new Windows.EAAccountDialog(selected)
        {
            Owner = this
        };
        
        if (dialog.ShowDialog() == true)
        {
            var updatedAccount = dialog.Account;
            updatedAccount.Id = selected.Id;
            updatedAccount.Status = selected.Status; // 保持状态不变
            updatedAccount.CurrentHostId = selected.CurrentHostId;
            updatedAccount.TaskStartTime = selected.TaskStartTime;
            updatedAccount.TaskCompleteTime = selected.TaskCompleteTime;
            updatedAccount.ErrorMessage = selected.ErrorMessage;
            
            _eaTaskAccountService.UpdateAccount(updatedAccount);
            AddLog("账号管理", $"编辑EA账号: {updatedAccount.EaAccount}", LogLevel.Info);
        }
    }
    
    /// <summary>
    /// 删除EA账号
    /// </summary>
    private void DeleteEAAccount_Click(object sender, RoutedEventArgs e)
    {
        var selected = EAAccountDataGrid.SelectedItem as EATaskAccount;
        if (selected == null)
        {
            MessageBox.Show("请先选择一个账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        if (selected.Status == TaskAccountStatus.Running)
        {
            MessageBox.Show("该账号正在执行任务，无法删除", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        
        var result = MessageBox.Show($"确定要删除账号 {selected.EaAccount} 吗？", 
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question);
        
        if (result == MessageBoxResult.Yes)
        {
            _eaTaskAccountService.RemoveAccount(selected.Id);
            AddLog("账号管理", $"删除EA账号: {selected.EaAccount}", LogLevel.Info);
        }
    }
    
    /// <summary>
    /// 重置账号状态
    /// </summary>
    private void ResetAccountStatus_Click(object sender, RoutedEventArgs e)
    {
        // ✅ 检查是否有任务正在执行
        if (_taskState.HasAnyTaskRunning())
        {
            MessageBox.Show("有任务正在执行中，无法重置账号状态\n\n请先停止所有任务后再试", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        
        var selected = EAAccountDataGrid.SelectedItem as EATaskAccount;
        
        if (selected != null)
        {
            // 重置单个
            // ✅ 再次检查该账号是否正在执行
            if (_taskState.IsAccountBusy(selected.Id.ToString()))
            {
                MessageBox.Show($"账号 {selected.EaAccount} 正在执行任务，无法重置", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            
            if (MessageBox.Show($"确定要重置账号 {selected.EaAccount} 的状态吗？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _eaTaskAccountService.ResetAccountToIdle(selected.Id);
                AddLog("账号管理", $"已重置账号状态: {selected.EaAccount}", LogLevel.Info);
            }
        }
        else
        {
            // 重置所有
            if (MessageBox.Show("未选择账号。确定要重置 【所有】 账号的状态吗？\n\n这将把所有账号状态设为 Idle，并清除错误信息。", "重置所有", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                var count = 0;
                foreach (var account in _eaTaskAccountService.Accounts)
                {
                    // ✅ 跳过正在执行的账号
                    if (_taskState.IsAccountBusy(account.Id.ToString()))
                    {
                        AddLog("账号管理", $"跳过正在执行的账号: {account.EaAccount}", LogLevel.Warn);
                        continue;
                    }
                    
                    _eaTaskAccountService.ResetAccountToIdle(account.Id);
                    count++;
                }
                AddLog("账号管理", $"已重置 {count} 个账号状态", LogLevel.Info);
            }
        }
        
        // 重新加载以刷新UI
        _eaTaskAccountService.RefreshAccounts();
    }
    
    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var updateUrl = UpdateServerUrlTextBox.Text;
            _secureConfig?.SetSecureValue("UpdateServerUrl", updateUrl, "update");
            
            // 保存自动更新设置
            _secureConfig?.SetSecureValue("AutoUpdate", AutoUpdateCheckBox.IsChecked == true ? "true" : "false", "update");
            
            // 保存EA授权缓存设置
            _secureConfig?.SetSecureValue("EnableEAAuthCache", EnableEAAuthCacheCheckBox.IsChecked == true ? "true" : "false", "ea");
            
            AddLog("设置", "设置已保存", LogLevel.Info);
            MessageBox.Show("设置已保存", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddLog("设置", $"保存设置失败: {ex.Message}", LogLevel.Error);
            MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnAgentConnected(TcpClient client, string agentId)
    {
        Dispatcher.Invoke(() =>
        {
            _agentConnections[agentId] = client;
            
            // 保存网络流用于发送消息
            try
            {
                var stream = client.GetStream();
                _agentStreams[agentId] = stream;
            }
            catch
            {
                // 忽略获取流失败
            }
            
            AddLog("连接", $"Agent已连接: {agentId}", LogLevel.Info);
            
            // 触发Agent状态变化事件（屏幕墙使用）
            AgentStatusChanged?.Invoke(agentId, "已连接", true);
            
            // 暂时不创建主机，等收到registerhost消息时再创建/更新
            // 这样可以避免重复创建，并且能正确使用主机名
            // IP地址会在registerhost消息处理时从_agentConnections中获取
        });
    }

    private void OnAgentDisconnected(string agentId)
    {
        Dispatcher.Invoke(() =>
        {
            _agentConnections.Remove(agentId);
            _agentStreams.Remove(agentId);
            AddLog("连接", $"Agent已断开: {agentId}", LogLevel.Warn);
            
            // ✅ 释放该主机的所有账号锁定
            Core.AccountLockManager.Instance.UnlockAllByHost(agentId);
            AddLog("账号锁定", $"已释放主机 {agentId} 的所有账号锁定", LogLevel.Info);
            
            // 触发Agent状态变化事件（屏幕墙使用）
            AgentStatusChanged?.Invoke(agentId, "已断开", false);
            
            // 更新主机状态
            var host = _hosts.FirstOrDefault(h => h.Id == agentId);
            if (host != null)
            {
                host.Status = HostStatus.Offline;
            }
            
            // 保存主机列表
            SaveHostList();
        });
    }

    private void OnMessageReceived(string agentId, string message)
    {
        Dispatcher.Invoke(() =>
        {

            // 解析消息并处理（不直接记录原始消息，避免乱码）
            var protocolMessage = ControlProtocol.Deserialize(message);
            if (protocolMessage != null)
            {
                // 获取主机信息用于日志
                var host = _hosts.FirstOrDefault(h => h.Id == agentId);
                
                // 记录有意义的消息内容，而不是原始JSON
                var logMessage = GetMessageLogText(protocolMessage);
                if (!string.IsNullOrEmpty(logMessage))
                {
                    AddLog("消息", $"[{host?.Name ?? agentId}] {logMessage}", LogLevel.Info);
                }
                
                HandleAgentMessage(agentId, protocolMessage);
            }
            else
            {
                // 如果解析失败，可能是加密问题，记录警告和原始消息（用于调试）
                var host = _hosts.FirstOrDefault(h => h.Id == agentId);
                var messagePreview = message.Length > 200 ? message.Substring(0, 200) + "..." : message;
                AddLog("通信", $"[{host?.Name ?? agentId}] 收到无法解析的消息: {messagePreview}", LogLevel.Warn);
                System.Diagnostics.Debug.WriteLine($"[MainWindow] 无法解析的消息: {message}");
            }
        });
    }
    
    /// <summary>
    /// 获取消息的日志文本（避免显示乱码）
    /// </summary>
    private string GetMessageLogText(ControlProtocol.Message message)
    {
        if (message == null) return string.Empty;
        
        // 根据命令类型返回有意义的日志文本
        return message.Cmd.ToLower() switch
        {
            "heartbeat" => null, // ✅ 心跳不输出日志，避免刷屏（心跳用于更新LastHeartbeat时间）
            "statusupdate" => $"状态更新: {message.Params?.GetValueOrDefault("status")?.ToString() ?? ""}",
            "taskcompleted" => "任务完成",
            "taskfailed" => $"任务失败: {message.Params?.GetValueOrDefault("error")?.ToString() ?? ""}",
            "registerhost" => $"主机注册: {message.Params?.GetValueOrDefault("hostName")?.ToString() ?? ""}",
            "logmessage" => message.Params?.GetValueOrDefault("message")?.ToString() ?? "",
            "screenframe" => null, // ✅ 屏幕帧不输出日志，避免刷屏
            _ => $"命令: {message.Cmd}"
        };
    }
    
    /// <summary>
    /// 处理Agent消息
    /// </summary>
    private void HandleAgentMessage(string agentId, ControlProtocol.Message message)
    {
        // 委托给 MessageHandlerService 处理
        _messageHandler.HandleMessage(agentId, message);
    }

    /// <summary>
    /// 处理Agent消息 (Old)
    /// </summary>
    private void HandleAgentMessage_Old(string agentId, ControlProtocol.Message message)
    {
        switch (message.Cmd.ToLower())
        {
            case "registerhost":
                // 主机注册消息 - 根据设备ID判断是否已存在，避免重复
                var hostName = message.Params?.GetValueOrDefault("hostName")?.ToString() ?? "";
                var deviceId = message.Params?.GetValueOrDefault("deviceId")?.ToString() ?? "";
                var version = message.Params?.GetValueOrDefault("version")?.ToString() ?? "";
                
                if (string.IsNullOrEmpty(hostName))
                {
                    hostName = Environment.MachineName;
                }
                
                // 优先使用deviceId查找现有主机（设备唯一标识）
                AgentHost? existingHost = null;
                if (!string.IsNullOrEmpty(deviceId))
                {
                    // 根据deviceId查找（最可靠，用于商用授权）
                    existingHost = _hosts.FirstOrDefault(h => h.Id == deviceId);
                }
                
                // 如果没找到，再根据主机名查找
                if (existingHost == null)
                {
                    existingHost = _hosts.FirstOrDefault(h => h.Name == $"Agent-{hostName}" || h.Name == hostName);
                }
                
                // 确定最终使用的设备ID（优先使用deviceId，否则使用agentId）
                var finalDeviceId = !string.IsNullOrEmpty(deviceId) ? deviceId : agentId;
                
                if (existingHost != null)
                {
                    // 如果已存在，更新现有主机的连接信息（合并）
                    // 先清理旧连接（如果ID不同）
                    if (existingHost.Id != finalDeviceId)
                    {
                        _agentConnections.Remove(existingHost.Id);
                        _agentStreams.Remove(existingHost.Id);
                    }
                    
                    // 获取IP地址
                    var ipAddress = existingHost.IpAddress;
                    TcpClient? clientForIp = null;
                    if (_agentConnections.TryGetValue(agentId, out clientForIp))
                    {
                        // 优先使用agentId（当前消息的ID）
                    }
                    else if (_agentConnections.TryGetValue(finalDeviceId, out clientForIp))
                    {
                        // 如果agentId不存在，使用finalDeviceId
                    }
                    else
                    {
                        // 如果都找不到，尝试遍历所有连接找到匹配的（可能是临时ID）
                        foreach (var kvp in _agentConnections)
                        {
                            try
                            {
                                if (kvp.Value.Client.RemoteEndPoint is System.Net.IPEndPoint ep)
                                {
                                    // 找到任意一个连接即可（因为每个Agent只有一个连接）
                                    clientForIp = kvp.Value;
                                    break;
                                }
                            }
                            catch
                            {
                                // 忽略
                            }
                        }
                    }
                    
                    if (clientForIp != null)
                    {
                        try
                        {
                            if (clientForIp.Client.RemoteEndPoint is System.Net.IPEndPoint endPoint)
                            {
                                ipAddress = endPoint.Address.ToString();
                            }
                        }
                        catch
                        {
                            // 忽略获取IP失败
                        }
                    }
                    
                    // ✅ 必须在UI线程中更新主机属性
                    Dispatcher.Invoke(() =>
                    {
                        // 更新为新的设备ID和状态
                        existingHost.Id = finalDeviceId;
                        existingHost.Status = HostStatus.Online;
                        existingHost.LastHeartbeat = DateTime.Now;
                        
                        // 更新主机名（如果变化）
                        if (!string.IsNullOrEmpty(hostName) && existingHost.Name != $"Agent-{hostName}")
                        {
                            existingHost.Name = $"Agent-{hostName}";
                        }
                        
                        // 更新IP地址
                        if (!string.IsNullOrEmpty(ipAddress))
                        {
                            existingHost.IpAddress = ipAddress;
                        }
                    });
                    
                    // 更新连接映射（如果agentId和finalDeviceId不同，或者agentId是临时ID）
                    // 需要将连接从临时ID或agentId映射到finalDeviceId
                    TcpClient? connClient = null;
                    NetworkStream? connStream = null;
                    
                    // 先尝试用agentId获取连接
                    if (_agentConnections.TryGetValue(agentId, out connClient))
                    {
                        _agentStreams.TryGetValue(agentId, out connStream);
                    }
                    else
                    {
                        // 如果agentId找不到，尝试遍历所有连接（可能是临时ID）
                        foreach (var kvp in _agentConnections.ToList())
                        {
                            // 如果这个连接还没有被映射到finalDeviceId，就使用它
                            if (kvp.Key != finalDeviceId && !_agentConnections.ContainsKey(finalDeviceId))
                            {
                                connClient = kvp.Value;
                                _agentStreams.TryGetValue(kvp.Key, out connStream);
                                // 移除旧的映射
                                _agentConnections.Remove(kvp.Key);
                                if (connStream != null)
                                {
                                    _agentStreams.Remove(kvp.Key);
                                }
                                break;
                            }
                        }
                    }
                    
                    // 将连接映射到finalDeviceId
                    if (connClient != null && (agentId != finalDeviceId || !_agentConnections.ContainsKey(finalDeviceId)))
                    {
                        _agentConnections[finalDeviceId] = connClient;
                        if (connStream != null)
                        {
                            _agentStreams[finalDeviceId] = connStream;
                        }
                    }
                    
                    AddLog("连接", $"主机重新注册: {existingHost.Name} (设备ID: {finalDeviceId.Substring(0, Math.Min(8, finalDeviceId.Length))}..., 版本: {version})", LogLevel.Info);
                }
                else
                {
                    // 如果不存在，创建新的主机记录
                    var ipAddress = string.Empty;
                    // 优先使用agentId（当前消息的ID），然后尝试finalDeviceId
                    TcpClient? clientForIp = null;
                    if (_agentConnections.TryGetValue(agentId, out clientForIp))
                    {
                        // 优先使用agentId（当前消息的ID）
                    }
                    else if (_agentConnections.TryGetValue(finalDeviceId, out clientForIp))
                    {
                        // 如果agentId不存在，使用finalDeviceId
                    }
                    else
                    {
                        // 如果都找不到，尝试遍历所有连接找到匹配的（可能是临时ID）
                        foreach (var kvp in _agentConnections)
                        {
                            try
                            {
                                if (kvp.Value.Client.RemoteEndPoint is System.Net.IPEndPoint ep)
                                {
                                    // 找到任意一个连接即可（因为每个Agent只有一个连接）
                                    clientForIp = kvp.Value;
                                    break;
                                }
                            }
                            catch
                            {
                                // 忽略
                            }
                        }
                    }
                    
                    if (clientForIp != null)
                    {
                        try
                        {
                            if (clientForIp.Client.RemoteEndPoint is System.Net.IPEndPoint endPoint)
                            {
                                ipAddress = endPoint.Address.ToString();
                            }
                        }
                        catch
                        {
                            // 忽略获取IP失败
                        }
                    }
                    
                    var host = new AgentHost
                    {
                        Id = finalDeviceId, // 使用设备ID作为唯一标识
                        Name = $"Agent-{hostName}",
                        IpAddress = ipAddress,
                        Status = HostStatus.Online,
                        LastHeartbeat = DateTime.Now
                    };
                    
                    // ✅ 必须在UI线程中添加到集合
                    Dispatcher.Invoke(() =>
                    {
                        _hosts.Add(host);
                    });
                    
                    // 更新连接映射（如果agentId和finalDeviceId不同，或者agentId是临时ID）
                    // 需要将连接从临时ID或agentId映射到finalDeviceId
                    TcpClient? newClient = null;
                    NetworkStream? newStream = null;
                    
                    // 先尝试用agentId获取连接
                    if (_agentConnections.TryGetValue(agentId, out newClient))
                    {
                        _agentStreams.TryGetValue(agentId, out newStream);
                    }
                    else
                    {
                        // 如果agentId找不到，尝试遍历所有连接（可能是临时ID）
                        foreach (var kvp in _agentConnections.ToList())
                        {
                            // 如果这个连接还没有被映射到finalDeviceId，就使用它
                            if (kvp.Key != finalDeviceId && !_agentConnections.ContainsKey(finalDeviceId))
                            {
                                newClient = kvp.Value;
                                _agentStreams.TryGetValue(kvp.Key, out newStream);
                                // 移除旧的映射
                                _agentConnections.Remove(kvp.Key);
                                if (newStream != null)
                                {
                                    _agentStreams.Remove(kvp.Key);
                                }
                                break;
                            }
                        }
                    }
                    
                    // 将连接映射到finalDeviceId
                    if (newClient != null && (agentId != finalDeviceId || !_agentConnections.ContainsKey(finalDeviceId)))
                    {
                        _agentConnections[finalDeviceId] = newClient;
                        if (newStream != null)
                        {
                            _agentStreams[finalDeviceId] = newStream;
                        }
                    }
                    
                    AddLog("连接", $"新主机注册: {host.Name} (设备ID: {finalDeviceId.Substring(0, Math.Min(8, finalDeviceId.Length))}..., 版本: {version})", LogLevel.Info);
                }
                break;
                
            case "heartbeat":
                // 心跳消息
                var heartbeatHost = _hosts.FirstOrDefault(h => h.Id == agentId);
                if (heartbeatHost != null)
                {
                    // ✅ 必须在UI线程中修改LastHeartbeat
                    Dispatcher.Invoke(() =>
                    {
                        heartbeatHost.LastHeartbeat = DateTime.Now;
                        
                        // ✅ 如果主机之前是 Error 状态，心跳恢复后应该变回 Online
                        if (heartbeatHost.Status == HostStatus.Error && !heartbeatHost.IsBusy)
                        {
                            heartbeatHost.Status = HostStatus.Online;
                            heartbeatHost.CurrentTask = "";
                            AddLog("主机", $"主机 {heartbeatHost.Name} 已从错误状态恢复", LogLevel.Info);
                        }
                    });
                    
                    var heartbeatVersion = message.Params?.GetValueOrDefault("version")?.ToString();
                    // TODO: 检查版本是否需要更新
                }
                break;
                
            case "statusupdate":
                // ✅ 已通过 MessageHandlerService.StatusUpdated 事件处理，这里不再重复处理
                break;
                
            case "taskcompleted":
                // ✅ 已通过 MessageHandlerService.TaskCompleted 事件处理，这里不再重复处理
                break;
                
            case "taskfailed":
                // ✅ 已通过 MessageHandlerService.TaskFailed 事件处理，这里不再重复处理
                break;
            
            case "screenframe":
                // 接收屏幕帧
                try
                {
                    var imageDataObj = message.Params?.GetValueOrDefault("imageData");
                    var widthObj = message.Params?.GetValueOrDefault("width");
                    var heightObj = message.Params?.GetValueOrDefault("height");
                    
                    // ✅ 添加调试日志
                    _secureLogger?.Log(Core.LogLevel.Debug, "屏幕墙", $"收到屏幕帧: hostId={agentId}, imageData={imageDataObj?.GetType().Name}, width={widthObj}, height={heightObj}");
                    
                    if (imageDataObj != null && widthObj != null && heightObj != null)
                    {
                        byte[] imageData;
                        
                        // 处理不同类型的 imageData
                        if (imageDataObj is byte[] bytes)
                        {
                            imageData = bytes;
                        }
                        else if (imageDataObj is string base64)
                        {
                            imageData = Convert.FromBase64String(base64);
                        }
                        else if (imageDataObj is System.Text.Json.JsonElement jsonElement && jsonElement.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            imageData = Convert.FromBase64String(jsonElement.GetString() ?? "");
                        }
                        else
                        {
                            AddLog("屏幕墙", $"无法解析 imageData 类型: {imageDataObj.GetType()}", LogLevel.Warn);
                            _secureLogger?.Log(Core.LogLevel.Warn, "屏幕墙", $"无法解析 imageData 类型: {imageDataObj.GetType()}");
                            break;
                        }
                        
                        // ✅ 健壮地解析 width 和 height（处理 JsonElement）
                        int width = 0;
                        int height = 0;
                        
                        if (widthObj is System.Text.Json.JsonElement widthElement)
                        {
                            width = widthElement.GetInt32();
                        }
                        else if (widthObj is int intWidth)
                        {
                            width = intWidth;
                        }
                        else if (widthObj is long longWidth)
                        {
                            width = (int)longWidth;
                        }
                        else if (widthObj is string stringWidth && int.TryParse(stringWidth, out int parsedWidth))
                        {
                            width = parsedWidth;
                        }
                        else
                        {
                            _secureLogger?.Log(Core.LogLevel.Warn, "屏幕墙", $"无法解析 width 类型: {widthObj?.GetType()}");
                            break;
                        }
                        
                        if (heightObj is System.Text.Json.JsonElement heightElement)
                        {
                            height = heightElement.GetInt32();
                        }
                        else if (heightObj is int intHeight)
                        {
                            height = intHeight;
                        }
                        else if (heightObj is long longHeight)
                        {
                            height = (int)longHeight;
                        }
                        else if (heightObj is string stringHeight && int.TryParse(stringHeight, out int parsedHeight))
                        {
                            height = parsedHeight;
                        }
                        else
                        {
                            _secureLogger?.Log(Core.LogLevel.Warn, "屏幕墙", $"无法解析 height 类型: {heightObj?.GetType()}");
                            break;
                        }
                        
                        // ✅ 添加调试日志
                        _secureLogger?.Log(Core.LogLevel.Debug, "屏幕墙", $"准备触发屏幕帧事件: hostId={agentId}, imageSize={imageData.Length}, {width}x{height}, 订阅者={ScreenFrameReceived?.GetInvocationList().Length ?? 0}");
                        
                        // 触发屏幕帧接收事件
                        ScreenFrameReceived?.Invoke(agentId, imageData, width, height);
                        
                        _secureLogger?.Log(Core.LogLevel.Debug, "屏幕墙", "屏幕帧事件触发完成");
                    }
                    else
                    {
                        _secureLogger?.Log(Core.LogLevel.Warn, "屏幕墙", $"屏幕帧参数不完整: imageData={imageDataObj != null}, width={widthObj != null}, height={heightObj != null}");
                    }
                }
                catch (Exception ex)
                {
                    AddLog("屏幕墙", $"处理屏幕帧失败: {ex.Message}", LogLevel.Error);
                    _secureLogger?.Log(Core.LogLevel.Error, "屏幕墙", $"处理屏幕帧失败: {ex.Message}", ex);
                }
                break;
                
            case "logmessage":
                var logLevel = message.Params?.GetValueOrDefault("level")?.ToString() ?? "info";
                var logSource = message.Params?.GetValueOrDefault("source")?.ToString() ?? "Unknown";
                var logMessage = message.Params?.GetValueOrDefault("message")?.ToString() ?? "";
                
                var logLevelEnum = logLevel.ToLower() switch
                {
                    "debug" => LogLevel.Debug,
                    "warn" => LogLevel.Warn,
                    "error" => LogLevel.Error,
                    _ => LogLevel.Info
                };
                
                // 获取主机名称
                var logHost = _hosts.FirstOrDefault(h => h.Id == agentId);
                var logHostName = logHost?.Name ?? agentId;
                
                AddLog($"[{logHostName}] {logSource}", logMessage, logLevelEnum);
                break;
        }
    }

    private readonly string _logFilePath = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory,  // ✅ 改为程序目录
        "logs",
        $"control_center_{DateTime.Now:yyyyMMdd}.log"
    );
    
    public void AddLog(string category, string message, LogLevel level)
    {
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var levelText = level switch
        {
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERROR",
            _ => "INFO"
        };

        var logLine = $"[{timestamp}] [{levelText}] [{category}] {message}";
        
        // 更新UI（使用简短时间戳）
        Dispatcher.Invoke(() =>
        {
            var shortTimestamp = DateTime.Now.ToString("HH:mm:ss");
            var uiLogLine = $"[{shortTimestamp}] [{levelText}] [{category}] {message}";
            
            // 使用ListBox代替TextBlock，提高性能
            LogListBox.Items.Add(uiLogLine);
            
            // 限制日志条数（保留最新1000条）
            if (LogListBox.Items.Count > 1000)
            {
                LogListBox.Items.RemoveAt(0);
            }
            
            // 自动滚动到底部
            if (LogListBox.Items.Count > 0)
            {
                LogListBox.ScrollIntoView(LogListBox.Items[LogListBox.Items.Count - 1]);
            }
        });
        
        // 保存到文件（异步，避免阻塞UI）
        _ = Task.Run(() =>
        {
            try
            {
                // 确保日志目录存在
                var logDir = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(logDir) && !Directory.Exists(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }
                
                // 追加日志到文件
                File.AppendAllText(_logFilePath, logLine + Environment.NewLine);
            }
            catch (Exception ex)
            {
                // 日志写入失败不影响程序运行，只在调试时输出
                System.Diagnostics.Debug.WriteLine($"日志写入失败: {ex.Message}");
            }
        });
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("确定要清空所有日志吗？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            LogListBox.Items.Clear();
            AddLog("系统", "日志已清空", LogLevel.Info);
        }
    }

    private void CopyAllLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var allLogs = string.Join(Environment.NewLine, LogListBox.Items.Cast<string>());
            System.Windows.Clipboard.SetText(allLogs);
            AddLog("系统", "日志已复制到剪贴板", LogLevel.Info);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    #region 批量任务执行
    
    private CancellationTokenSource? _batchTaskCancellation;
    
    /// <summary>
    /// 开始批量任务执行
    /// </summary>
    private async void StartBatchTask_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // 获取选中的任务类型
            var selectedItem = BatchTaskTypeComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem;
            if (selectedItem == null)
            {
                MessageBox.Show("请选择任务类型", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            
            var taskType = selectedItem.Tag?.ToString() ?? "Test";
            
            // 获取所有可用主机（在线且不忙碌）
            var availableHosts = _hosts.Where(h => 
                h.Status == HostStatus.Online && 
                _agentConnections.ContainsKey(h.Id)).ToList();
            
            if (availableHosts.Count == 0)
            {
                MessageBox.Show("没有可用主机\n\n请确保：\n1. 至少有一台主机在线\n2. 主机已连接到控制中心", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            
            // 获取所有可用账号
            var availableAccounts = _eaTaskAccountService.Accounts
                .Where(a => a.Status == TaskAccountStatus.Idle)
                .ToList();
            
            if (availableAccounts.Count == 0)
            {
                MessageBox.Show("没有空闲的EA任务账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            
            // 确认执行
            var confirmMessage = $"将使用 {availableHosts.Count} 台主机执行 {availableAccounts.Count} 个账号的 {selectedItem.Content} 任务，是否继续？";
            if (MessageBox.Show(confirmMessage, "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            
            // ✅ 使用全局状态管理器启动批量任务
            if (!_taskState.StartBatchTask())
            {
                MessageBox.Show("批量任务正在执行中，请等待完成或停止后再试", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            
            // 更新UI状态
            StartBatchTaskButton.IsEnabled = false;
            StopBatchTaskButton.IsEnabled = true;
            BatchTaskTypeComboBox.IsEnabled = false;
            BatchTaskStatusText.Text = $"执行中... (0/{availableAccounts.Count})";
            
            // 创建取消令牌
            _batchTaskCancellation = new CancellationTokenSource();
            
            AddLog("批量任务", $"开始执行批量任务: {selectedItem.Content}, 主机数: {availableHosts.Count}, 账号数: {availableAccounts.Count}", LogLevel.Info);
            
            // 启动批量任务
            await ExecuteBatchTaskAsync(availableHosts, availableAccounts, taskType, _batchTaskCancellation.Token);
        }
        catch (Exception ex)
        {
            AddLog("批量任务", $"启动批量任务失败: {ex.Message}", LogLevel.Error);
            MessageBox.Show($"启动批量任务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            
            // 恢复UI状态
            ResetBatchTaskUI();
        }
    }
    
    /// <summary>
    /// 停止批量任务执行
    /// </summary>
    private async void StopBatchTask_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_batchTaskCancellation != null && !_batchTaskCancellation.IsCancellationRequested)
            {
                _batchTaskCancellation.Cancel();
                AddLog("批量任务", "正在停止批量任务...", LogLevel.Warn);
                BatchTaskStatusText.Text = "正在停止...";
                
                // ✅ 使用全局状态管理器停止批量任务
                _taskState.StopBatchTask();
                
                // ✅ 向所有忙碌的主机发送停止任务命令
                var busyHostIds = _taskState.GetBusyHosts();
                var busyHosts = _hosts.Where(h => busyHostIds.Contains(h.Id)).ToList();
                foreach (var host in busyHosts)
                {
                    try
                    {
                        if (_agentStreams.TryGetValue(host.Id, out var stream))
                        {
                            var message = ControlProtocol.CreateMessage(
                                ControlProtocol.CommandType.StopTask);
                            await _tcpServer!.SendMessageAsync(stream, message);
                            AddLog("批量任务", $"已向主机 {host.Name} 发送停止任务命令", LogLevel.Info);
                        }
                    }
                    catch (Exception ex)
                    {
                        AddLog("批量任务", $"发送停止命令到主机 {host.Name} 失败: {ex.Message}", LogLevel.Error);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AddLog("批量任务", $"停止批量任务失败: {ex.Message}", LogLevel.Error);
        }
    }
    
    /// <summary>
    /// 执行批量任务
    /// </summary>
    private async Task ExecuteBatchTaskAsync(List<AgentHost> hosts, List<EATaskAccount> accounts, string taskType, CancellationToken cancellationToken)
    {
        var completedCount = 0;
        var failedCount = 0;
        var totalCount = accounts.Count;
        var hostTaskMap = new Dictionary<string, Task>(); // 主机ID -> 正在执行的任务
        
        try
        {
            // 为每个账号分配任务
            var accountQueue = new Queue<EATaskAccount>(accounts);
            
            // 为每台主机分配账号并执行任务
            while (accountQueue.Count > 0 && !cancellationToken.IsCancellationRequested)
            {
                // 查找空闲主机（已连接且没有正在执行的任务）
                AgentHost? idleHost = null;
                foreach (var host in hosts)
                {
                    // 检查主机是否已连接
                    if (!_agentConnections.ContainsKey(host.Id))
                    {
                        continue;
                    }
                    
                    // 检查主机是否有正在执行的任务
                    if (hostTaskMap.TryGetValue(host.Id, out var existingTask))
                    {
                        if (!existingTask.IsCompleted)
                        {
                            continue; // 主机忙碌
                        }
                        else
                        {
                            hostTaskMap.Remove(host.Id); // 清理已完成的任务
                        }
                    }
                    
                    idleHost = host;
                    break;
                }
                
                if (idleHost == null)
                {
                    // 没有空闲主机，等待任意任务完成
                    if (hostTaskMap.Count > 0)
                    {
                        await Task.WhenAny(hostTaskMap.Values);
                        
                        // 清理已完成的任务
                        var completedHosts = hostTaskMap
                            .Where(kvp => kvp.Value.IsCompleted)
                            .Select(kvp => kvp.Key)
                            .ToList();
                        
                        foreach (var hostId in completedHosts)
                        {
                            hostTaskMap.Remove(hostId);
                        }
                    }
                    else
                    {
                        // 所有主机都断线了
                        AddLog("批量任务", "所有主机都已断线，停止执行", LogLevel.Error);
                        break;
                    }
                    continue;
                }
                
                // 获取下一个账号
                var account = accountQueue.Dequeue();
                var currentHost = idleHost; // 捕获当前主机
                
                // ✅ 使用全局状态管理器分配任务
                if (!_taskState.AssignTaskToHost(currentHost.Id, account.Id.ToString()))
                {
                    // 分配失败，主机或账号已经在执行任务，重新入队
                    accountQueue.Enqueue(account);
                    AddLog("批量任务", $"主机 {currentHost.Name} 或账号 {account.EaAccount} 已在执行任务，跳过", LogLevel.Warn);
                    continue;
                }
                
                // ✅ 标记账号为执行中（必须在UI线程中）
                await Dispatcher.InvokeAsync(() =>
                {
                    account.Status = TaskAccountStatus.Running;
                    account.CurrentHostId = currentHost.Id;
                    account.TaskStartTime = DateTime.Now;
                    _eaTaskAccountService.UpdateAccount(account);
                });
                
                // 启动任务
                var task = Task.Run(async () =>
                {
                    try
                    {
                        AddLog("批量任务", $"主机 {currentHost.Name} 开始执行账号 {account.EaAccount} 的任务", LogLevel.Info);
                        
                        // ✅ 标记主机忙碌状态（IsBusy），但Status保持Online（连接状态）
                        Dispatcher.Invoke(() =>
                        {
                            currentHost.IsBusy = true;
                            currentHost.CurrentTask = $"执行账号 {account.EaAccount}";
                        });
                        
                        // 发送任务命令到主机
                        var success = await SendTaskToHostAsync(currentHost, account, taskType, cancellationToken);
                        
                        // ✅ 无论成功或失败，状态都改为"空闲"
                        // SendTaskToHostAsync 内部已经更新了账号状态和错误信息，这里只统计数量
                        if (success)
                        {
                            Interlocked.Increment(ref completedCount);
                            AddLog("批量任务", $"账号 {account.EaAccount} 任务完成 ({completedCount}/{totalCount})", LogLevel.Info);
                        }
                        else
                        {
                            Interlocked.Increment(ref failedCount);
                            AddLog("批量任务", $"账号 {account.EaAccount} 任务失败 ({failedCount} 失败)", LogLevel.Error);
                        }
                        
                        // ✅ 使用全局状态管理器释放任务
                        _taskState.ReleaseHostTask(currentHost.Id);
                        
                        // 恢复主机状态
                        Dispatcher.Invoke(() =>
                        {
                            currentHost.IsBusy = false;
                            if (_agentConnections.ContainsKey(currentHost.Id))
                            {
                                currentHost.Status = HostStatus.Online;
                                currentHost.CurrentTask = null;
                            }
                            else
                            {
                                currentHost.Status = HostStatus.Offline;
                                currentHost.CurrentTask = null;
                            }
                        });
                        
                        // 更新进度
                        Dispatcher.Invoke(() =>
                        {
                            BatchTaskStatusText.Text = $"执行中... ({completedCount}/{totalCount}, 失败: {failedCount})";
                        });
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failedCount);
                        // ✅ 状态改为"空闲"，错误信息显示在错误列
                        account.Status = TaskAccountStatus.Idle;
                        account.ErrorMessage = $"执行异常: {ex.Message}";
                        _eaTaskAccountService.UpdateAccount(account);
                        AddLog("批量任务", $"账号 {account.EaAccount} 执行异常: {ex.Message}", LogLevel.Error);
                        
                        // ✅ 使用全局状态管理器释放任务
                        _taskState.ReleaseHostTask(currentHost.Id);
                        
                        // 恢复主机状态
                        Dispatcher.Invoke(() =>
                        {
                            if (_agentConnections.ContainsKey(currentHost.Id))
                            {
                                currentHost.Status = HostStatus.Online;
                            }
                            else
                            {
                                currentHost.Status = HostStatus.Offline;
                            }
                            currentHost.CurrentTask = null;
                        });
                    }
                }, cancellationToken);
                
                hostTaskMap[currentHost.Id] = task;
            }
            
            // 等待所有任务完成
            if (hostTaskMap.Count > 0)
            {
                await Task.WhenAll(hostTaskMap.Values);
            }
            
            // 任务完成
            var statusMessage = cancellationToken.IsCancellationRequested 
                ? $"已停止 (完成: {completedCount}, 失败: {failedCount}, 剩余: {accountQueue.Count})"
                : $"全部完成 (完成: {completedCount}, 失败: {failedCount})";
            
            AddLog("批量任务", statusMessage, LogLevel.Info);
            
            Dispatcher.Invoke(() =>
            {
                BatchTaskStatusText.Text = statusMessage;
                MessageBox.Show(statusMessage, "批量任务", MessageBoxButton.OK, MessageBoxImage.Information);
            });
        }
        catch (Exception ex)
        {
            AddLog("批量任务", $"批量任务执行异常: {ex.Message}", LogLevel.Error);
            Dispatcher.Invoke(() =>
            {
                MessageBox.Show($"批量任务执行异常: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            });
        }
        finally
        {
            // ✅ 重置所有账号状态（必须在UI线程中）
            await Dispatcher.InvokeAsync(() =>
            {
                int resetCount = 0;
                foreach (var account in accounts)
                {
                    if (account.Status == TaskAccountStatus.Completed || account.Status == TaskAccountStatus.Running)
                    {
                        account.Status = TaskAccountStatus.Idle;
                        account.CurrentHostId = null;
                        account.TaskStartTime = null;
                        account.TaskCompleteTime = null;
                        account.ErrorMessage = null;
                        _eaTaskAccountService.UpdateAccount(account);
                        resetCount++;
                    }
                }
                
                // 刷新UI显示
                if (resetCount > 0)
                {
                    _eaTaskAccountService.RefreshAccounts();
                    AddLog("批量任务", $"已自动重置 {resetCount} 个已完成账号状态", LogLevel.Info);
                }
            });
            
            // 恢复所有主机状态
            foreach (var host in hosts)
            {
                Dispatcher.Invoke(() =>
                {
                    if (_agentConnections.ContainsKey(host.Id))
                    {
                        host.Status = HostStatus.Online;
                    }
                    else
                    {
                        host.Status = HostStatus.Offline;
                    }
                    host.CurrentTask = null;
                });
            }
            
            // 恢复UI状态
            Dispatcher.Invoke(() =>
            {
                ResetBatchTaskUI();
            });
        }
    }
    
    /// <summary>
    /// 发送任务到指定主机并等待完成
    /// </summary>
    private async Task<bool> SendTaskToHostAsync(AgentHost host, EATaskAccount account, string taskType, CancellationToken cancellationToken)
    {
        try
        {
            // 查找主机的连接
            if (!_agentStreams.TryGetValue(host.Id, out var stream))
            {
                AddLog("批量任务", $"主机 {host.Name} 未连接", LogLevel.Error);
                return false;
            }
            
            // ✅ 发送任务前，立即更新账号状态
            Dispatcher.Invoke(() =>
            {
                account.Status = TaskAccountStatus.Running;
                account.CurrentHostId = host.Id;
                account.TaskStartTime = DateTime.Now;
                account.TaskCompleteTime = null;
                account.ErrorMessage = null;
                _eaTaskAccountService.UpdateAccount(account);
                _eaTaskAccountService.RefreshAccounts();
            });
            
            // ✅ 锁定账号（防止其他主机使用）
            Core.AccountLockManager.Instance.LockAccount(
                account.SteamAccount, 
                account.EaAccount, 
                host.Id, 
                host.Name);
            AddLog("账号锁定", $"已锁定账号: Steam={account.SteamAccount}, EA={account.EaAccount} (主机: {host.Name})", LogLevel.Debug);
            
            // 构建任务消息（注意：参数名使用驼峰命名，与Agent端保持一致）
            var message = Communication.ControlProtocol.CreateMessage(
                Communication.ControlProtocol.CommandType.StartTask,
                new Dictionary<string, object>
                {
                    ["taskType"] = taskType,
                    ["steamAccount"] = account.SteamAccount ?? "",
                    ["steamPassword"] = account.SteamPassword ?? "",
                    ["eaAccount"] = account.EaAccount ?? "",
                    ["eaPassword"] = account.EaPassword ?? "",
                    ["eaKey"] = account.EaKey ?? "",
                    ["enableEAAuthCache"] = false
                });
            
            // 发送命令
            await _tcpServer!.SendMessageAsync(stream, message);
            
            AddLog("批量任务", $"已向主机 {host.Name} 发送任务命令（账号: {account.EaAccount}），等待完成...", LogLevel.Debug);
            
            // 记录初始状态
            var initialBusyState = host.IsBusy;
            
            // 等待主机状态变化（从 Busy 到 不Busy）
            var startTime = DateTime.Now;
            var timeout = TimeSpan.FromMinutes(30);
            
            while (!cancellationToken.IsCancellationRequested)
            {
                // 检查超时
                if (DateTime.Now - startTime > timeout)
                {
                    AddLog("批量任务", $"主机 {host.Name} 任务超时（30分钟）", LogLevel.Warn);
                    return false;
                }
                
                // 等待一小段时间
                await Task.Delay(1000, cancellationToken);
                
                // 检查主机状态（在UI线程中读取）
                bool isCompleted = false;
                bool isFailed = false;
                
                await Dispatcher.InvokeAsync(() =>
                {
                    // 如果主机从忙碌变为不忙碌，说明任务完成
                    if (initialBusyState && !host.IsBusy)
                    {
                        isCompleted = true;
                        
                        // 判断是成功还是失败
                        if (host.Status == HostStatus.Error)
                        {
                            isFailed = true;
                        }
                    }
                });
                
                if (isCompleted)
                {
                    var result = !isFailed;
                    AddLog("批量任务", $"主机 {host.Name} 任务完成，结果: {(result ? "成功" : "失败")}", LogLevel.Info);
                    
                    // ✅ 任务完成后，更新账号状态
                    await Dispatcher.InvokeAsync(() =>
                    {
                        // ✅ 无论成功或失败，状态都改为"空闲"，错误信息显示在错误列
                        account.Status = TaskAccountStatus.Idle;
                        account.TaskCompleteTime = DateTime.Now;
                        account.ErrorMessage = result ? null : "任务执行失败";
                        _eaTaskAccountService.UpdateAccount(account);
                        _eaTaskAccountService.RefreshAccounts();
                    });
                    
                    return result;
                }
            }
            
            // ✅ 任务被取消（用户主动停止），状态改为"空闲"
            await Dispatcher.InvokeAsync(() =>
            {
                account.Status = TaskAccountStatus.Idle;
                account.TaskCompleteTime = DateTime.Now;
                account.ErrorMessage = "任务被取消";
                account.CurrentHostId = null;
                _eaTaskAccountService.UpdateAccount(account);
                _eaTaskAccountService.RefreshAccounts();
            });
            
            AddLog("批量任务", $"主机 {host.Name} 任务被用户停止", LogLevel.Info);
            return false;
        }
        catch (OperationCanceledException)
        {
            // ✅ 任务被取消，状态改为"空闲"
            await Dispatcher.InvokeAsync(() =>
            {
                account.Status = TaskAccountStatus.Idle;
                account.TaskCompleteTime = DateTime.Now;
                account.ErrorMessage = "任务被取消";
                account.CurrentHostId = null;
                _eaTaskAccountService.UpdateAccount(account);
                _eaTaskAccountService.RefreshAccounts();
            });
            
            AddLog("批量任务", $"主机 {host.Name} 任务被用户停止", LogLevel.Info);
            return false;
        }
        catch (Exception ex)
        {
            // ✅ 任务异常，状态改为"空闲"，错误信息显示在错误列
            await Dispatcher.InvokeAsync(() =>
            {
                account.Status = TaskAccountStatus.Idle;
                account.TaskCompleteTime = DateTime.Now;
                account.ErrorMessage = $"异常: {ex.Message}";
                _eaTaskAccountService.UpdateAccount(account);
                _eaTaskAccountService.RefreshAccounts();
            });
            
            AddLog("批量任务", $"发送任务到主机 {host.Name} 失败: {ex.Message}", LogLevel.Error);
            return false;
        }
        finally
        {
            // ✅ 无论成功、失败还是取消，都释放该主机的所有账号锁定
            Core.AccountLockManager.Instance.UnlockAllByHost(host.Id);
            AddLog("账号锁定", $"已释放主机 {host.Name} 的所有账号锁定", LogLevel.Debug);
        }
    }
    
    /// <summary>
    /// 重置批量任务UI状态
    /// </summary>
    private void ResetBatchTaskUI()
    {
        // ✅ 使用全局状态管理器停止任务
        _taskState.StopBatchTask();
        
        StartBatchTaskButton.IsEnabled = true;
        StopBatchTaskButton.IsEnabled = false;
        BatchTaskTypeComboBox.IsEnabled = true;
        
        if (_batchTaskCancellation != null)
        {
            _batchTaskCancellation.Dispose();
            _batchTaskCancellation = null;
        }
    }
    
    #endregion

    protected override void OnClosed(EventArgs e)
    {
        // 保存主机列表
        SaveHostList();
        
        // 停止批量任务
        _batchTaskCancellation?.Cancel();
        _batchTaskCancellation?.Dispose();
        
        _updateService?.StopBackgroundCheck();
        _updateService?.Dispose();
        _tcpServer?.Stop();
        _tcpServer?.Dispose();
        _trayIcon?.Dispose();
        base.OnClosed(e);
    }
}

/// <summary>
/// 日志级别
/// </summary>
public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error
}
