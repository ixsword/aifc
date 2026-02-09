using System.Collections.Concurrent;
using ControlCenter.Communication;
using ControlCenter.Models;

namespace ControlCenter.Services;

/// <summary>
/// 游戏安装服务 - 管理多主机游戏安装任务
/// </summary>
public class GameInstallService
{
    private readonly SteamMaintenanceAccountService _accountService;
    private readonly ConcurrentDictionary<string, Task> _runningTasks = new();
    private readonly ConcurrentDictionary<string, string> _hostAccountMap = new(); // hostId -> accountUsername
    
    public GameInstallService(SteamMaintenanceAccountService accountService)
    {
        _accountService = accountService;
    }
    
    /// <summary>
    /// 批量安装游戏（多主机，账号轮询分配）
    /// </summary>
    public async Task BatchInstallGameAsync(
        List<AgentHost> hosts,
        string? installPath = null,
        Func<string, ControlProtocol.Message, Task<bool>>? sendCommandFunc = null)
    {
        if (hosts.Count == 0) return;
        
        var availableAccounts = _accountService.GetAvailableAccounts();
        if (availableAccounts.Count == 0)
        {
            throw new Exception("没有可用的Steam维护账号");
        }
        
        // 账号轮询分配策略
        var accountQueue = new Queue<SteamMaintenanceAccount>(availableAccounts);
        var hostTasks = new List<Task>();
        
        foreach (var host in hosts)
        {
            // 获取下一个可用账号（如果账号不够，等待前面的任务完成）
            var account = await GetNextAvailableAccountAsync(accountQueue, host.Id);
            if (account == null) continue;
            
            // 记录主机-账号映射
            _hostAccountMap[host.Id] = account.Username;
            
            // 创建安装任务
            var task = Task.Run(async () =>
            {
                try
                {
                    await InstallGameOnHostAsync(host, account, installPath, sendCommandFunc);
                }
                finally
                {
                    // 任务完成后，账号可以再次使用
                    _hostAccountMap.TryRemove(host.Id, out _);
                }
            });
            
            _runningTasks[host.Id] = task;
            hostTasks.Add(task);
        }
        
        // 等待所有任务完成
        await Task.WhenAll(hostTasks);
    }
    
    /// <summary>
    /// 获取下一个可用账号（轮询策略）
    /// </summary>
    private async Task<SteamMaintenanceAccount?> GetNextAvailableAccountAsync(
        Queue<SteamMaintenanceAccount> accountQueue,
        string hostId)
    {
        // 如果队列为空，从服务重新获取
        if (accountQueue.Count == 0)
        {
            var accounts = _accountService.GetAvailableAccounts();
            foreach (var acc in accounts)
            {
                accountQueue.Enqueue(acc);
            }
        }
        
        // 如果仍然为空，等待其他任务释放账号
        if (accountQueue.Count == 0)
        {
            // 等待最多30秒
            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(1000);
                var accounts = _accountService.GetAvailableAccounts()
                    .Where(a => !_hostAccountMap.Values.Contains(a.Username))
                    .ToList();
                
                if (accounts.Count > 0)
                {
                    foreach (var acc in accounts)
                    {
                        accountQueue.Enqueue(acc);
                    }
                    break;
                }
            }
        }
        
        if (accountQueue.Count == 0) return null;
        
        return accountQueue.Dequeue();
    }
    
    /// <summary>
    /// 在指定主机上安装游戏
    /// </summary>
    private async Task InstallGameOnHostAsync(
        AgentHost host,
        SteamMaintenanceAccount account,
        string? installPath,
        Func<string, ControlProtocol.Message, Task<bool>>? sendCommandFunc)
    {
        if (sendCommandFunc == null) return;
        
        var message = ControlProtocol.CreateMessage(
            ControlProtocol.CommandType.InstallGame,
            new Dictionary<string, object>
            {
                ["steamAccount"] = account.Username,
                ["steamPassword"] = account.Password,
                ["installPath"] = installPath ?? ""
            }
        );
        
        await sendCommandFunc(host.Id, message);
    }
    
    /// <summary>
    /// 批量更新游戏
    /// </summary>
    public async Task BatchUpdateGameAsync(
        List<AgentHost> hosts,
        string? installPath = null,
        Func<string, ControlProtocol.Message, Task<bool>>? sendCommandFunc = null)
    {
        // 更新游戏逻辑与安装相同
        await BatchInstallGameAsync(hosts, installPath, sendCommandFunc);
    }
}

