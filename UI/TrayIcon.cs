using System.Windows;
using System.Windows.Forms;

namespace ControlCenter.UI;

public class TrayIcon : IDisposable
{
    private NotifyIcon? _notifyIcon;
    private MainWindow? _mainWindow;
    private bool _isDisposed = false;

    public TrayIcon(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        InitializeTrayIcon();
    }

    private void InitializeTrayIcon()
    {
        // 尝试加载图标文件
        System.Drawing.Icon? icon = null;
        try
        {
            var exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            var exeDir = System.IO.Path.GetDirectoryName(exePath);
            var iconPath = System.IO.Path.Combine(exeDir ?? "", "logo-server.ico");
            
            if (System.IO.File.Exists(iconPath))
            {
                icon = new System.Drawing.Icon(iconPath);
            }
            else
            {
                // 尝试从资源加载
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                var resourceName = assembly.GetManifestResourceNames().FirstOrDefault(n => n.Contains("logo-server.ico"));
                if (resourceName != null)
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream != null)
                    {
                        icon = new System.Drawing.Icon(stream);
                    }
                }
            }
        }
        catch
        {
            // 忽略图标加载错误
        }
        
        _notifyIcon = new NotifyIcon
        {
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Text = "好多鱼控制端",
            Visible = true
        };

        // 创建右键菜单
        var contextMenu = new ContextMenuStrip();
        
        var showMenuItem = new ToolStripMenuItem("显示主窗口");
        showMenuItem.Click += (s, e) => ShowMainWindow();
        contextMenu.Items.Add(showMenuItem);

        contextMenu.Items.Add(new ToolStripSeparator());

        var exitMenuItem = new ToolStripMenuItem("退出");
        exitMenuItem.Click += (s, e) => ExitApplication();
        contextMenu.Items.Add(exitMenuItem);

        _notifyIcon.ContextMenuStrip = contextMenu;
        _notifyIcon.DoubleClick += (s, e) => ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;

        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            _mainWindow.Show();
            _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
        });
    }

    private void ExitApplication()
    {
        System.Windows.Application.Current.Shutdown();
    }

    public void UpdateIcon(System.Drawing.Icon icon)
    {
        if (_notifyIcon != null)
        {
            _notifyIcon.Icon = icon;
        }
    }

    public void UpdateToolTip(string text)
    {
        if (_notifyIcon != null)
        {
            _notifyIcon.Text = text;
        }
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            _notifyIcon?.Dispose();
            _isDisposed = true;
        }
    }
}

