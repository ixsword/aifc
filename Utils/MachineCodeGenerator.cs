using System;
using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace ControlCenter.Utils;

/// <summary>
/// 机器码生成器 - 基于硬件信息生成唯一机器码
/// 用于软件注册、日志加密、配置加密等场景
/// </summary>
public static class MachineCodeGenerator
{
    /// <summary>
    /// 获取机器码（16位，格式：XXXX-XXXX-XXXX-XXXX）
    /// </summary>
    public static string GetMachineCode()
    {
        var rawCode = GetRawMachineCode();
        return FormatMachineCode(rawCode);
    }

    /// <summary>
    /// 获取原始机器码（32位十六进制字符串）
    /// </summary>
    public static string GetRawMachineCode()
    {
        try
        {
            // 收集硬件信息
            var cpuId = GetCpuId();
            var motherboardSerial = GetMotherboardSerial();
            var diskSerial = GetDiskSerial();
            var macAddress = GetMacAddress();

            // 组合硬件信息（优先级：主板 > CPU > 硬盘 > MAC地址）
            var hardwareInfo = $"{motherboardSerial}|{cpuId}|{diskSerial}|{macAddress}";

            // 使用SHA256生成32位十六进制机器码
            using var sha256 = SHA256.Create();
            var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(hardwareInfo));
            
            // 取前16字节转换为32位十六进制字符串
            return BitConverter.ToString(hash, 0, 16).Replace("-", "");
        }
        catch (Exception)
        {
            // 如果获取硬件信息失败，使用备用方案（计算机名 + 用户名）
            return GetFallbackMachineCode();
        }
    }

    /// <summary>
    /// 格式化机器码为易读格式（XXXX-XXXX-XXXX-XXXX）
    /// </summary>
    private static string FormatMachineCode(string rawCode)
    {
        if (rawCode.Length < 16)
        {
            rawCode = rawCode.PadRight(16, '0');
        }

        // 取前16位，分成4组
        return $"{rawCode.Substring(0, 4)}-{rawCode.Substring(4, 4)}-{rawCode.Substring(8, 4)}-{rawCode.Substring(12, 4)}";
    }

    /// <summary>
    /// 获取CPU序列号
    /// </summary>
    private static string GetCpuId()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT ProcessorId FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                var processorId = obj["ProcessorId"]?.ToString();
                if (!string.IsNullOrWhiteSpace(processorId))
                {
                    return processorId.Trim();
                }
            }
        }
        catch { }
        return "UNKNOWN_CPU";
    }

    /// <summary>
    /// 获取主板序列号
    /// </summary>
    private static string GetMotherboardSerial()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BaseBoard");
            foreach (ManagementObject obj in searcher.Get())
            {
                var serialNumber = obj["SerialNumber"]?.ToString();
                if (!string.IsNullOrWhiteSpace(serialNumber))
                {
                    return serialNumber.Trim();
                }
            }
        }
        catch { }
        return "UNKNOWN_BOARD";
    }

    /// <summary>
    /// 获取硬盘序列号（系统盘）
    /// </summary>
    private static string GetDiskSerial()
    {
        try
        {
            // 获取系统盘盘符（通常是C:）
            var systemDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            var driveLetter = systemDrive.TrimEnd(':');

            using var searcher = new ManagementObjectSearcher($"SELECT SerialNumber FROM Win32_PhysicalMedia");
            foreach (ManagementObject obj in searcher.Get())
            {
                var serialNumber = obj["SerialNumber"]?.ToString();
                if (!string.IsNullOrWhiteSpace(serialNumber))
                {
                    return serialNumber.Trim();
                }
            }
        }
        catch { }
        return "UNKNOWN_DISK";
    }

    /// <summary>
    /// 获取MAC地址（第一个物理网卡）
    /// </summary>
    private static string GetMacAddress()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT MACAddress FROM Win32_NetworkAdapter WHERE PhysicalAdapter=True AND MACAddress IS NOT NULL");
            foreach (ManagementObject obj in searcher.Get())
            {
                var macAddress = obj["MACAddress"]?.ToString();
                if (!string.IsNullOrWhiteSpace(macAddress))
                {
                    return macAddress.Replace(":", "").Replace("-", "").Trim();
                }
            }
        }
        catch { }
        return "UNKNOWN_MAC";
    }

    /// <summary>
    /// 备用方案：使用计算机名和用户名生成机器码
    /// </summary>
    private static string GetFallbackMachineCode()
    {
        var machineInfo = $"{Environment.MachineName}|{Environment.UserName}";
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(machineInfo));
        return BitConverter.ToString(hash, 0, 16).Replace("-", "");
    }

    /// <summary>
    /// 生成加密密钥（用于日志加密、配置加密）
    /// </summary>
    public static byte[] GenerateEncryptionKey(string salt = "")
    {
        var rawCode = GetRawMachineCode();
        var keyMaterial = string.IsNullOrEmpty(salt) ? rawCode : $"{rawCode}{salt}";
        
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(Encoding.UTF8.GetBytes(keyMaterial));
    }

    /// <summary>
    /// 验证机器码是否匹配
    /// </summary>
    public static bool ValidateMachineCode(string machineCode)
    {
        var currentCode = GetMachineCode();
        return string.Equals(currentCode, machineCode, StringComparison.OrdinalIgnoreCase);
    }
}

