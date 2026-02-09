using System.Text.Json.Serialization;

namespace ControlCenter.Models.Protocol;

/// <summary>
/// 屏幕帧数据
/// </summary>
public class ScreenFrameData
{
    [JsonPropertyName("imageData")]
    public string ImageData { get; set; } = string.Empty; // Base64

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }
}

/// <summary>
/// 状态更新数据
/// </summary>
public class StatusUpdateData
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("detailStatus")]
    public string? DetailStatus { get; set; }
}

/// <summary>
/// 任务失败数据
/// </summary>
public class TaskFailedData
{
    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
    
    [JsonPropertyName("taskId")]
    public string? TaskId { get; set; }
}

/// <summary>
/// 主机注册数据
/// </summary>
public class HostRegisterData
{
    [JsonPropertyName("hostName")]
    public string HostName { get; set; } = string.Empty;

    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
    
    [JsonPropertyName("isTaskRunning")]
    public bool IsTaskRunning { get; set; } // ✅ 当前是否有任务在运行
    
    [JsonPropertyName("currentTask")]
    public string CurrentTask { get; set; } = string.Empty; // ✅ 当前任务描述
    
    [JsonPropertyName("steamAccount")]
    public string? SteamAccount { get; set; } // ✅ 正在使用的 Steam 账号
    
    [JsonPropertyName("eaAccount")]
    public string? EaAccount { get; set; } // ✅ 正在使用的 EA 账号
}

/// <summary>
/// 心跳数据
/// </summary>
public class HeartbeatData
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
    
    [JsonPropertyName("hostName")]
    public string HostName { get; set; } = string.Empty;
    
    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }
    
    [JsonPropertyName("isTaskRunning")]
    public bool IsTaskRunning { get; set; } // ✅ 当前是否有任务在运行
    
    [JsonPropertyName("currentTask")]
    public string CurrentTask { get; set; } = string.Empty; // ✅ 当前任务描述
    
    [JsonPropertyName("steamAccount")]
    public string? SteamAccount { get; set; } // ✅ 正在使用的 Steam 账号
    
    [JsonPropertyName("eaAccount")]
    public string? EaAccount { get; set; } // ✅ 正在使用的 EA 账号
}

/// <summary>
/// 账号锁定查询数据
/// </summary>
public class CheckAccountLockData
{
    [JsonPropertyName("steamAccount")]
    public string? SteamAccount { get; set; }
    
    [JsonPropertyName("eaAccount")]
    public string? EaAccount { get; set; }
    
    [JsonPropertyName("requestId")]
    public string RequestId { get; set; } = string.Empty; // 请求ID，用于匹配响应
}

