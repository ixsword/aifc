using ControlCenter.Core;
using ControlCenter.Models;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ControlCenter.Services;

/// <summary>
/// 数据库服务 - 封装SecureDatabase的业务逻辑（控制端）
/// </summary>
public class DatabaseService : IDisposable
{
    private readonly SecureDatabase _db;
    private bool _disposed = false;

    public DatabaseService(string dbPath, byte[] encryptionKey)
    {
        _db = new SecureDatabase(dbPath, encryptionKey);
        
        // 确保数据库已初始化
        _ = _db.GetConnection();
    }

    #region EA任务账号管理

    /// <summary>
    /// 获取所有任务账号
    /// </summary>
    public List<EATaskAccount> GetAllTaskAccounts()
    {
        var accounts = new List<EATaskAccount>();
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, SteamAccount, SteamPassword, EaAccount, EaPassword, EaKey, 
                   Status, RemoteHost, TaskStartTime, TaskCompleteTime, ErrorMessage, Notes
            FROM TaskAccount
            ORDER BY Id";
        
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var account = new EATaskAccount
            {
                Id = reader.GetInt32(0),
                SteamAccount = reader.IsDBNull(1) ? "" : reader.GetString(1),
                SteamPassword = reader.IsDBNull(2) ? "" : reader.GetString(2),
                EaAccount = reader.GetString(3),
                EaPassword = reader.GetString(4),
                EaKey = reader.IsDBNull(5) ? "" : reader.GetString(5),
                CurrentHostId = reader.IsDBNull(7) ? "" : reader.GetString(7),
                ErrorMessage = reader.IsDBNull(10) ? "" : reader.GetString(10),
                Notes = reader.IsDBNull(11) ? "" : reader.GetString(11)
            };
            
            // 解析状态
            var statusStr = reader.IsDBNull(6) ? "pending" : reader.GetString(6);
            account.Status = Enum.TryParse<TaskAccountStatus>(statusStr, true, out var status) 
                ? status 
                : TaskAccountStatus.Idle;
            
            // 解析时间
            if (!reader.IsDBNull(8) && DateTime.TryParse(reader.GetString(8), out var startTime))
            {
                account.TaskStartTime = startTime;
            }
            if (!reader.IsDBNull(9) && DateTime.TryParse(reader.GetString(9), out var completeTime))
            {
                account.TaskCompleteTime = completeTime;
            }
            
            accounts.Add(account);
        }
        
