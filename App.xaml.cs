using System;
using System.Configuration;
using System.Data;
using System.Windows;

namespace ControlCenter;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    private Services.DatabaseService? _databaseService;
    private Core.SecureLogger? _secureLogger;
    
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        
        try
        {
            // 初始化日志系统
            _secureLogger = new Core.SecureLogger("logs");
            _secureLogger.Log(Core.LogLevel.Info, "System", "Control Center 启动中...");
            
            // 初始化加密数据库服务
            var dbKey = Core.DatabaseKeyManager.GetDatabaseKey();
            _databaseService = new Services.DatabaseService("control.db", dbKey);
            _secureLogger.Log(Core.LogLevel.Info, "System", "数据库服务初始化成功");
            
            // 创建主窗口并传递数据库服务和日志系统
            var mainWindow = new MainWindow(_databaseService, _secureLogger);
            mainWindow.Show();
            
            _secureLogger.Log(Core.LogLevel.Info, "System", "Control Center 启动完成");
        }
        catch (Exception ex)
        {
            _secureLogger?.Log(Core.LogLevel.Error, "System", "启动失败", ex);
            System.Windows.MessageBox.Show($"初始化失败: {ex.Message}\n\n程序将退出。", 
                "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }
    
    protected override void OnExit(ExitEventArgs e)
    {
        _secureLogger?.Log(Core.LogLevel.Info, "System", "Control Center 正在退出...");
        _databaseService?.Dispose();
        base.OnExit(e);
    }
}

