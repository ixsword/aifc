using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ControlCenter.Windows;

public partial class ScreenWallWindow : Window
{
    private readonly MainWindow _mainWindow;
    private readonly ObservableCollection<ScreenItem> _screenItems = new();
    private readonly Dictionary<string, ScreenItem> _hostScreenMap = new(); // hostId -> ScreenItem
    private int _currentFps = 2;
    private bool _isStreaming = false;

    public ScreenWallWindow(MainWindow mainWindow)
    {
        InitializeComponent();
        _mainWindow = mainWindow;
        
        ScreenWallItemsControl.ItemsSource = _screenItems;
        
        // 订阅主窗口的屏幕帧事件
        _mainWindow.ScreenFrameReceived += OnScreenFrameReceived;
        _mainWindow.AgentStatusChanged += OnAgentStatusChanged;
        
        // 初始化在线主机
        InitializeOnlineHosts();
        
        UpdateOnlineCount();
        
        // ✅ 窗口加载完成后，自动启动所有在线Agent的屏幕流推送
        Loaded += (s, e) =>
        {
            // 延迟500ms让窗口完全渲染后再启动推流
            System.Threading.Tasks.Task.Delay(500).ContinueWith(_ =>
            {
                Dispatcher.Invoke(() =>
                {
                    StartAllStreaming();
                    _mainWindow.AddLog("屏幕墙", $"屏幕墙已打开，正在启动 {_screenItems.Count} 个Agent的屏幕流推送...", LogLevel.Info);
                });
            });
        };
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        try
        {
            // ✅ 停止所有推流
            StopAllStreaming();
            _mainWindow.AddLog("屏幕墙", $"屏幕墙已关闭，已停止所有Agent的屏幕流推送", LogLevel.Info);
            
            // 取消订阅
            _mainWindow.ScreenFrameReceived -= OnScreenFrameReceived;
            _mainWindow.AgentStatusChanged -= OnAgentStatusChanged;
            
            // ✅ 清理 MainWindow 的引用
            _mainWindow.ScreenWallWindow = null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"屏幕墙窗口关闭异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 初始化在线主机
    /// </summary>
    private void InitializeOnlineHosts()
    {
        foreach (var host in _mainWindow.GetOnlineHosts())
        {
            var item = new ScreenItem
            {
                HostId = host.Id,
                HostName = host.Name,
                Status = "等待启动...",
                StatusColor = new SolidColorBrush(Color.FromRgb(136, 136, 136)),
                NoGameVisibility = Visibility.Visible,
                ImageVisibility = Visibility.Collapsed
            };
            
            _screenItems.Add(item);
            _hostScreenMap[host.Id] = item;
        }
    }

    /// <summary>
    /// 接收到屏幕帧
    /// </summary>
    private void OnScreenFrameReceived(string hostId, byte[] imageData, int width, int height)
    {
        if (!_hostScreenMap.ContainsKey(hostId))
        {
            _mainWindow.AddLog("屏幕墙", $"收到未知主机 {hostId} 的屏幕帧", LogLevel.Warn);
            return;
        }

        var item = _hostScreenMap[hostId];
        
        Dispatcher.Invoke(() =>
        {
            try
            {
                // ✅ 直接显示图像，不再判断是否为黑色（游戏画面也可能有大量黑色区域）
                using var ms = new MemoryStream(imageData);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
                bitmap.Freeze();

                item.CurrentFrame = bitmap;
                item.ImageVisibility = Visibility.Visible;
                item.NoGameVisibility = Visibility.Collapsed;
                item.Status = $"推流中 ({width}x{height})";
                item.StatusColor = new SolidColorBrush(Color.FromRgb(76, 175, 80)); // 绿色

                // 更新帧率统计
                item.UpdateFps();
            }
            catch (Exception ex)
            {
                item.Status = $"解码失败: {ex.Message}";
                item.StatusColor = new SolidColorBrush(Color.FromRgb(244, 67, 54)); // 红色
                _mainWindow.AddLog("屏幕墙", $"解码屏幕帧失败: {ex.Message}", LogLevel.Error);
            }
        });
    }

    /// <summary>
    /// 简单判断是否为黑色图像
    /// </summary>
    private bool IsBlackImage(byte[] imageData)
    {
        // 简单策略：如果图像数据很小（< 1KB），可能是纯黑或无效图像
        if (imageData.Length < 1024)
            return true;

        // 更精确的判断需要解码图像，这里暂时用文件大小判断
        // 正常游戏画面压缩后通常会 > 10KB
        return imageData.Length < 10 * 1024;
    }

    /// <summary>
    /// Agent状态变化
    /// </summary>
    private void OnAgentStatusChanged(string hostId, string status, bool isOnline)
    {
        if (!_hostScreenMap.ContainsKey(hostId))
        {
            if (isOnline)
            {
                // 新上线的主机，添加到屏幕墙
                Dispatcher.Invoke(() =>
                {
                    var host = _mainWindow.GetOnlineHosts().FirstOrDefault(h => h.Id == hostId);
                    if (host != null)
                    {
                        var item = new ScreenItem
                        {
                            HostId = host.Id,
                            HostName = host.Name,
                            Status = "等待启动...",
                            StatusColor = new SolidColorBrush(Color.FromRgb(136, 136, 136)),
                            NoGameVisibility = Visibility.Visible,
                            ImageVisibility = Visibility.Collapsed
                        };
                        
                        _screenItems.Add(item);
                        _hostScreenMap[host.Id] = item;
                        UpdateOnlineCount();
                    }
                });
            }
            return;
        }

        var screenItem = _hostScreenMap[hostId];
        
        Dispatcher.Invoke(() =>
        {
            if (!isOnline)
            {
                // 主机离线，移除
                _screenItems.Remove(screenItem);
                _hostScreenMap.Remove(hostId);
                UpdateOnlineCount();
            }
            else
            {
                // 更新状态
                screenItem.Status = status;
            }
        });
    }

    /// <summary>
    /// 更新在线主机数量
    /// </summary>
    private void UpdateOnlineCount()
    {
        OnlineCountText.Text = _screenItems.Count.ToString();
    }

    /// <summary>
    /// 帧率选择变化
    /// </summary>
    private void FpsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FpsComboBox.SelectedItem is ComboBoxItem item)
        {
            var text = item.Content.ToString();
            if (text != null && text.Contains("FPS"))
            {
                var fpsStr = text.Replace(" FPS", "").Trim();
                if (int.TryParse(fpsStr, out int fps))
                {
                    _currentFps = fps;
                    
                    // 如果已经在推流，重新启动以应用新帧率
                    if (_isStreaming)
                    {
                        StopAllStreaming();
                        System.Threading.Tasks.Task.Delay(500).ContinueWith(_ =>
                        {
                            Dispatcher.Invoke(() => StartAllStreaming());
                        });
                    }
                }
            }
        }
    }

