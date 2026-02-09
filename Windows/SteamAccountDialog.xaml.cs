using System.Windows;
using MessageBox = System.Windows.MessageBox;
using ControlCenter.Models;

namespace ControlCenter.Windows;

/// <summary>
/// Steam维护账号添加/编辑对话框
/// </summary>
public partial class SteamAccountDialog : Window
{
    public SteamMaintenanceAccount Account { get; private set; }
    public bool IsEditMode { get; private set; }

    public SteamAccountDialog(SteamMaintenanceAccount? account = null)
    {
        InitializeComponent();
        
        if (account != null)
        {
            // 编辑模式
            Account = account;
            IsEditMode = true;
            Title = "编辑Steam维护账号";
        }
        else
        {
            // 添加模式
            Account = new SteamMaintenanceAccount
            {
                IsActive = true
            };
            IsEditMode = false;
            Title = "添加Steam维护账号";
        }
        
        // 绑定数据
        DataContext = Account;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 验证输入
        if (string.IsNullOrWhiteSpace(Account.Username))
        {
            MessageBox.Show("请输入Steam账号", "验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            UsernameTextBox.Focus();
            return;
        }
        
        if (string.IsNullOrWhiteSpace(Account.Password))
        {
            MessageBox.Show("请输入Steam密码", "验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            PasswordTextBox.Focus();
            return;
        }
        
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

