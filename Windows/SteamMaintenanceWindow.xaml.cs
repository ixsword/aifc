using System.Windows;
using MessageBox = System.Windows.MessageBox;
using ControlCenter.Models;
using ControlCenter.Services;

namespace ControlCenter.Windows;

/// <summary>
/// Steam维护账号管理窗口
/// </summary>
public partial class SteamMaintenanceWindow : Window
{
    private readonly SteamMaintenanceAccountService _accountService;

    public SteamMaintenanceWindow(SteamMaintenanceAccountService accountService)
    {
        InitializeComponent();
        _accountService = accountService;
        AccountDataGrid.ItemsSource = _accountService.Accounts;
    }

    private void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SteamAccountDialog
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
        var selected = AccountDataGrid.SelectedItem as SteamMaintenanceAccount;
        if (selected == null)
        {
            MessageBox.Show("请先选择一个账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        var dialog = new SteamAccountDialog(selected)
        {
            Owner = this
        };
        
        if (dialog.ShowDialog() == true)
        {
            // 更新账号（保持ID不变）
            var updatedAccount = dialog.Account;
            updatedAccount.Id = selected.Id;
            _accountService.UpdateAccount(updatedAccount);
        }
    }

    private void DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        var selected = AccountDataGrid.SelectedItem as SteamMaintenanceAccount;
        if (selected == null)
        {
            MessageBox.Show("请先选择一个账号", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        
        if (MessageBox.Show($"确定要删除账号 {selected.Username} 吗？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _accountService.RemoveAccount(selected.Id);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

