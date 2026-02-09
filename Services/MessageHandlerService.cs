using System.Text.Json;
using ControlCenter.Communication;
using ControlCenter.Core;
using ControlCenter.Models.Protocol;

namespace ControlCenter.Services;

/// <summary>
/// 消息处理服务
/// 负责解析协议消息并分发强类型事件
/// </summary>
public class MessageHandlerService
{
    private readonly SecureLogger _logger;

    // 定义强类型事件
    public event Action<string, HostRegisterData>? HostRegistered;
    public event Action<string, StatusUpdateData>? StatusUpdated;
    public event Action<string, ScreenFrameData>? ScreenFrameReceived;
    public event Action<string, TaskFailedData>? TaskFailed;
    public event Action<string>? TaskCompleted;
    public event Action<string, string>? LogMessageReceived;
    public event Action<string, HeartbeatData>? HeartbeatReceived; // ✅ 改为传递心跳数据
    public event Action<string, CheckAccountLockData>? CheckAccountLockReceived; // ✅ 账号锁定查询

    public MessageHandlerService(SecureLogger logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 处理来自Agent的消息
    /// </summary>
    /// <param name="agentId">Agent ID</param>
    /// <param name="message">协议消息</param>
    public void HandleMessage(string agentId, ControlProtocol.Message message)
    {
        try
        {
            var cmd = message.Cmd.ToLower();

            switch (cmd)
            {
                case "registerhost":
                    var registerData = ParseParams<HostRegisterData>(message.Params);
                    if (registerData != null) HostRegistered?.Invoke(agentId, registerData);
                    break;

                case "statusupdate":
                    var statusData = ParseParams<StatusUpdateData>(message.Params);
                    if (statusData != null) StatusUpdated?.Invoke(agentId, statusData);
                    break;

                case "screenframe":
                    // 使用强类型解析，避免手动类型转换地狱
                    var frameData = ParseParams<ScreenFrameData>(message.Params);
                    if (frameData != null) ScreenFrameReceived?.Invoke(agentId, frameData);
                    break;

                case "taskfailed":
                    var failData = ParseParams<TaskFailedData>(message.Params);
                    if (failData != null) TaskFailed?.Invoke(agentId, failData);
                    break;

                case "taskcompleted":
                    TaskCompleted?.Invoke(agentId);
                    break;

                case "heartbeat":
                    // ✅ 解析心跳数据（包含任务状态）
                    var heartbeatData = ParseParams<HeartbeatData>(message.Params);
                    if (heartbeatData != null) HeartbeatReceived?.Invoke(agentId, heartbeatData);
                    break;

                case "logmessage":
                    if (message.Params != null && message.Params.TryGetValue("message", out var logMsgObj))
                    {
                        LogMessageReceived?.Invoke(agentId, logMsgObj?.ToString() ?? "");
                    }
                    break;

                case "checkaccountlock":
                    // ✅ 账号锁定查询
                    var checkLockData = ParseParams<CheckAccountLockData>(message.Params);
                    if (checkLockData != null) CheckAccountLockReceived?.Invoke(agentId, checkLockData);
                    break;

                default:
                    // 忽略未知命令或不重要的命令
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Log(Core.LogLevel.Error, "Protocol", $"消息处理异常 [{message.Cmd}]: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// 通用参数解析器
    /// 将 Dictionary<string, object> 转换为强类型对象
    /// </summary>
    private T? ParseParams<T>(Dictionary<string, object>? parameters)
    {
        if (parameters == null) return default;

        try
        {
            // 通过 JSON 序列化再反序列化，自动处理类型转换（如 JsonElement -> int/string）
            // 虽然有性能损耗，但对于控制端 UI 逻辑来说，代码的可读性和健壮性远比微秒级性能重要
            var json = JsonSerializer.Serialize(parameters);
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (Exception ex)
        {
            _logger.Log(Core.LogLevel.Warn, "Protocol", $"参数解析失败 ({typeof(T).Name}): {ex.Message}");
            return default;
        }
    }
}

