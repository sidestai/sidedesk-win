using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 记事管理服务（#339 Models 去 ActiveRecord）：原 DeskNoteManager 静态门面改为实例服务。主存储 SQLite（local_desk_note 表），首次访问时从旧 desk-notes.json 一次性迁入。
/// </summary>
public class DeskNoteService
{

    private readonly string _filePath;
    private List<DeskNote> _notes;
    private bool _loaded;
    private readonly object _lock = new object();

    public DeskNoteService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string folder = Path.Combine(appData, "SideDesk");
        if (!Directory.Exists(folder))
            Directory.CreateDirectory(folder);
        _filePath = Path.Combine(folder, "desk-notes.json");
        _notes = new List<DeskNote>();
    }

    /// <summary>
    /// 惰性加载：主存储为 SQLite（local_desk_note 表），首次访问时从旧 desk-notes.json 一次性迁入。
    /// </summary>
    private void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_loaded) return;
            _loaded = true;
            if (LocalDbService.DbExists)
            {
                try
                {
                    var dbNotes = LocalDbService.LoadDeskNotes();
                    if (dbNotes.Count > 0)
                    {
                        _notes = dbNotes;
                        return;
                    }
                    var fileNotes = LoadFromFile();
                    if (fileNotes.Count > 0)
                        LocalDbService.SaveDeskNotes(fileNotes);
                    _notes = fileNotes;
                    return;
                }
                catch { }
            }
            _notes = LoadFromFile();
        }
    }

    private List<DeskNote> LoadFromFile()
    {
        if (File.Exists(_filePath))
        {
            try
            {
                string json = File.ReadAllText(_filePath, System.Text.Encoding.UTF8);
                return JsonConvert.DeserializeObject<List<DeskNote>>(json) ?? new List<DeskNote>();
            }
            catch { }
        }
        return new List<DeskNote>();
    }

    public void Save()
    {
        lock (_lock)
        {
            if (LocalDbService.DbExists)
            {
                try { LocalDbService.SaveDeskNotes(_notes); return; }
                catch { }
            }
            try
            {
                string json = JsonConvert.SerializeObject(_notes, Formatting.Indented);
                File.WriteAllText(_filePath, json, System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }

    public List<DeskNote> GetAll()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _notes.OrderByDescending(n => n.UpdatedAt).ToList();
        }
    }

    public void Add(DeskNote note)
    {
        lock (_lock)
        {
            EnsureLoaded();
            _notes.Add(note);
        }
        Save();
    }

    public void Update(DeskNote note)
    {
        lock (_lock)
        {
            EnsureLoaded();
            var existing = _notes.FirstOrDefault(n => n.Id == note.Id);
            if (existing != null)
            {
                existing.Content = note.Content;
                existing.UpdatedAt = DateTime.Now;
            }
        }
        Save();
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            EnsureLoaded();
            _notes.RemoveAll(n => n.Id == id);
        }
        Save();
    }

    /// <summary>按 Id 查记事；不存在返回 null。</summary>
    public DeskNote? GetById(string id)
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _notes.FirstOrDefault(n => n.Id == id);
        }
    }

}
