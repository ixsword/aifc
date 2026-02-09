using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ControlCenter.Core;

namespace ControlCenter.Communication;

/// <summary>
/// 加密TCP服务器 - 接收Agent连接
/// </summary>
public class EncryptedTcpServer : IDisposable
{
    private readonly string _sharedKey;
    private TcpListener? _listener;
    private CancellationTokenSource? _cancellationTokenSource;
    private bool _isRunning = false;
    private bool _disposed = false;
    
    // 事件：Agent连接
    public event Action<TcpClient, string>? AgentConnected;
    
    // 事件：Agent断开
    public event Action<string>? AgentDisconnected;
    
    // 事件：收到消息
    public event Action<string, string>? MessageReceived; // agentId, message

    public EncryptedTcpServer(string sharedKey)
    {
        _sharedKey = sharedKey ?? throw new ArgumentNullException(nameof(sharedKey));
    }

    /// <summary>
    /// 启动服务器
    /// </summary>
    public void Start(int port)
    {
        if (_isRunning || _disposed) return;
        
        _cancellationTokenSource = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        _isRunning = true;
        
        _ = Task.Run(() => AcceptClientsAsync(_cancellationTokenSource.Token));
    }

    /// <summary>
    /// 停止服务器
    /// </summary>
    public void Stop()
    {
        _isRunning = false;
        _cancellationTokenSource?.Cancel();
        _listener?.Stop();
    }

