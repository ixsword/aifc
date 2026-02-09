using System;
using System.Collections.Generic;
using System.Linq;
using ControlCenter.Models;

namespace ControlCenter.Core;

/// <summary>
/// 全局任务状态管理器
/// 统一管理所有任务执行状态，避免事件回调导致的状态混乱
/// </summary>
public class TaskStateManager
{
    private static TaskStateManager? _instance;
    private static readonly object _lock = new object();
    
    // 全局状态标志
    private bool _isBatchTaskRunning = false;
    private bool _isSingleTaskRunning = false;
    
    // 任务执行映射：主机ID -> 账号ID
    private readonly Dictionary<string, string> _hostTaskMapping = new();
    
    // 账号执行映射：账号ID -> 主机ID
    private readonly Dictionary<string, string> _accountTaskMapping = new();
    
    private TaskStateManager() { }
    
    public static TaskStateManager Instance
    {
        get
        {
            if (_instance == null)
            {
                lock (_lock)
                {
                    if (_instance == null)
                    {
                        _instance = new TaskStateManager();
                    }
                }
            }
            return _instance;
        }
    }
    
    #region 批量任务状态
    
    /// <summary>
    /// 批量任务是否正在执行
    /// </summary>
    public bool IsBatchTaskRunning
    {
        get
        {
            lock (_lock)
            {
                return _isBatchTaskRunning;
            }
        }
    }
    
    /// <summary>
    /// 开始批量任务
    /// </summary>
    public bool StartBatchTask()
    {
        lock (_lock)
        {
            if (_isBatchTaskRunning)
            {
                return false; // 已经在执行
            }
            _isBatchTaskRunning = true;
            return true;
        }
    }
    
    /// <summary>
    /// 停止批量任务
    /// </summary>
    public void StopBatchTask()
    {
        lock (_lock)
        {
            _isBatchTaskRunning = false;
            // 清理所有任务映射
            _hostTaskMapping.Clear();
            _accountTaskMapping.Clear();
        }
    }
    
    #endregion
    
    #region 单个任务状态
    
    /// <summary>
    /// 单个任务是否正在执行
    /// </summary>
    public bool IsSingleTaskRunning
    {
        get
        {
            lock (_lock)
            {
                return _isSingleTaskRunning;
            }
        }
    }
    
    /// <summary>
    /// 开始单个任务
    /// </summary>
    public bool StartSingleTask()
    {
        lock (_lock)
        {
            if (_isSingleTaskRunning || _isBatchTaskRunning)
            {
                return false; // 已经有任务在执行
            }
            _isSingleTaskRunning = true;
            return true;
        }
    }
    
    /// <summary>
    /// 停止单个任务
    /// </summary>
    public void StopSingleTask()
    {
        lock (_lock)
        {
            _isSingleTaskRunning = false;
        }
    }
    
    #endregion
    
    #region 主机任务映射
    
    /// <summary>
    /// 主机是否正在执行任务
    /// </summary>
    public bool IsHostBusy(string hostId)
    {
        lock (_lock)
        {
            return _hostTaskMapping.ContainsKey(hostId);
        }
    }
    
    /// <summary>
    /// 获取主机正在执行的账号ID
    /// </summary>
    public string? GetHostCurrentAccount(string hostId)
    {
        lock (_lock)
        {
            return _hostTaskMapping.TryGetValue(hostId, out var accountId) ? accountId : null;
        }
    }
    
    /// <summary>
    /// 分配任务给主机
    /// </summary>
    public bool AssignTaskToHost(string hostId, string accountId)
    {
        lock (_lock)
        {
            // 检查主机是否已经在执行任务
            if (_hostTaskMapping.ContainsKey(hostId))
            {
                return false;
            }
            
            // 检查账号是否已经在执行
            if (_accountTaskMapping.ContainsKey(accountId))
            {
                return false;
            }
            
            _hostTaskMapping[hostId] = accountId;
            _accountTaskMapping[accountId] = hostId;
            return true;
        }
    }
    
    /// <summary>
    /// 释放主机任务
    /// </summary>
    public void ReleaseHostTask(string hostId)
    {
        lock (_lock)
        {
            if (_hostTaskMapping.TryGetValue(hostId, out var accountId))
            {
                _hostTaskMapping.Remove(hostId);
                _accountTaskMapping.Remove(accountId);
            }
        }
    }
    
    #endregion
    
    #region 账号任务映射
    
    /// <summary>
    /// 账号是否正在执行任务
    /// </summary>
    public bool IsAccountBusy(string accountId)
    {
        lock (_lock)
        {
            return _accountTaskMapping.ContainsKey(accountId);
        }
    }
    
    /// <summary>
    /// 获取账号正在执行的主机ID
    /// </summary>
    public string? GetAccountCurrentHost(string accountId)
    {
        lock (_lock)
        {
            return _accountTaskMapping.TryGetValue(accountId, out var hostId) ? hostId : null;
        }
    }
    
    /// <summary>
    /// 释放账号任务
    /// </summary>
    public void ReleaseAccountTask(string accountId)
    {
        lock (_lock)
        {
            if (_accountTaskMapping.TryGetValue(accountId, out var hostId))
            {
                _accountTaskMapping.Remove(accountId);
                _hostTaskMapping.Remove(hostId);
            }
        }
    }
    
    #endregion
    
    #region 状态查询
    
    /// <summary>
    /// 是否有任何任务正在执行
    /// </summary>
    public bool HasAnyTaskRunning()
    {
        lock (_lock)
        {
            return _isBatchTaskRunning || _isSingleTaskRunning || _hostTaskMapping.Any();
        }
    }
    
    /// <summary>
    /// 获取所有忙碌的主机ID
    /// </summary>
    public List<string> GetBusyHosts()
    {
        lock (_lock)
        {
            return _hostTaskMapping.Keys.ToList();
        }
    }
    
    /// <summary>
    /// 获取所有忙碌的账号ID
    /// </summary>
    public List<string> GetBusyAccounts()
    {
        lock (_lock)
        {
            return _accountTaskMapping.Keys.ToList();
        }
    }
    
    /// <summary>
    /// 清理所有状态（用于程序退出或异常恢复）
    /// </summary>
    public void ClearAllStates()
    {
        lock (_lock)
        {
            _isBatchTaskRunning = false;
            _isSingleTaskRunning = false;
            _hostTaskMapping.Clear();
            _accountTaskMapping.Clear();
        }
    }
    
    #endregion
}

