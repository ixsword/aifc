using System;
using System.Collections.Generic;
using System.Linq;

namespace ControlCenter.Core;

/// <summary>
/// 全局账号锁定管理器（单例模式）
/// 负责维护 Steam 和 EA 账号的锁定状态，防止多个 Agent 同时使用同一个账号
/// </summary>
public class AccountLockManager
{
    private static readonly Lazy<AccountLockManager> _instance = new Lazy<AccountLockManager>(() => new AccountLockManager());
    private readonly object _lock = new object();

    // Key: AccountIdentifier (Steam或EA账号), Value: (HostId, HostName)
    private readonly Dictionary<string, (string hostId, string hostName)> _lockedAccounts = new Dictionary<string, (string, string)>();

    // Key: HostId, Value: HashSet<AccountIdentifier> (该主机锁定的所有账号)
    private readonly Dictionary<string, HashSet<string>> _hostLocks = new Dictionary<string, HashSet<string>>();

    public static AccountLockManager Instance => _instance.Value;

    private AccountLockManager() { }

    /// <summary>
    /// 锁定账号（Steam 或 EA 账号，或两者都锁定）
    /// </summary>
    /// <param name="steamAccount">Steam 账号</param>
    /// <param name="eaAccount">EA 账号</param>
    /// <param name="hostId">主机 ID</param>
    /// <param name="hostName">主机名称</param>
    /// <returns>是否成功锁定（如果已被其他主机锁定则返回 false）</returns>
    public bool LockAccount(string? steamAccount, string? eaAccount, string hostId, string hostName)
    {
        lock (_lock)
        {
            var accountsToLock = new List<string>();
            
            if (!string.IsNullOrEmpty(steamAccount))
                accountsToLock.Add($"steam:{steamAccount}");
            
            if (!string.IsNullOrEmpty(eaAccount))
                accountsToLock.Add($"ea:{eaAccount}");

            if (accountsToLock.Count == 0)
                return false;

            // 检查是否已被其他主机锁定
            foreach (var account in accountsToLock)
            {
                if (_lockedAccounts.TryGetValue(account, out var locker) && locker.hostId != hostId)
                {
                    // 已被其他主机锁定
                    return false;
                }
            }

            // 锁定所有账号
            foreach (var account in accountsToLock)
            {
                _lockedAccounts[account] = (hostId, hostName);
            }

            // 记录主机锁定的账号
            if (!_hostLocks.ContainsKey(hostId))
            {
                _hostLocks[hostId] = new HashSet<string>();
            }
            
            foreach (var account in accountsToLock)
            {
                _hostLocks[hostId].Add(account);
            }

            return true;
        }
    }

    /// <summary>
    /// 检查账号是否被锁定
    /// </summary>
    /// <param name="steamAccount">Steam 账号</param>
    /// <param name="eaAccount">EA 账号</param>
    /// <param name="lockedByHostId">锁定该账号的主机 ID</param>
    /// <param name="lockedByHostName">锁定该账号的主机名称</param>
    /// <returns>是否被锁定</returns>
    public bool IsAccountLocked(string? steamAccount, string? eaAccount, out string? lockedByHostId, out string? lockedByHostName)
    {
        lock (_lock)
        {
            lockedByHostId = null;
            lockedByHostName = null;

            if (!string.IsNullOrEmpty(steamAccount))
            {
                var key = $"steam:{steamAccount}";
                if (_lockedAccounts.TryGetValue(key, out var locker))
                {
                    lockedByHostId = locker.hostId;
                    lockedByHostName = locker.hostName;
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(eaAccount))
            {
                var key = $"ea:{eaAccount}";
                if (_lockedAccounts.TryGetValue(key, out var locker))
                {
                    lockedByHostId = locker.hostId;
                    lockedByHostName = locker.hostName;
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// 解锁指定主机的所有账号
    /// </summary>
    /// <param name="hostId">主机 ID</param>
    public void UnlockAllByHost(string hostId)
    {
        lock (_lock)
        {
            if (_hostLocks.TryGetValue(hostId, out var accounts))
            {
                foreach (var account in accounts)
                {
                    _lockedAccounts.Remove(account);
                }
                _hostLocks.Remove(hostId);
            }
        }
    }

    /// <summary>
    /// 获取所有锁定的账号信息（用于调试）
    /// </summary>
    public Dictionary<string, (string hostId, string hostName)> GetAllLockedAccounts()
    {
        lock (_lock)
        {
            return new Dictionary<string, (string hostId, string hostName)>(_lockedAccounts);
        }
    }
}
