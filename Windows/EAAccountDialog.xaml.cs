using System.Windows;
using MessageBox = System.Windows.MessageBox;
using ControlCenter.Models;

namespace ControlCenter.Windows;

/// <summary>
/// EA任务账号添加/编辑对话框
/// </summary>
public partial class EAAccountDialog : Window
{
    public EATaskAccount Account { get; private set; }
    public bool IsEditMode { get; private set; }

    public EAAccountDialog(EATaskAccount? account = null)
    {
        InitializeComponent();
        
        if (account != null)
        {
            // 编辑模式
            Account = account;
            IsEditMode = true;
            Title = "编辑EA任务账号";
        }
        else
        {
            // 添加模式
            Account = new EATaskAccount
            {
                Status = TaskAccountStatus.Idle
            };
            IsEditMode = false;
            Title = "添加EA任务账号";
        }
        
        // 绑定数据
        DataContext = Account;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 验证输入
        if (string.IsNullOrWhiteSpace(Account.SteamAccount))
        {
            MessageBox.Show("请输入Steam账号", "验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            SteamAccountTextBox.Focus();
            return;
        }
        
        if (string.IsNullOrWhiteSpace(Account.SteamPassword))
        {
            MessageBox.Show("请输入Steam密码", "验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            SteamPasswordTextBox.Focus();
            return;
        }
        
        if (string.IsNullOrWhiteSpace(Account.EaAccount))
        {
            MessageBox.Show("请输入EA账号", "验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            EaAccountTextBox.Focus();
            return;
        }
        
        if (string.IsNullOrWhiteSpace(Account.EaPassword))
        {
            MessageBox.Show("请输入EA密码", "验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            EaPasswordTextBox.Focus();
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

