using System.Windows;
using MessageBox = System.Windows.MessageBox;
using ControlCenter.Models;
using ControlCenter.Services;

namespace ControlCenter.Windows;

/// <summary>
/// EA授权账号管理窗口
/// </summary>
public partial class EAAuthAccountWindow : Window
{
    private readonly EAAuthAccountService _accountService;

    public EAAuthAccountWindow(EAAuthAccountService accountService)
    {
        InitializeComponent();
        _accountService = accountService;
        AccountDataGrid.ItemsSource = _accountService.Accounts;
    }

    private void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new EAAuthAccountDialog
        {
            Owner = this
        };
        
        if (dialog.ShowDialog() == true)
        {
            _accountService.AddAccount(dialog.Account);
        }
    }

    private void EditAccount_Click(object sender, RoutedEventArgs e)
    {
        var selected = AccountDataGrid.SelectedItem as EAAuthAccount;
        if (selected == null)
        {
            MessageBox.Show("请先选择一个账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        var dialog = new EAAuthAccountDialog(selected)
        {
            Owner = this
        };
        
        if (dialog.ShowDialog() == true)
        {
            // 更新账号（保持ID不变）
            var updatedAccount = dialog.Account;
            updatedAccount.Id = selected.Id;
            updatedAccount.IsActive = selected.IsActive; // 保持启用状态不变
            updatedAccount.LastUsed = selected.LastUsed;
            updatedAccount.UsageCount = selected.UsageCount;
            _accountService.UpdateAccount(updatedAccount);
        }
    }

    private void DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        var selected = AccountDataGrid.SelectedItem as EAAuthAccount;
        if (selected == null)
        {
            MessageBox.Show("请先选择一个账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        if (MessageBox.Show($"确定要删除账号 {selected.EaAccount} 吗？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _accountService.RemoveAccount(selected.Id);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

