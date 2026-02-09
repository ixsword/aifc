using System.Text.Json;

namespace ControlCenter.Communication;

/// <summary>
/// 控制协议定义 - 与控制端保持一致
/// </summary>
public static class ControlProtocol
{
    /// <summary>
    /// 命令类型
    /// </summary>
    public enum CommandType
    {
        // 控制端 -> 被控端
        StartTask,          // 开始任务
        StopTask,           // 停止任务
        GetStatus,          // 获取状态
        GetScreenshot,     // 获取截图
        UpdateAccount,     // 更新账号
        InstallGame,       // 安装游戏
        UpdateGame,        // 更新游戏
        InstallSteam,      // 安装Steam
        StartScreenStream, // 启动屏幕推流
        StopScreenStream,  // 停止屏幕推流
        
        // 被控端 -> 控制端
        StatusUpdate,       // 状态更新
        TaskCompleted,      // 任务完成
        TaskFailed,         // 任务失败
        ScreenshotData,     // 截图数据
        ScreenFrame,        // 屏幕帧数据
        Heartbeat,          // 心跳
        LogMessage,         // 日志消息
        RegisterHost,       // 注册主机
        
        // ✅ 账号锁定相关（双向）
        CheckAccountLock,   // 被控端 -> 控制端：查询账号是否被锁定
        AccountLockResponse // 控制端 -> 被控端：账号锁定查询响应
    }

    /// <summary>
    /// 基础消息结构
    /// </summary>
    public class Message
    {
        public string Cmd { get; set; } = string.Empty;
        public Dictionary<string, object>? Params { get; set; }
        public long Timestamp { get; set; }
    }

    /// <summary>
    /// 创建消息
    /// </summary>
    public static Message CreateMessage(CommandType command, Dictionary<string, object>? parameters = null)
    {
        return new Message
        {
            Cmd = command.ToString().ToLower(),
            Params = parameters ?? new Dictionary<string, object>(),
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
    }

    /// <summary>
    /// 序列化消息为JSON
    /// </summary>
    public static string Serialize(Message message)
    {
        return JsonSerializer.Serialize(message, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    /// <summary>
    /// 反序列化JSON为消息
    /// </summary>
    public static Message? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Message>(json, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 解析命令类型
    /// </summary>
    public static CommandType? ParseCommandType(string cmd)
    {
        if (Enum.TryParse<CommandType>(cmd, true, out var result))
        {
            return result;
        }
        return null;
    }
}

