using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 数据层集成测试（进程内、TempEnv 隔离，ADR-0003 路径缝隙的真实持久化链路）：
    /// LocalDbService SQLite / Settings JSON / ProgramCategoryManager JSON / ThemeManager 真实主题工件。
    /// CurrentScope 在测试进程（无 WPF Application）恒为 "local"。
    /// </summary>
    [Collection("PomodoroServiceSeam")]   // 构造/析构读写进程级静态 LocalDbService/Settings.DirOverride，必须与 PathSeamTests 等接缝类串行（#123 根因）
    public class DataLayerTests : IDisposable
    {
        private readonly TempEnv _env = TempEnv.Create();

        public DataLayerTests()
        {
            LocalDbService.DirOverride = _env.RootPath;
            Settings.DirOverride = _env.RootPath;
        }

        public void Dispose()
        {
            LocalDbService.DirOverride = null;
            Settings.DirOverride = null;
            Services.ProgramCategoryManager.DirOverride = null;
            Services.ProgramCategoryManager.ResetCacheForTests();
            _env.Dispose();
        }

        // ---------- LocalDbService：应用级状态 KV ----------

        [Fact]
        public void StateFlag_SetThenGet_Roundtrip()
        {
            Assert.False(LocalDbService.GetStateFlag("test.flag"));   // 未置位
            LocalDbService.SetStateFlag("test.flag");
            Assert.True(LocalDbService.GetStateFlag("test.flag"));    // 置位后可读
        }

        [Fact]
        public void StateFlag_AnyScope_DetectsAcrossScopes()
        {
            Assert.False(LocalDbService.AnyScopeStateFlag("seed.marker"));
            LocalDbService.SetStateFlag("seed.marker");               // scope=local → key 带 @local 后缀
            Assert.True(LocalDbService.AnyScopeStateFlag("seed.marker"));
        }

        [Fact]
        public void StateFlag_DbFileCreatedInOverrideDir()
        {
            LocalDbService.SetStateFlag("touch");
            Assert.True(LocalDbService.DbExists);                                      // db 已建
            Assert.StartsWith(_env.RootPath, LocalDbService.DbPath, StringComparison.OrdinalIgnoreCase); // 在临时目录
        }

        // ---------- LocalDbService：全局便签 ----------

        [Fact]
        public void GlobalNotes_SaveLoad_Roundtrip()
        {
            var notes = new List<StickyNote>
            {
                new() { Id = "n1", Content = "测试便签", CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now },
                new() { Id = "n2", Content = "second", CreatedAt = DateTime.Now.AddDays(-1), UpdatedAt = DateTime.Now },
            };
            LocalDbService.SaveGlobalNotes(notes);
            var loaded = LocalDbService.LoadGlobalNotes();
            Assert.Equal(2, loaded.Count);
            Assert.Equal("测试便签", loaded.First(n => n.Id == "n1").Content);
        }

        [Fact]
        public void GlobalNotes_EmptyDb_ReturnsEmptyList()
            => Assert.Empty(LocalDbService.LoadGlobalNotes());

        // ---------- LocalDbService：行级 ServerId KV ----------

        [Fact]
        public void RowServerIds_SaveGet_Roundtrip()
        {
            var entries = new List<(string, string?, string?)>
            {
                ("row-1", "srv-1", "data-1"),
                ("row-2", "srv-2", null),
            };
            LocalDbService.SaveRowServerIds(entries);
            var dict = LocalDbService.GetRowServerIds(new[] { "row-1", "row-2", "row-3" });
            Assert.Equal("srv-1", dict["row-1"].RowServerId);
            Assert.Equal("data-1", dict["row-1"].DataServerId);
            Assert.Null(dict["row-2"].DataServerId);
            Assert.False(dict.ContainsKey("row-3")); // 未登记的查不到
        }

        // ---------- LocalDbService：快照 ----------

        [Fact]
        public void Snapshot_CreatesFileAtTarget()
        {
            LocalDbService.SetStateFlag("before-snapshot"); // 确保 db 有内容
            var target = _env.PathCombine("snapshot.db");
            Assert.True(LocalDbService.CreateSnapshot(target));
            Assert.True(File.Exists(target));
            Assert.True(new FileInfo(target).Length > 0);
        }

        // ---------- Settings：JSON 持久化往返 ----------

        [Fact]
        public void Settings_SaveLoad_Roundtrip_IntoOverrideDir()
        {
            var s = new Settings { Language = "en-US" };
            s.Save();
            var path = Path.Combine(_env.RootPath, "app-settings.json");
            Assert.True(File.Exists(path));                          // 写进了临时目录（缝隙生效）
            var loaded = Settings.Load();
            Assert.Equal("en-US", loaded.Language);
        }

        [Fact]
        public void Settings_Load_NoFile_ReturnsDefaults()
        {
            var loaded = Settings.Load();                            // 临时目录无文件
            Assert.NotNull(loaded);
            Assert.Equal("auto", loaded.Language);                   // 默认跟随系统语言
        }

        // ---------- ProgramCategoryManager：JSON 规则持久化 ----------

        [Fact]
        public void ProgramCategory_SetGet_Roundtrip()
        {
            Services.ProgramCategoryManager.DirOverride = _env.RootPath;
            Services.ProgramCategoryManager.ResetCacheForTests();

            Assert.Equal("", Services.ProgramCategoryManager.GetCategory("chrome.exe")); // 未配置
            Services.ProgramCategoryManager.SetCategory("chrome.exe", "工作");
            Assert.Equal("工作", Services.ProgramCategoryManager.GetCategory("chrome.exe"));
            Assert.Single(Services.ProgramCategoryManager.GetAll());
        }

        [Fact]
        public void ProgramCategory_PersistsAcrossRestart()
        {
            Services.ProgramCategoryManager.DirOverride = _env.RootPath;
            Services.ProgramCategoryManager.ResetCacheForTests();
            Services.ProgramCategoryManager.SetCategory("game.exe", "娱乐");

            // 模拟重启：清内存缓存 → 从磁盘重载
            Services.ProgramCategoryManager.ResetCacheForTests();
            Assert.Equal("娱乐", Services.ProgramCategoryManager.GetCategory("game.exe"));
        }

        [Fact]
        public void ProgramCategory_SetEmpty_RemovesRule()
        {
            Services.ProgramCategoryManager.DirOverride = _env.RootPath;
            Services.ProgramCategoryManager.ResetCacheForTests();
            Services.ProgramCategoryManager.SetCategory("tmp.exe", "学习");
            Services.ProgramCategoryManager.SetCategory("tmp.exe", "");   // 置空 = 删除
            Assert.Equal("", Services.ProgramCategoryManager.GetCategory("tmp.exe"));
            Assert.Empty(Services.ProgramCategoryManager.GetAll());
        }

        // ---------- ThemeManager：真实主题工件 ----------

        [Fact]
        public void Themes_AllBuiltIn_Parse()
        {
            var themes = ThemeManager.LoadThemes();
            Assert.True(themes.Count >= 10);                          // 10 个内置主题全部可解析
            Assert.All(themes, t => Assert.False(string.IsNullOrWhiteSpace(t.Name)));
            Assert.All(themes, t => Assert.False(string.IsNullOrWhiteSpace(t.FileName)));
        }

        [Fact]
        public void Themes_GetByName_CaseInsensitive()
        {
            var theme = ThemeManager.GetThemeByName("dracula vampire"); // 主题 Name 全名匹配（FileName 亦可）
            Assert.NotNull(theme);
            Assert.Equal("Dracula Vampire", theme!.Name);
        }

        [Fact]
        public void Themes_GetByName_MatchesFileNameWithoutExtension()
        {
            var theme = ThemeManager.GetThemeByName("Dracula_Vampire"); // FileName 无扩展名（GetFileNameWithoutExtension）
            Assert.NotNull(theme);
            Assert.Equal("Dracula Vampire", theme!.Name);
        }

        [Fact]
        public void Themes_GetByName_Unknown_ReturnsNull()
            => Assert.Null(ThemeManager.GetThemeByName("nonexistent-theme-xyz"));

        [Fact]
        public void Themes_Load_IsSortedByName()
        {
            var names = ThemeManager.LoadThemes().Select(t => t.Name).ToList();
            Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), names);
        }
    }
}
