using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 浏览器 Profile 管理服务（#335 Models 去 ActiveRecord）：原 BrowserProfileManager 静态门面改为实例服务。
/// 管理 browser_profiles.json 的加载/保存，提供 exe 与 profile 的增删查。
/// </summary>
public class BrowserProfileService
{
    private readonly string _filePath;
    private BrowserProfileData _data = new();
    private readonly object _lock = new();

    public BrowserProfileService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string folder = Path.Combine(appData, "SideDesk");
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
        _filePath = Path.Combine(folder, "browser_profiles.json");
        Load();
    }

    public List<BrowserExeEntry> GetAllExes()
    {
        lock (_lock) return _data.Exes.ToList();
    }

    public List<BrowserProfileEntry> GetAllProfiles()
    {
        lock (_lock) return _data.Profiles.ToList();
    }

    public BrowserExeEntry? GetExeById(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_lock) return _data.Exes.FirstOrDefault(e => e.Id == id);
    }

    public BrowserProfileEntry? GetProfileById(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_lock) return _data.Profiles.FirstOrDefault(p => p.Id == id);
    }

    public void AddExe(BrowserExeEntry entry)
    {
        lock (_lock) { _data.Exes.Add(entry); }
    }

    public void RemoveExe(string id)
    {
        lock (_lock) { _data.Exes.RemoveAll(e => e.Id == id); }
    }

    public void AddProfile(BrowserProfileEntry entry)
    {
        lock (_lock) { _data.Profiles.Add(entry); }
    }

    public void RemoveProfile(string id)
    {
        lock (_lock) { _data.Profiles.RemoveAll(p => p.Id == id); }
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                string json = JsonConvert.SerializeObject(_data, Formatting.Indented);
                File.WriteAllText(_filePath, json);
            }
            catch { }
        }
    }

    /// <summary>计算目录磁盘占用（字节）</summary>
    public long GetDiskSize(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    /// <summary>删除整个 user-data 目录（释放磁盘空间）</summary>
    public bool CleanupProfile(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        try
        {
            Directory.Delete(dir, true);
            return true;
        }
        catch { return false; }
    }

    /// <summary>格式化字节数为易读字符串</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                string json = File.ReadAllText(_filePath);
                _data = JsonConvert.DeserializeObject<BrowserProfileData>(json) ?? new BrowserProfileData();
            }
            else
            {
                _data = new BrowserProfileData();
            }
        }
        catch { _data = new BrowserProfileData(); }
    }
}
