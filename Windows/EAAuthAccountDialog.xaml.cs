using System.Windows;
using MessageBox = System.Windows.MessageBox;
using ControlCenter.Models;

namespace ControlCenter.Windows;

/// <summary>
/// EA授权账号添加/编辑对话框
/// </summary>
public partial class EAAuthAccountDialog : Window
{
    public EAAuthAccount Account { get; private set; }
    public bool IsEditMode { get; private set; }

    public EAAuthAccountDialog(EAAuthAccount? account = null)
    {
        InitializeComponent();
        
        if (account != null)
        {
            // 编辑模式
            Account = account;
            IsEditMode = true;
            Title = "编辑EA授权账号";
        }
        else
        {
            // 添加模式
            Account = new EAAuthAccount
            {
                IsActive = true
            };
            IsEditMode = false;
            Title = "添加EA授权账号";
        }
        
        // 绑定数据
        DataContext = Account;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 验证输入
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

