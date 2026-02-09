using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System;
using System.Threading;
using ControlCenter.Core;
using ControlCenter.Models;

namespace ControlCenter.Services;

/// <summary>
/// 更新服务 - 检查版本并执行自动更新
/// </summary>
public class UpdateService : IDisposable
{
    private readonly SecureConfig? _secureConfig;
    private readonly HttpClient _httpClient;
    private readonly string _updateServerUrl;
    private readonly string _appName;
    private readonly string _currentVersion;
    private CancellationTokenSource? _backgroundCheckCts;
    private Task? _backgroundCheckTask;
    private bool _isChecking = false;
    private bool _disposed = false;
    
    /// <summary>
    /// 更新检查完成事件（手动更新模式时触发）
    /// </summary>
    public event Action<UpdateInfo>? UpdateAvailable;
    
    public UpdateService(SecureConfig? secureConfig = null)
    {
        _secureConfig = secureConfig;
        _updateServerUrl = VersionInfo.GetUpdateServerUrl(secureConfig);
        _appName = VersionInfo.AppName;
        _currentVersion = VersionInfo.CurrentVersion;
        
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }
    
    /// <summary>
    /// 启动后台更新检查（每30分钟检查一次）
    /// </summary>
    public void StartBackgroundCheck()
    {
        if (_backgroundCheckTask != null && !_backgroundCheckTask.IsCompleted)
        {
            return; // 已经在运行
        }
        
        _backgroundCheckCts = new CancellationTokenSource();
        _backgroundCheckTask = Task.Run(async () =>
        {
            while (!_backgroundCheckCts.Token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(30), _backgroundCheckCts.Token);
                    
                    if (_backgroundCheckCts.Token.IsCancellationRequested)
                        break;
                    
                    await CheckAndHandleUpdateAsync();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 静默处理异常
                }
            }
        }, _backgroundCheckCts.Token);
        
        // 启动后立即检查一次
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5)); // 延迟5秒，避免阻塞启动
            await CheckAndHandleUpdateAsync();
        });
    }
    
    /// <summary>
    /// 停止后台更新检查
    /// </summary>
    public void StopBackgroundCheck()
    {
        _backgroundCheckCts?.Cancel();
        _backgroundCheckTask?.Wait(TimeSpan.FromSeconds(5));
        _backgroundCheckCts?.Dispose();
        _backgroundCheckCts = null;
        _backgroundCheckTask = null;
    }
    
    /// <summary>
    /// 检查并处理更新（根据设置决定自动或手动）
    /// </summary>
    private async Task CheckAndHandleUpdateAsync()
    {
        if (_isChecking)
            return;
        
        _isChecking = true;
        try
        {
            var updateInfo = await CheckUpdateAsync();
            
            if (updateInfo != null && updateInfo.HasUpdate)
            {
                var autoUpdate = _secureConfig?.GetSecureValue("AutoUpdate") != "false"; // 默认true
                
                if (autoUpdate)
                {
                    // 自动更新模式：静默下载并应用
                    await DownloadAndApplyUpdateAsync(updateInfo);
                }
                else
                {
                    // 手动更新模式：触发事件，让UI处理
                    UpdateAvailable?.Invoke(updateInfo);
                }
            }
        }
        catch (Exception)
        {
            // 静默处理异常
        }
        finally
        {
            _isChecking = false;
        }
    }
    
    /// <summary>
    /// 下载并应用更新
    /// </summary>
    private async Task DownloadAndApplyUpdateAsync(UpdateInfo updateInfo)
    {
        try
        {
            var updateFile = await DownloadUpdateAsync(updateInfo);
            
            if (updateFile != null)
            {
                ApplyUpdate(updateFile);
            }
        }
        catch (Exception)
        {
            // 静默处理异常
        }
    }
    
    /// <summary>
    /// 检查更新
    /// </summary>
    public async Task<UpdateInfo?> CheckUpdateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var url = $"{_updateServerUrl}/check?app={_appName}&version={_currentVersion}";
            var response = await _httpClient.GetAsync(url, cancellationToken);
            
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var updateInfo = JsonSerializer.Deserialize<UpdateInfo>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            
            return updateInfo;
        }
        catch
        {
            return null;
        }
    }
    
    /// <summary>
    /// 下载更新文件
    /// </summary>
    public async Task<string?> DownloadUpdateAsync(UpdateInfo updateInfo, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        try
        {
            // 如果配置了更新密码，添加到URL参数中
            var downloadUrl = updateInfo.DownloadUrl;
            var updatePassword = _secureConfig?.GetSecureValue("UpdatePassword");
            if (!string.IsNullOrEmpty(updatePassword))
            {
                downloadUrl += (downloadUrl.Contains("?") ? "&" : "?") + $"password={Uri.EscapeDataString(updatePassword)}";
            }
            
            var response = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            
            var totalBytes = response.Content.Headers.ContentLength ?? 0;
            var tempFile = Path.Combine(Path.GetTempPath(), $"update_{Guid.NewGuid()}.exe");
            
            using (var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var httpStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            {
                var buffer = new byte[8192];
                var totalRead = 0L;
                int bytesRead;
                
                while ((bytesRead = await httpStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
                    totalRead += bytesRead;
                    
                    if (totalBytes > 0 && progress != null)
                    {
                        var percent = (double)totalRead / totalBytes * 100;
                        progress.Report(percent);
                    }
                }
            }
            
            // 验证文件哈希
            if (!string.IsNullOrEmpty(updateInfo.FileHash))
            {
                var fileHash = await CalculateFileHashAsync(tempFile);
                if (!fileHash.Equals(updateInfo.FileHash, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tempFile);
                    return null;
                }
            }
            
            return tempFile;
        }
        catch
        {
            return null;
        }
    }
    
    /// <summary>
    /// 执行更新
    /// </summary>
    public bool ApplyUpdate(string updateFile)
    {
        try
        {
            var updaterPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Updater.exe");
            
            if (!File.Exists(updaterPath))
            {
                return false;
            }
            
            var currentExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
            var args = $"\"{currentExe}\" \"{updateFile}\"";
            
            var startInfo = new ProcessStartInfo
            {
                FileName = updaterPath,
                Arguments = args,
                UseShellExecute = true,
                CreateNoWindow = true
            };
            
            Process.Start(startInfo);
            return true;
        }
        catch
        {
            return false;
        }
    }
    
    private async Task<string> CalculateFileHashAsync(string filePath)
    {
        using var md5 = MD5.Create();
        using var stream = File.OpenRead(filePath);
        var hash = await md5.ComputeHashAsync(stream);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
    
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        
        StopBackgroundCheck();
        _httpClient?.Dispose();
    }
}

