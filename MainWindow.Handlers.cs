using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using ControlCenter.Core;
using ControlCenter.Models;
using ControlCenter.Models.Protocol;

namespace ControlCenter
{
    public partial class MainWindow
    {
        /// <summary>
        /// 订阅消息处理器的事件
        /// </summary>
        private void SubscribeToMessageEvents()
        {
            if (_messageHandler == null) return;

            _messageHandler.HostRegistered += OnHostRegistered;
            _messageHandler.StatusUpdated += OnStatusUpdated;
            _messageHandler.ScreenFrameReceived += OnScreenFrameReceived;
            _messageHandler.TaskFailed += OnTaskFailed;
            _messageHandler.TaskCompleted += OnTaskCompleted;
            _messageHandler.HeartbeatReceived += OnHeartbeatReceived;
            _messageHandler.LogMessageReceived += OnLogMessageReceived;
            _messageHandler.CheckAccountLockReceived += OnCheckAccountLockReceived; // ✅ 账号锁定查询
        }

        private void OnLogMessageReceived(string agentId, string message)
        {
            var logHost = _hosts.FirstOrDefault(h => h.Id == agentId);
            var logHostName = logHost?.Name ?? agentId;
            // 默认作为 Info 记录，不再解析原有的 complex param
            AddLog($"[{logHostName}] Agent", message, LogLevel.Info);
        }

        private void OnHeartbeatReceived(string agentId, Models.Protocol.HeartbeatData data)
        {
            var heartbeatHost = _hosts.FirstOrDefault(h => h.Id == agentId);
            if (heartbeatHost != null)
            {
                Dispatcher.Invoke(() =>
                {
                    heartbeatHost.LastHeartbeat = DateTime.Now;

                    // ✅ 同步任务状态和账号锁定
                    if (data.IsTaskRunning)
                    {
                        heartbeatHost.IsBusy = true;
                        heartbeatHost.CurrentTask = data.CurrentTask;
                        
                        // ✅ 锁定账号（如果有账号信息）
                        AddLog("账号锁定", $"[心跳同步] 收到账号信息: Steam={data.SteamAccount ?? "null"}, EA={data.EaAccount ?? "null"}", LogLevel.Info);
                        
                        if (!string.IsNullOrEmpty(data.SteamAccount) || !string.IsNullOrEmpty(data.EaAccount))
                        {
                            var lockResult = Core.AccountLockManager.Instance.LockAccount(
                                data.SteamAccount, 
                                data.EaAccount, 
                                agentId, 
                                heartbeatHost.Name);
                            var lockStatus = lockResult ? "成功" : "失败";
                            AddLog("账号锁定", $"[心跳同步] 锁定账号{lockStatus}: Steam={data.SteamAccount}, EA={data.EaAccount} (主机: {heartbeatHost.Name})", LogLevel.Info);
                        }
                        else
                        {
                            AddLog("账号锁定", $"[心跳同步] 账号信息为空，跳过锁定", LogLevel.Warn);
                        }
                    }
                    else
                    {
                        // 如果Agent报告没有任务，但ControlCenter认为有任务，说明状态不同步
                        if (heartbeatHost.IsBusy)
                        {
                            AddLog("主机", $"主机 {heartbeatHost.Name} 任务已完成（通过心跳同步）", LogLevel.Info);
                            
                            // ✅ 释放该主机的所有账号锁定
                            Core.AccountLockManager.Instance.UnlockAllByHost(agentId);
                            AddLog("账号锁定", $"已释放主机 {heartbeatHost.Name} 的所有账号锁定", LogLevel.Debug);
                        }
                        heartbeatHost.IsBusy = false;
                        heartbeatHost.CurrentTask = "";
                    }

                    // 如果主机之前是 Error 状态，心跳恢复后应该变回 Online
                    if (heartbeatHost.Status == HostStatus.Error && !heartbeatHost.IsBusy)
                    {
                        heartbeatHost.Status = HostStatus.Online;
                        AddLog("主机", $"主机 {heartbeatHost.Name} 已从错误状态恢复", LogLevel.Info);
                    }
                });
            }
        }

