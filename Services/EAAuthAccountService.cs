using System.Collections.ObjectModel;
using ControlCenter.Models;

namespace ControlCenter.Services;

/// <summary>
/// EA授权账号管理服务（使用加密数据库）
/// </summary>
public class EAAuthAccountService
{
    private readonly DatabaseService _db;
    private readonly ObservableCollection<EAAuthAccount> _accounts = new();
    
    public ObservableCollection<EAAuthAccount> Accounts => _accounts;
    
    public EAAuthAccountService(DatabaseService db)
    {
        _db = db;
        LoadAccounts();
    }
    
    /// <summary>
    /// 从数据库加载账号
    /// </summary>
    private void LoadAccounts()
    {
        var accounts = _db.GetAllEAAuthAccounts();
        _accounts.Clear();
        foreach (var account in accounts)
        {
            _accounts.Add(account);
        }
    }
    
    /// <summary>
    /// 添加账号（保存到加密数据库）
    /// </summary>
    public void AddAccount(EAAuthAccount account)
    {
        _db.AddEAAuthAccount(account);
        LoadAccounts();
    }
    
    /// <summary>
    /// 删除账号（从加密数据库删除）
    /// </summary>
    public void RemoveAccount(int id)
    {
        _db.DeleteEAAuthAccount(id);
        
        var account = _accounts.FirstOrDefault(a => a.Id == id);
        if (account != null)
        {
            _accounts.Remove(account);
        }
    }
    
    /// <summary>
    /// 更新账号（保存到加密数据库）
    /// </summary>
    public void UpdateAccount(EAAuthAccount account)
    {
        _db.UpdateEAAuthAccount(account);
        
        var existing = _accounts.FirstOrDefault(a => a.Id == account.Id);
        if (existing != null)
        {
            var index = _accounts.IndexOf(existing);
            _accounts[index] = account;
        }
    }
    
    /// <summary>
    /// 获取下一个可用的账号（轮询策略，保存到数据库）
    /// </summary>
    public EAAuthAccount? GetNextAvailableAccount()
    {
        var activeAccounts = _accounts.Where(a => a.IsActive).OrderBy(a => a.LastUsed).ToList();
        if (activeAccounts.Count == 0) return null;
        
        var account = activeAccounts.First();
        account.LastUsed = DateTime.Now;
        account.UsageCount++;
        
        _db.UpdateEAAuthAccount(account);
        return account;
    }
    
    /// <summary>
    /// 获取所有可用账号
    /// </summary>
    public List<EAAuthAccount> GetAvailableAccounts()
    {
        return _accounts.Where(a => a.IsActive).ToList();
    }
}

