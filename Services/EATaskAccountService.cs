using System.Collections.ObjectModel;
using ControlCenter.Models;

namespace ControlCenter.Services;

/// <summary>
/// EA任务账号管理服务（使用加密数据库）
/// </summary>
public class EATaskAccountService
{
    private readonly DatabaseService _db;
    private readonly ObservableCollection<EATaskAccount> _accounts = new();
    
    public ObservableCollection<EATaskAccount> Accounts => _accounts;
    
    public EATaskAccountService(DatabaseService db)
    {
        _db = db;
        
        // ✅ 启动时重置异常状态（程序崩溃导致的"执行中"状态）
        ResetAbnormalStatus();
        
        LoadAccounts();
    }
    
    /// <summary>
    /// 重置异常状态（程序崩溃后的恢复）
    /// </summary>
    private void ResetAbnormalStatus()
    {
        var accounts = _db.GetAllTaskAccounts();
        
        foreach (var account in accounts)
        {
            // 如果状态是"执行中"，重置为"错误"
            if (account.Status == TaskAccountStatus.Running)
            {
                account.Status = TaskAccountStatus.Error;
                account.ErrorMessage = "程序异常退出，任务未完成";
                account.TaskCompleteTime = DateTime.Now;
                _db.UpdateTaskAccount(account);
            }
        }
    }
    
    /// <summary>
    /// 从数据库加载账号
    /// </summary>
    private void LoadAccounts()
    {
        var accounts = _db.GetAllTaskAccounts();
        _accounts.Clear();
        foreach (var account in accounts)
        {
            _accounts.Add(account);
        }
    }
    
    /// <summary>
    /// 刷新账号列表（公开方法，用于UI刷新）
    /// </summary>
    public void RefreshAccounts()
    {
        LoadAccounts();
    }
    
    /// <summary>
    /// 添加账号（保存到加密数据库）
    /// </summary>
    public void AddAccount(EATaskAccount account)
    {
        _db.AddTaskAccount(account);
        
        // 重新加载以获取数据库生成的ID
        LoadAccounts();
    }
    
    /// <summary>
    /// 删除账号（从加密数据库删除）
    /// </summary>
    public void RemoveAccount(int id)
    {
        _db.DeleteTaskAccount(id);
        
        var account = _accounts.FirstOrDefault(a => a.Id == id);
        if (account != null)
        {
            _accounts.Remove(account);
        }
    }
    
    /// <summary>
    /// 更新账号（保存到加密数据库）
    /// </summary>
    public void UpdateAccount(EATaskAccount account)
    {
        _db.UpdateTaskAccount(account);
        
        var existing = _accounts.FirstOrDefault(a => a.Id == account.Id);
        if (existing != null)
        {
            var index = _accounts.IndexOf(existing);
            _accounts[index] = account;
        }
    }
    
    /// <summary>
    /// 获取下一个可用的账号（未完成且不在执行状态）
    /// </summary>
    public EATaskAccount? GetNextAvailableAccount()
    {
        // ✅ 从数据库重新加载最新状态
        LoadAccounts();
        
        var availableAccounts = _accounts
            .Where(a => a.Status == TaskAccountStatus.Idle || 
                       a.Status == TaskAccountStatus.Completed || 
                       a.Status == TaskAccountStatus.Error)
            .OrderBy(a => a.Status == TaskAccountStatus.Idle ? 0 : 1) // 优先选择空闲账号
            .ThenBy(a => a.TaskStartTime ?? DateTime.MinValue)
            .ToList();
        
        return availableAccounts.FirstOrDefault();
    }
    
    /// <summary>
    /// 获取所有可用账号（未完成且不在执行状态）
    /// </summary>
    public List<EATaskAccount> GetAvailableAccounts()
    {
        return _accounts
            .Where(a => a.Status == TaskAccountStatus.Idle || 
                       a.Status == TaskAccountStatus.Completed || 
                       a.Status == TaskAccountStatus.Error)
            .ToList();
    }
    
    /// <summary>
    /// 根据主机ID查找正在使用的账号
    /// </summary>
    public EATaskAccount? GetAccountByHostId(string hostId)
    {
        return _accounts.FirstOrDefault(a => a.CurrentHostId == hostId && a.Status == TaskAccountStatus.Running);
    }
    
    /// <summary>
    /// 设置账号状态为任务中（保存到加密数据库）
    /// </summary>
    public void SetAccountRunning(int accountId, string hostId)
    {
        var account = _accounts.FirstOrDefault(a => a.Id == accountId);
        if (account != null)
        {
            account.Status = TaskAccountStatus.Running;
            account.CurrentHostId = hostId;
            account.TaskStartTime = DateTime.Now;
            account.ErrorMessage = null;
            
            _db.UpdateTaskAccount(account);
        }
    }
    
    /// <summary>
    /// 设置账号状态为完成（保存到加密数据库）
    /// </summary>
    public void SetAccountCompleted(int accountId)
    {
        var account = _accounts.FirstOrDefault(a => a.Id == accountId);
        if (account != null)
        {
            account.Status = TaskAccountStatus.Completed;
            account.TaskCompleteTime = DateTime.Now;
            account.CurrentHostId = null;
            
            _db.UpdateTaskAccount(account);
        }
    }
    
    /// <summary>
    /// 设置账号状态为异常（保存到加密数据库）
    /// </summary>
    public void SetAccountError(int accountId, string errorMessage)
    {
        var account = _accounts.FirstOrDefault(a => a.Id == accountId);
        if (account != null)
        {
            account.Status = TaskAccountStatus.Error;
            account.ErrorMessage = errorMessage;
            account.CurrentHostId = null;
            
            _db.UpdateTaskAccount(account);
        }
    }
    
    /// <summary>
    /// 重置账号状态为空闲（保存到加密数据库）
    /// </summary>
    public void ResetAccountToIdle(int accountId)
    {
        var account = _accounts.FirstOrDefault(a => a.Id == accountId);
        if (account != null)
        {
            account.Status = TaskAccountStatus.Idle;
            account.CurrentHostId = null;
            account.TaskStartTime = null;
            account.TaskCompleteTime = null;
            account.ErrorMessage = null;
            
            _db.UpdateTaskAccount(account);
        }
    }
}