        return accounts;
    }

    /// <summary>
    /// 添加任务账号
    /// </summary>
    public void AddTaskAccount(EATaskAccount account)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO TaskAccount 
            (SteamAccount, SteamPassword, EaAccount, EaPassword, EaKey, Status, Notes)
            VALUES (@SteamAccount, @SteamPassword, @EaAccount, @EaPassword, @EaKey, @Status, @Notes)";
        
        cmd.Parameters.AddWithValue("@SteamAccount", account.SteamAccount ?? "");
        cmd.Parameters.AddWithValue("@SteamPassword", account.SteamPassword ?? "");
        cmd.Parameters.AddWithValue("@EaAccount", account.EaAccount);
        cmd.Parameters.AddWithValue("@EaPassword", account.EaPassword);
        cmd.Parameters.AddWithValue("@EaKey", account.EaKey ?? "");
        cmd.Parameters.AddWithValue("@Status", account.Status.ToString().ToLower());
        cmd.Parameters.AddWithValue("@Notes", account.Notes ?? "");
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    /// <summary>
    /// 更新任务账号
    /// </summary>
    public void UpdateTaskAccount(EATaskAccount account)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE TaskAccount 
            SET SteamAccount = @SteamAccount,
                SteamPassword = @SteamPassword,
                EaAccount = @EaAccount,
                EaPassword = @EaPassword,
                EaKey = @EaKey,
                Status = @Status,
                RemoteHost = @RemoteHost,
                TaskStartTime = @TaskStartTime,
                TaskCompleteTime = @TaskCompleteTime,
                ErrorMessage = @ErrorMessage,
                Notes = @Notes,
                UpdatedAt = CURRENT_TIMESTAMP
            WHERE Id = @Id";
        
        cmd.Parameters.AddWithValue("@Id", account.Id);
        cmd.Parameters.AddWithValue("@SteamAccount", account.SteamAccount ?? "");
        cmd.Parameters.AddWithValue("@SteamPassword", account.SteamPassword ?? "");
        cmd.Parameters.AddWithValue("@EaAccount", account.EaAccount);
        cmd.Parameters.AddWithValue("@EaPassword", account.EaPassword);
        cmd.Parameters.AddWithValue("@EaKey", account.EaKey ?? "");
        cmd.Parameters.AddWithValue("@Status", account.Status.ToString().ToLower());
        cmd.Parameters.AddWithValue("@RemoteHost", account.CurrentHostId ?? "");
        cmd.Parameters.AddWithValue("@TaskStartTime", account.TaskStartTime?.ToString("O") ?? "");
        cmd.Parameters.AddWithValue("@TaskCompleteTime", account.TaskCompleteTime?.ToString("O") ?? "");
        cmd.Parameters.AddWithValue("@ErrorMessage", account.ErrorMessage ?? "");
        cmd.Parameters.AddWithValue("@Notes", account.Notes ?? "");
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    /// <summary>
    /// 删除任务账号
    /// </summary>
    public void DeleteTaskAccount(int id)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM TaskAccount WHERE Id = @Id";
        cmd.Parameters.AddWithValue("@Id", id);
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    #endregion

    #region EA授权账号管理

    /// <summary>
    /// 获取所有EA授权账号
    /// </summary>
    public List<EAAuthAccount> GetAllEAAuthAccounts()
    {
        var accounts = new List<EAAuthAccount>();
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, EaAccount, EaPassword, EaKey, IsActive
            FROM EAAuthAccount
            ORDER BY Id";
        
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            accounts.Add(new EAAuthAccount
            {
                Id = reader.GetInt32(0),
                EaAccount = reader.GetString(1),
                EaPassword = reader.GetString(2),
                EaKey = reader.IsDBNull(3) ? "" : reader.GetString(3),
                IsActive = reader.GetInt32(4) == 1
            });
        }
        
        return accounts;
    }

    /// <summary>
    /// 添加EA授权账号
    /// </summary>
    public void AddEAAuthAccount(EAAuthAccount account)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO EAAuthAccount (EaAccount, EaPassword, EaKey, IsActive)
            VALUES (@EaAccount, @EaPassword, @EaKey, @IsActive)";
        
        cmd.Parameters.AddWithValue("@EaAccount", account.EaAccount);
        cmd.Parameters.AddWithValue("@EaPassword", account.EaPassword);
        cmd.Parameters.AddWithValue("@EaKey", account.EaKey ?? "");
        cmd.Parameters.AddWithValue("@IsActive", account.IsActive ? 1 : 0);
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    /// <summary>
    /// 更新EA授权账号
    /// </summary>
    public void UpdateEAAuthAccount(EAAuthAccount account)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE EAAuthAccount 
            SET EaAccount = @EaAccount,
                EaPassword = @EaPassword,
                EaKey = @EaKey,
                IsActive = @IsActive,
                UpdatedAt = CURRENT_TIMESTAMP
            WHERE Id = @Id";
        
        cmd.Parameters.AddWithValue("@Id", account.Id);
        cmd.Parameters.AddWithValue("@EaAccount", account.EaAccount);
        cmd.Parameters.AddWithValue("@EaPassword", account.EaPassword);
        cmd.Parameters.AddWithValue("@EaKey", account.EaKey ?? "");
        cmd.Parameters.AddWithValue("@IsActive", account.IsActive ? 1 : 0);
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    /// <summary>
    /// 删除EA授权账号
    /// </summary>
    public void DeleteEAAuthAccount(int id)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM EAAuthAccount WHERE Id = @Id";
        cmd.Parameters.AddWithValue("@Id", id);
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    #endregion

    #region Steam账号管理

    /// <summary>
    /// 获取所有Steam账号
    /// </summary>
    public List<SteamMaintenanceAccount> GetAllSteamAccounts()
    {
        var accounts = new List<SteamMaintenanceAccount>();
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Id, SteamAccount, SteamPassword, Status, LastUsed, Notes
            FROM SteamAccount
            ORDER BY Id";
        
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var account = new SteamMaintenanceAccount
            {
                Id = reader.GetInt32(0),
                Username = reader.GetString(1),
                Password = reader.GetString(2),
                IsActive = (reader.IsDBNull(3) ? "active" : reader.GetString(3)) == "active",
                Notes = reader.IsDBNull(5) ? "" : reader.GetString(5)
            };
            
            // 解析LastUsed
            if (!reader.IsDBNull(4) && DateTime.TryParse(reader.GetString(4), out var lastUsed))
            {
                account.LastUsed = lastUsed;
            }
            
            accounts.Add(account);
        }
        
        return accounts;
    }

    /// <summary>
    /// 添加Steam账号
    /// </summary>
    public void AddSteamAccount(SteamMaintenanceAccount account)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO SteamAccount (SteamAccount, SteamPassword, Status, Notes)
            VALUES (@SteamAccount, @SteamPassword, @Status, @Notes)";
        
        cmd.Parameters.AddWithValue("@SteamAccount", account.Username);
        cmd.Parameters.AddWithValue("@SteamPassword", account.Password);
        cmd.Parameters.AddWithValue("@Status", account.IsActive ? "active" : "inactive");
        cmd.Parameters.AddWithValue("@Notes", account.Notes ?? "");
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    /// <summary>
    /// 更新Steam账号
    /// </summary>
    public void UpdateSteamAccount(SteamMaintenanceAccount account)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE SteamAccount 
            SET SteamAccount = @SteamAccount,
                SteamPassword = @SteamPassword,
                Status = @Status,
                LastUsed = @LastUsed,
                Notes = @Notes,
                UpdatedAt = CURRENT_TIMESTAMP
            WHERE Id = @Id";
        
        cmd.Parameters.AddWithValue("@Id", account.Id);
        cmd.Parameters.AddWithValue("@SteamAccount", account.Username);
        cmd.Parameters.AddWithValue("@SteamPassword", account.Password);
        cmd.Parameters.AddWithValue("@Status", account.IsActive ? "active" : "inactive");
        cmd.Parameters.AddWithValue("@LastUsed", account.LastUsed.ToString("O"));
        cmd.Parameters.AddWithValue("@Notes", account.Notes ?? "");
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    /// <summary>
    /// 删除Steam账号
    /// </summary>
    public void DeleteSteamAccount(int id)
    {
        var conn = _db.GetConnection();
        
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM SteamAccount WHERE Id = @Id";
        cmd.Parameters.AddWithValue("@Id", id);
        
        cmd.ExecuteNonQuery();
        _db.Save();
    }

    #endregion

    public void Dispose()
    {
        if (!_disposed)
        {
            _db?.Dispose();
            _disposed = true;
        }
    }
}