    /// <summary>
    /// 接受客户端连接
    /// </summary>
    private async Task AcceptClientsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _isRunning)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClientAsync(client, cancellationToken));
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception)
            {
                // 忽略连接错误，继续接受
            }
        }
    }

    /// <summary>
    /// 处理客户端连接
    /// </summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        // ✅ 使用连接的远程地址作为临时标识，避免 GUID 混乱
        var remoteAddress = client.Client.RemoteEndPoint?.ToString() ?? Guid.NewGuid().ToString();
        string currentAgentId = remoteAddress; // 当前使用的 agentId，会在收到 registerhost 后更新
        bool isRegistered = false; // 是否已注册（收到 registerhost 消息）
        NetworkStream? stream = null;
        
        try
        {
            stream = client.GetStream();
            
            var buffer = new byte[8192];
            
            while (!cancellationToken.IsCancellationRequested && client.Connected)
            {
                // 读取长度前缀
                var lengthBytes = new byte[4];
                var lengthBytesRead = await stream.ReadAsync(lengthBytes, 0, 4, cancellationToken);
                if (lengthBytesRead != 4) break;
                
                var hexLength = BitConverter.ToInt32(lengthBytes, 0);
                if (hexLength <= 0 || hexLength > 1024 * 1024) break;
                
                // 读取16进制字符串
                var hexBytes = new byte[hexLength];
                var totalRead = 0;
                while (totalRead < hexLength)
                {
                    var read = await stream.ReadAsync(hexBytes, totalRead, hexLength - totalRead, cancellationToken);
                    if (read == 0) break;
                    totalRead += read;
                }
                
                if (totalRead < hexLength) break;
                
                var hexString = Encoding.UTF8.GetString(hexBytes, 0, hexLength);
                
                // 解密消息
                var decryptedJson = DecryptMessage(hexString);
                if (!string.IsNullOrEmpty(decryptedJson))
                {
                    // ✅ 从 registerhost 消息中提取 deviceId，并触发 AgentConnected 事件
                    try
                    {
                        var protocolMessage = ControlProtocol.Deserialize(decryptedJson);
                        if (protocolMessage != null && protocolMessage.Cmd.ToLower() == "registerhost" && !isRegistered)
                        {
                            var msgDeviceId = protocolMessage.Params?.GetValueOrDefault("deviceId")?.ToString();
                            if (!string.IsNullOrEmpty(msgDeviceId))
                            {
                                // ✅ 更新 agentId 为 deviceId
                                currentAgentId = msgDeviceId;
                                isRegistered = true;
                                
                                // ✅ 触发 AgentConnected 事件（使用 deviceId）
                                AgentConnected?.Invoke(client, currentAgentId);
                            }
                        }
                    }
                    catch
                    {
                        // 忽略解析错误
                    }
                    
                    // ✅ 触发 MessageReceived 事件（使用当前的 agentId）
                    MessageReceived?.Invoke(currentAgentId, decryptedJson);
                }
                else
                {
                    // 解密失败，记录详细信息（用于调试）
                    System.Diagnostics.Debug.WriteLine($"[EncryptedTcpServer] 解密失败，agentId: {currentAgentId}, hexLength: {hexLength}, hexString前100字符: {hexString.Substring(0, Math.Min(100, hexString.Length))}");
                }
            }
        }
        catch (Exception)
        {
            // 连接断开
        }
        finally
        {
            // ✅ 只有已注册的连接才触发 Disconnected 事件
            if (isRegistered)
            {
                AgentDisconnected?.Invoke(currentAgentId);
            }
            stream?.Close();
            client.Close();
        }
    }

    /// <summary>
    /// 发送消息到Agent
    /// </summary>
    public async Task SendMessageAsync(NetworkStream stream, ControlProtocol.Message message)
    {
        var json = ControlProtocol.Serialize(message);
        var hexString = EncryptMessage(json);
        
        // 发送长度前缀
        var lengthBytes = BitConverter.GetBytes(hexString.Length);
        await stream.WriteAsync(lengthBytes, 0, 4);
        
        // 发送16进制字符串
        var hexBytes = Encoding.UTF8.GetBytes(hexString);
        await stream.WriteAsync(hexBytes, 0, hexBytes.Length);
        await stream.FlushAsync();
    }

    /// <summary>
    /// 加密消息（AES-256-GCM，与Agent.Client保持一致）
    /// </summary>
    private string EncryptMessage(string plaintext)
    {
        try
        {
            // 计算时间戳窗口（每5分钟一个窗口）
            var timestampWindow = (long)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300);
            
            // 派生密钥（基于共享密钥 + 时间戳窗口）
            var keyMaterial = $"{_sharedKey}:{timestampWindow}";
            using var pbkdf2 = new Rfc2898DeriveBytes(keyMaterial, Encoding.UTF8.GetBytes("Agent.Client.Salt"), 10000, HashAlgorithmName.SHA256);
            var key = pbkdf2.GetBytes(32); // AES-256需要32字节密钥
            
            // 生成随机IV（12字节，GCM推荐）
            var iv = new byte[12];
            RandomNumberGenerator.Fill(iv);
            
            // 加密
            const int tagSize = 16; // GCM认证标签大小（字节）
            using var aes = new AesGcm(key, tagSize);
            var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
            var ciphertext = new byte[plaintextBytes.Length];
            var tag = new byte[tagSize];
            
            aes.Encrypt(iv, plaintextBytes, ciphertext, tag);
            
            // 组合：时间戳窗口(8字节) + IV(12字节) + 密文 + 认证标签(16字节)
            var result = new byte[8 + 12 + ciphertext.Length + 16];
            Buffer.BlockCopy(BitConverter.GetBytes(timestampWindow), 0, result, 0, 8);
            Buffer.BlockCopy(iv, 0, result, 8, 12);
            Buffer.BlockCopy(ciphertext, 0, result, 20, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, result, 20 + ciphertext.Length, 16);
            
            // 转换为16进制字符串
            return Convert.ToHexString(result);
        }
        catch (Exception ex)
        {
            // 记录错误但不抛出，返回空字符串
            System.Diagnostics.Debug.WriteLine($"加密失败: {ex.Message}");
            return string.Empty;
        }
    }

    /// <summary>
    /// 解密消息（AES-256-GCM，与Agent.Client保持一致）
    /// </summary>
    private string DecryptMessage(string hexString)
    {
        try
        {
            // 从16进制字符串转换为字节
            var data = Convert.FromHexString(hexString);
            
            if (data.Length < 36) // 至少需要：时间戳窗口(8) + IV(12) + 认证标签(16) = 36字节
            {
                return string.Empty;
            }
            
            // 提取各部分
            var timestampWindow = BitConverter.ToInt64(data, 0);
            var iv = new byte[12];
            Buffer.BlockCopy(data, 8, iv, 0, 12);
            
            var ciphertextLength = data.Length - 36; // 总长度 - 时间戳窗口(8) - IV(12) - 认证标签(16)
            var ciphertext = new byte[ciphertextLength];
            Buffer.BlockCopy(data, 20, ciphertext, 0, ciphertextLength);
            
            var tag = new byte[16];
            Buffer.BlockCopy(data, 20 + ciphertextLength, tag, 0, 16);
            
            // 验证时间戳窗口（允许±1窗口，即±5分钟）
            var currentWindow = (long)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300);
            if (Math.Abs(timestampWindow - currentWindow) > 1)
            {
                System.Diagnostics.Debug.WriteLine($"时间戳窗口不匹配: {timestampWindow} vs {currentWindow}");
                // 仍然尝试解密，但记录警告
            }
            
            // 派生密钥
            var keyMaterial = $"{_sharedKey}:{timestampWindow}";
            using var pbkdf2 = new Rfc2898DeriveBytes(keyMaterial, Encoding.UTF8.GetBytes("Agent.Client.Salt"), 10000, HashAlgorithmName.SHA256);
            var key = pbkdf2.GetBytes(32);
            
            // 解密
            const int tagSize = 16; // GCM认证标签大小（字节）
            using var aes = new AesGcm(key, tagSize);
            var plaintext = new byte[ciphertext.Length];
            
            aes.Decrypt(iv, ciphertext, tag, plaintext);
            
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (Exception ex)
        {
            // 记录错误但不抛出，返回空字符串
            System.Diagnostics.Debug.WriteLine($"解密失败: {ex.Message}");
            return string.Empty;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        
        Stop();
        _listener?.Stop();
        _cancellationTokenSource?.Dispose();
    }
}