        private void OnTaskCompleted(string agentId)
        {
            var completedHost = _hosts.FirstOrDefault(h => h.Id == agentId);
            if (completedHost != null)
            {
                Dispatcher.Invoke(() =>
                {
                    completedHost.IsBusy = false;
                    completedHost.CurrentTask = null;
                    // ✅ 保持 Online 状态（不是 Error）
                    if (completedHost.Status == HostStatus.Error)
                    {
                        completedHost.Status = HostStatus.Online;
                    }

                    // ✅ 不在这里重置账号状态，交由 SendTaskToHostAsync 处理
                    // 释放该主机的所有账号锁定
                    Core.AccountLockManager.Instance.UnlockAllByHost(agentId);
                    AddLog("账号锁定", $"已释放主机 {completedHost.Name} 的所有账号锁定", LogLevel.Debug);
                });
                AddLog("任务", $"主机 {completedHost.Name} 任务完成", LogLevel.Info);
            }
        }

        private void OnTaskFailed(string agentId, TaskFailedData data)
        {
            var failedHost = _hosts.FirstOrDefault(h => h.Id == agentId);
            if (failedHost != null)
            {
                Dispatcher.Invoke(() =>
                {
                    failedHost.IsBusy = false;
                    failedHost.CurrentTask = $"失败: {data.Error}";
                    failedHost.Status = HostStatus.Error;
                });
                AddLog("任务", $"主机 {failedHost.Name} 任务失败: {data.Error}", LogLevel.Error);

                // 5秒后自动恢复状态
                _ = Task.Run(async () =>
                {
                    await Task.Delay(5000);
                    if (failedHost.Status == HostStatus.Error && !failedHost.IsBusy)
                    {
                        if ((DateTime.Now - failedHost.LastHeartbeat).TotalSeconds < 30)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                failedHost.Status = HostStatus.Online;
                                failedHost.CurrentTask = "";
                            });
                            AddLog("主机", $"主机 {failedHost.Name} 已自动恢复在线状态", LogLevel.Info);
                        }
                    }
                });
            }
        }

        private void OnScreenFrameReceived(string agentId, ScreenFrameData data)
        {
            try
            {
                byte[] imageData;
                try
                {
                    imageData = Convert.FromBase64String(data.ImageData);
                }
                catch (Exception ex)
                {
                    _secureLogger?.Log(Core.LogLevel.Warn, "屏幕墙", $"Base64解码失败: {ex.Message}");
                    return;
                }

                // 触发屏幕帧接收事件
                ScreenFrameReceived?.Invoke(agentId, imageData, data.Width, data.Height);
            }
            catch (Exception ex)
            {
                _secureLogger?.Log(Core.LogLevel.Error, "屏幕墙", $"处理屏幕帧失败: {ex.Message}", ex);
            }
        }

        private void OnStatusUpdated(string agentId, StatusUpdateData data)
        {
            var statusHost = _hosts.FirstOrDefault(h => h.Id == agentId);
            if (statusHost != null)
            {
                var finalStatus = !string.IsNullOrEmpty(data.DetailStatus) ? data.DetailStatus : data.Status;

                Dispatcher.Invoke(() =>
                {
                    statusHost.CurrentTask = finalStatus;

                    if (finalStatus.Contains("中") || finalStatus.Contains("启动") || finalStatus.Contains("登录") ||
                        finalStatus.Contains("获取") || finalStatus.Contains("验证"))
                    {
                        statusHost.IsBusy = true;
                    }
                });
            }
        }

        private void OnHostRegistered(string agentId, HostRegisterData data)
        {
            var hostName = string.IsNullOrEmpty(data.HostName) ? Environment.MachineName : data.HostName;
            var deviceId = data.DeviceId;
            var version = data.Version;

            if (string.IsNullOrEmpty(hostName)) hostName = "Unknown";
            
            // ✅ deviceId 必须存在，否则无法正确识别主机
            if (string.IsNullOrEmpty(deviceId))
            {
                AddLog("连接", $"主机注册失败：未提供 deviceId (主机名: {hostName})", LogLevel.Error);
                return;
            }

            // ✅ 优先使用 deviceId 查找现有主机
            AgentHost? existingHost = _hosts.FirstOrDefault(h => h.Id == deviceId);
            
            // ✅ 如果根据 deviceId 没找到，尝试根据主机名查找（用于兼容旧数据）
            if (existingHost == null)
            {
                existingHost = _hosts.FirstOrDefault(h => h.Name == $"Agent-{hostName}" || h.Name == hostName);
            }

            // ✅ 获取当前连接的 IP 地址
            string GetCurrentClientIp()
            {
                TcpClient? client = null;
                
                lock (_agentConnections) 
                {
                    // ✅ 直接使用 agentId（现在就是 deviceId）查找连接
                    if (_agentConnections.TryGetValue(agentId, out client))
                    {
                        try
                        {
                            if (client.Client.RemoteEndPoint is System.Net.IPEndPoint endPoint)
                                return endPoint.Address.ToString();
                        }
                        catch { }
                    }
                }
                
                return string.Empty;
            }

            // ✅ 确保连接映射正确（agentId 就是 deviceId）
            void EnsureConnectionMapping()
            {
                lock (_agentConnections)
                {
                    // ✅ 检查是否已经存在正确的映射
                    if (_agentConnections.ContainsKey(agentId))
                    {
                        // 映射已存在，检查流是否也存在
                        if (!_agentStreams.ContainsKey(agentId))
                        {
                            try
                            {
                                var client = _agentConnections[agentId];
                                var stream = client.GetStream();
                                _agentStreams[agentId] = stream;
                            }
                            catch (Exception ex)
                            {
                                AddLog("连接", $"获取网络流失败: {ex.Message}", LogLevel.Error);
                            }
                        }
                        return;
                    }
                    
                    // ✅ 如果映射不存在，说明出现异常（EncryptedTcpServer 应该已经创建了映射）
                    AddLog("连接", $"警告：主机 {hostName} (ID: {agentId}) 的连接映射不存在", LogLevel.Warn);
                }
            }

            // ✅ 确保连接映射正确
            EnsureConnectionMapping();
            
            // ✅ 获取当前连接的 IP 地址
            var ipAddress = GetCurrentClientIp();

            if (existingHost != null)
            {
                // ✅ 如果主机ID变化（兼容旧数据），清理旧的连接映射
                if (existingHost.Id != deviceId)
                {
                    AddLog("连接", $"主机 {existingHost.Name} 的ID从 {existingHost.Id} 更新为 {deviceId}", LogLevel.Info);
                    
                    lock (_agentConnections)
                    {
                        _agentConnections.Remove(existingHost.Id);
                        _agentStreams.Remove(existingHost.Id);
                    }
                }

                // ✅ 如果无法获取 IP 地址，保留原有的 IP 地址
                if (string.IsNullOrEmpty(ipAddress))
                {
                    ipAddress = existingHost.IpAddress;
                }

                Dispatcher.Invoke(() =>
                {
                    existingHost.Id = deviceId;
                    existingHost.Status = HostStatus.Online;
                    existingHost.LastHeartbeat = DateTime.Now;
                    if (!string.IsNullOrEmpty(hostName) && existingHost.Name != $"Agent-{hostName}")
                        existingHost.Name = $"Agent-{hostName}";
                    if (!string.IsNullOrEmpty(ipAddress))
                        existingHost.IpAddress = ipAddress;
                    
                    // ✅ 同步任务状态和账号锁定
                    if (data.IsTaskRunning)
                    {
                        existingHost.IsBusy = true;
                        existingHost.CurrentTask = data.CurrentTask;
                        AddLog("连接", $"主机 {existingHost.Name} 正在执行任务: {data.CurrentTask}", LogLevel.Warn);
                        
                        // ✅ 锁定账号（如果有账号信息）
                        AddLog("账号锁定", $"[注册同步] 收到账号信息: Steam={data.SteamAccount ?? "null"}, EA={data.EaAccount ?? "null"}", LogLevel.Info);
                        
                        if (!string.IsNullOrEmpty(data.SteamAccount) || !string.IsNullOrEmpty(data.EaAccount))
                        {
                            var lockResult = Core.AccountLockManager.Instance.LockAccount(
                                data.SteamAccount, 
                                data.EaAccount, 
                                deviceId, 
                                existingHost.Name);
                            var lockStatus = lockResult ? "成功" : "失败";
                            AddLog("账号锁定", $"[注册同步] 锁定账号{lockStatus}: Steam={data.SteamAccount}, EA={data.EaAccount} (主机: {existingHost.Name})", LogLevel.Info);
                        }
                        else
                        {
                            AddLog("账号锁定", $"[注册同步] 账号信息为空，跳过锁定", LogLevel.Warn);
                        }
                    }
                    else
                    {
                        existingHost.IsBusy = false;
                        existingHost.CurrentTask = "";
                    }
                });

                AddLog("连接", $"主机重新注册: {existingHost.Name} (ID: {deviceId.Substring(0, Math.Min(8, deviceId.Length))}..., IP: {ipAddress}, Ver: {version})", LogLevel.Info);
                
                // 保存主机列表
                SaveHostList();
            }
            else
            {
                // ✅ 创建新主机
                var host = new AgentHost
                {
                    Id = deviceId,
                    Name = $"Agent-{hostName}",
                    IpAddress = ipAddress,
                    Status = HostStatus.Online,
                    LastHeartbeat = DateTime.Now,
                    IsBusy = data.IsTaskRunning,
                    CurrentTask = data.IsTaskRunning ? data.CurrentTask : ""
                };

                Dispatcher.Invoke(() => _hosts.Add(host));
                AddLog("连接", $"新主机注册: {host.Name} (ID: {deviceId.Substring(0, Math.Min(8, deviceId.Length))}..., IP: {ipAddress}, Ver: {version})", LogLevel.Info);
                
                if (data.IsTaskRunning)
                {
                    AddLog("连接", $"主机 {host.Name} 正在执行任务: {data.CurrentTask}", LogLevel.Warn);
                    
                    // ✅ 锁定账号（如果有账号信息）
                    AddLog("账号锁定", $"[新主机注册] 收到账号信息: Steam={data.SteamAccount ?? "null"}, EA={data.EaAccount ?? "null"}", LogLevel.Info);
                    
                    if (!string.IsNullOrEmpty(data.SteamAccount) || !string.IsNullOrEmpty(data.EaAccount))
                    {
                        var lockResult = Core.AccountLockManager.Instance.LockAccount(
                            data.SteamAccount, 
                            data.EaAccount, 
                            deviceId, 
                            host.Name);
                        var lockStatus = lockResult ? "成功" : "失败";
                        AddLog("账号锁定", $"[新主机注册] 锁定账号{lockStatus}: Steam={data.SteamAccount}, EA={data.EaAccount} (主机: {host.Name})", LogLevel.Info);
                    }
                    else
                    {
                        AddLog("账号锁定", $"[新主机注册] 账号信息为空，跳过锁定", LogLevel.Warn);
                    }
                }
                
                // 保存主机列表
                SaveHostList();
            }
        }

        /// <summary>
        /// 处理账号锁定查询
        /// </summary>
        private async void OnCheckAccountLockReceived(string agentId, Models.Protocol.CheckAccountLockData data)
        {
            try
            {
                var requestingHost = _hosts.FirstOrDefault(h => h.Id == agentId);
                var requestingHostName = requestingHost?.Name ?? agentId;

                AddLog("账号锁定", $"[{requestingHostName}] 查询账号锁定: Steam={data.SteamAccount}, EA={data.EaAccount}", LogLevel.Info);

                // 检查账号是否被锁定
                var isLocked = Core.AccountLockManager.Instance.IsAccountLocked(
                    data.SteamAccount, 
                    data.EaAccount, 
                    out var lockedByHostId, 
                    out var lockedByHostName);

                // 构造响应
                var responseData = new Dictionary<string, object>
                {
                    ["requestId"] = data.RequestId,
                    ["isLocked"] = isLocked,
                    ["lockedByHostId"] = lockedByHostId ?? "",
                    ["lockedByHostName"] = lockedByHostName ?? "",
                    ["steamAccount"] = data.SteamAccount ?? "",
                    ["eaAccount"] = data.EaAccount ?? ""
                };

                if (isLocked)
                {
                    AddLog("账号锁定", $"[{requestingHostName}] 账号已被锁定: {lockedByHostName} 正在使用", LogLevel.Warn);
                }
                else
                {
                    AddLog("账号锁定", $"[{requestingHostName}] 账号未锁定，可以使用", LogLevel.Info);
                }

                // 发送响应
                if (_agentStreams.TryGetValue(agentId, out var stream))
                {
                    var message = Communication.ControlProtocol.CreateMessage(
                        Communication.ControlProtocol.CommandType.AccountLockResponse,
                        responseData);
                    await _tcpServer!.SendMessageAsync(stream, message);
                }
            }
            catch (Exception ex)
            {
                _secureLogger?.Log(Core.LogLevel.Error, "账号锁定", $"处理账号锁定查询失败: {ex.Message}", ex);
            }
        }
    }
}

