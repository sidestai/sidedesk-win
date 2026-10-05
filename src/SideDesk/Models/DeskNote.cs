using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace SideDesk.Models
{
    /// <summary>
    /// 记事条目：与便签（StickyNote）同构的 Markdown 笔记，独立存储于 local_desk_note 表。
    /// </summary>
    public class DeskNote
    {
        public string Id { get; set; }
        public string Content { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        public DeskNote()
        {
            Id = Guid.NewGuid().ToString("N");
            CreatedAt = DateTime.Now;
            UpdatedAt = DateTime.Now;
        }

        /// <summary>
        /// 获取预览文字：取第一行，最多30字，无内容时返回"(空)"
        /// </summary>
        [JsonIgnore]
        public string Preview
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Content))
                    return Framework.Lang.T("sticky.empty");
                string firstLine = Content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault() ?? "";
                return firstLine.Length > 30 ? firstLine.Substring(0, 30) + "…" : firstLine;
            }
        }
    }

    /// <summary>
    /// 记事全局管理器：与 StickyNoteManager 同构，主存储为 SQLite（local_desk_note 表）。
    /// </summary>
    public static class DeskNoteManager
    {
        private static readonly string _filePath;
        private static List<DeskNote> _notes;
        private static bool _loaded;
        private static readonly object _lock = new object();

        static DeskNoteManager()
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
        private static void EnsureLoaded()
        {
            lock (_lock)
            {
                if (_loaded) return;
                _loaded = true;
                if (Services.LocalDbService.DbExists)
                {
                    try
                    {
                        var dbNotes = Services.LocalDbService.LoadDeskNotes();
                        if (dbNotes.Count > 0)
                        {
                            _notes = dbNotes;
                            return;
                        }
                        var fileNotes = LoadFromFile();
                        if (fileNotes.Count > 0)
                            Services.LocalDbService.SaveDeskNotes(fileNotes);
                        _notes = fileNotes;
                        return;
                    }
                    catch { }
                }
                _notes = LoadFromFile();
            }
        }

        private static List<DeskNote> LoadFromFile()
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

        public static void Save()
        {
            lock (_lock)
            {
                if (Services.LocalDbService.DbExists)
                {
                    try { Services.LocalDbService.SaveDeskNotes(_notes); return; }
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

        public static List<DeskNote> GetAll()
        {
            lock (_lock)
            {
                EnsureLoaded();
                return _notes.OrderByDescending(n => n.UpdatedAt).ToList();
            }
        }

        public static void Add(DeskNote note)
        {
            lock (_lock)
            {
                EnsureLoaded();
                _notes.Add(note);
            }
            Save();
        }

        public static void Update(DeskNote note)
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

        public static void Delete(string id)
        {
            lock (_lock)
            {
                EnsureLoaded();
                _notes.RemoveAll(n => n.Id == id);
            }
            Save();
        }

        /// <summary>按 Id 查记事；不存在返回 null。</summary>
        public static DeskNote? GetById(string id)
        {
            lock (_lock)
            {
                EnsureLoaded();
                return _notes.FirstOrDefault(n => n.Id == id);
            }
        }
    }
}