    /// <summary>
    /// 全部启动
    /// </summary>
    private void StartAll_Click(object sender, RoutedEventArgs e)
    {
        StartAllStreaming();
    }

    /// <summary>
    /// 全部停止
    /// </summary>
    private void StopAll_Click(object sender, RoutedEventArgs e)
    {
        StopAllStreaming();
    }

    /// <summary>
    /// 启动所有推流
    /// </summary>
    private void StartAllStreaming()
    {
        _isStreaming = true;
        StartAllButton.IsEnabled = false;
        StopAllButton.IsEnabled = true;
        
        var intervalMs = 1000 / _currentFps; // 计算间隔（毫秒）
        
        foreach (var item in _screenItems)
        {
            item.Status = "正在启动...";
            item.StatusColor = new SolidColorBrush(Color.FromRgb(33, 150, 243)); // 蓝色
            
            // 发送启动命令到Agent
            _mainWindow.SendStartScreenStreamCommand(item.HostId, intervalMs, 70);
        }
    }

    /// <summary>
    /// 停止所有推流
    /// </summary>
    private void StopAllStreaming()
    {
        _isStreaming = false;
        StartAllButton.IsEnabled = true;
        StopAllButton.IsEnabled = false;
        
        foreach (var item in _screenItems)
        {
            item.Status = "已停止";
            item.StatusColor = new SolidColorBrush(Color.FromRgb(136, 136, 136)); // 灰色
            item.NoGameVisibility = Visibility.Visible;
            item.ImageVisibility = Visibility.Collapsed;
            item.CurrentFrame = null;
            
            // 发送停止命令到Agent
            _mainWindow.SendStopScreenStreamCommand(item.HostId);
        }
    }
}

/// <summary>
/// 屏幕项数据模型
/// </summary>
public class ScreenItem : INotifyPropertyChanged
{
    private BitmapImage? _currentFrame;
    private string _status = "";
    private Brush _statusColor = Brushes.Gray;
    private Visibility _noGameVisibility = Visibility.Visible;
    private Visibility _imageVisibility = Visibility.Collapsed;
    private string _fpsText = "0 FPS";
    private DateTime _lastFrameTime = DateTime.Now;
    private int _frameCount = 0;
    private DispatcherTimer? _fpsTimer;

    public string HostId { get; set; } = "";
    public string HostName { get; set; } = "";

    public BitmapImage? CurrentFrame
    {
        get => _currentFrame;
        set
        {
            _currentFrame = value;
            OnPropertyChanged(nameof(CurrentFrame));
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            _status = value;
            OnPropertyChanged(nameof(Status));
        }
    }

    public Brush StatusColor
    {
        get => _statusColor;
        set
        {
            _statusColor = value;
            OnPropertyChanged(nameof(StatusColor));
        }
    }

    public Visibility NoGameVisibility
    {
        get => _noGameVisibility;
        set
        {
            _noGameVisibility = value;
            OnPropertyChanged(nameof(NoGameVisibility));
        }
    }

    public Visibility ImageVisibility
    {
        get => _imageVisibility;
        set
        {
            _imageVisibility = value;
            OnPropertyChanged(nameof(ImageVisibility));
        }
    }

    public string FpsText
    {
        get => _fpsText;
        set
        {
            _fpsText = value;
            OnPropertyChanged(nameof(FpsText));
        }
    }

    public ScreenItem()
    {
        // 启动FPS计算定时器
        _fpsTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _fpsTimer.Tick += (s, e) =>
        {
            FpsText = $"{_frameCount} FPS";
            _frameCount = 0;
        };
        _fpsTimer.Start();
    }

    public void UpdateFps()
    {
        _frameCount++;
        _lastFrameTime = DateTime.Now;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

