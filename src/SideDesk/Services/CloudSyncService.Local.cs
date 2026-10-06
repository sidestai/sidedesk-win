using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using NJson = Newtonsoft.Json;


namespace SideDesk.Services;

/// <summary>云同步：设置项同步 / 本地备份导出 / 资源位置（#333 从主文件拆出）。</summary>
public sealed partial class CloudSyncService
{
        #region 设置项云同步

        /// <summary>需要同步的设置项白名单（key = 上传标识, category, isSensitive）</summary>
        private static readonly (string Key, string Category, bool Sensitive)[] SettingWhitelist =
        {
            // general
            ("general.theme_mode",        "general", false),
            ("general.background_opacity","general", false),
            ("general.show_notification", "general", false),
            ("general.enable_auto_update","general", false),
            ("general.enable_mcp_server", "general", false),
            ("general.data_connection",   "general", false),
            // cloud_drive
            ("baidu_pan.access_token",    "cloud_drive", true),
            ("baidu_pan.refresh_token",   "cloud_drive", true),
            ("baidu_pan.token_expiry",    "cloud_drive", false),
        };

        /// <summary>从 Settings 对象提取指定 key 的值</summary>
        private static string? GetSettingValue(Settings s, string key)
        {
            return key switch
            {
                "general.theme_mode"         => s.ThemeMode,
                "general.background_opacity" => s.BackgroundOpacity.ToString(),
                "general.show_notification"  => s.ShowNotificationStrip.ToString(),
                "general.enable_auto_update" => s.EnableAutoUpdate.ToString(),
                "general.enable_mcp_server"  => s.EnableMcpServer.ToString(),
                "general.data_connection"    => s.DataConnectionMode,
                "baidu_pan.access_token"     => s.BaiduPanAccessToken,
                "baidu_pan.refresh_token"    => s.BaiduPanRefreshToken,
                "baidu_pan.token_expiry"     => s.BaiduPanTokenExpiry?.ToString("o"),
                _ => null
            };
        }

        /// <summary>将服务器拉取的设置值写回本地 Settings</summary>
        private static void ApplySettingValue(Settings s, string key, string? value)
        {
            switch (key)
            {
                case "general.theme_mode":         s.ThemeMode = value ?? "Dark"; break;
                case "general.background_opacity": if (double.TryParse(value, out var op)) s.BackgroundOpacity = op; break;
                case "general.show_notification":  s.ShowNotificationStrip = value == "True"; break;
                case "general.enable_auto_update": s.EnableAutoUpdate = value == "True"; break;
                case "general.enable_mcp_server":  s.EnableMcpServer = value == "True"; break;
                case "general.data_connection":    s.DataConnectionMode = value ?? "extension"; break;
                case "baidu_pan.access_token":     s.BaiduPanAccessToken = value; break;
                case "baidu_pan.refresh_token":    s.BaiduPanRefreshToken = value; break;
                case "baidu_pan.token_expiry":
                    s.BaiduPanTokenExpiry = DateTime.TryParse(value, out var exp) ? exp : null;
                    break;
            }
        }

        /// <summary>获取当前加密密钥（若已启用加密同步且本地有缓存密钥）</summary>
        private static byte[]? GetEncryptionKey(Settings settings)
        {
            if (!settings.SyncEncryptEnabled || string.IsNullOrEmpty(settings.SyncDerivedKey))
                return null;
            try
            {
                return SyncEncryption.UnprotectKeyFromLocal(settings.SyncDerivedKey);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 将本地设置项同步到服务器。敏感字段在启用加密同步时加密后上传。
        /// </summary>
        private async Task SyncSettingsAsync(Settings settings)
        {
            try
            {
                byte[]? encKey = GetEncryptionKey(settings);
                var items = new List<object>();

                foreach (var (key, category, sensitive) in SettingWhitelist)
                {
                    string? rawValue = GetSettingValue(settings, key);
                    if (rawValue == null) continue;

                    int isEncrypted = 0;
                    string uploadValue = rawValue;

                    if (sensitive && encKey != null)
                    {
                        uploadValue = SyncEncryption.Encrypt(rawValue, encKey);
                        isEncrypted = 1;
                    }

                    items.Add(new { key, value = uploadValue, isEncrypted, category });
                }

                if (items.Count == 0) return;

                var payload = new { settings = items };
                string json = NJson.JsonConvert.SerializeObject(payload);
                Framework.RuntimeLog.Debug($"[CloudSync] settings sync POST {SettingSyncEndpoint}");

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, SettingSyncEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    settings.LastSettingsSyncTime = DateTime.Now;
                    settings.Save();
                    Framework.RuntimeLog.Debug("[CloudSync] settings sync succeeded");
                }
                else
                {
                    Framework.RuntimeLog.Debug($"[CloudSync] settings sync failed: HTTP {(int)resp.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] settings sync error: {ex.Message}");
            }
        }

        /// <summary>
        /// 从服务器拉取设置并写回本地（用于“恢复设置”功能）。
        /// 加密字段自动解密。返回恢复的设置项数，-1 表示失败。
        /// </summary>
        public async Task<int> RestoreSettingsAsync()
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;

            if (string.IsNullOrEmpty(settings.AccountToken)) return -1;

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, SettingListEndpoint);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return -1;

                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(responseJson);
                if (root["code"]?.Value<int>() != 200) return -1;
                if (root["data"] is not JArray dataArr) return -1;

                byte[]? encKey = GetEncryptionKey(settings);
                int count = 0;

                foreach (var entry in dataArr.OfType<JObject>())
                {
                    string? key = entry["key"]?.ToString();
                    string? value = entry["value"]?.ToString();
                    int isEncrypted = entry["isEncrypted"]?.Value<int>() ?? 0;

                    if (string.IsNullOrEmpty(key) || value == null) continue;

                    // 解密敏感字段
                    if (isEncrypted == 1 && encKey != null && SyncEncryption.IsEncrypted(value))
                    {
                        try { value = SyncEncryption.Decrypt(value, encKey); }
                        catch { continue; } // 解密失败跳过该项
                    }

                    ApplySettingValue(settings, key, value);
                    count++;
                }

                if (count > 0) settings.Save();
                return count;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] failed to restore settings: {ex.Message}");
                return -1;
            }
        }

        #endregion

        #region 本地备份 / 恢复 / 导出

        // 本地备份目录与文件（覆盖式，仅保留最后一个）。
        // 新格式为 zip 包：config-bundle.json（全部 JSON 配置打包）+ sidedesk.db（SQLite 一致性快照）
        private static string BackupDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "backup");
        private static string LastBackupZip => Path.Combine(BackupDir, "last-backup.zip");
        // 旧格式（纯 JSON bundle）：仅用于兼容恢复，新备份一律写 zip 并清理旧文件
        private static string LastBackupFile => Path.Combine(BackupDir, "last-backup.json");

        /// <summary>是否存在本地备份（新 zip 或旧 json 格式）。</summary>
        public static bool HasLocalBackup() => File.Exists(LastBackupZip) || File.Exists(LastBackupFile);

        /// <summary>本地备份目录（%LocalAppData%\SideDesk\backup），供「选择备份文件恢复」对话框定位默认目录。</summary>
        public static string LocalBackupDir => BackupDir;

        /// <summary>获取最后一次本地备份的时间（无则返回 null）。</summary>
        public static DateTime? GetLocalBackupTime()
        {
            if (File.Exists(LastBackupZip)) return File.GetLastWriteTime(LastBackupZip);
            if (File.Exists(LastBackupFile)) return File.GetLastWriteTime(LastBackupFile);
            return null;
        }

        /// <summary>创建本地备份（覆盖式，只保留最后一个）：JSON 配置 + SQLite 快照打包为 zip。返回是否成功。</summary>
        public static bool CreateLocalBackup()
        {
            try
            {
                Directory.CreateDirectory(BackupDir);
                BuildBackupZip(LastBackupZip);
                // 清理旧格式备份，避免恢复时二义
                if (File.Exists(LastBackupFile)) File.Delete(LastBackupFile);
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Backup] backup failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>导出备份 zip 到指定路径（设置页「导出」用，内容与本地备份一致）。</summary>
        public static void ExportBackupZip(string destPath)
        {
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            BuildBackupZip(destPath);
        }

        /// <summary>构建备份 zip：config-bundle.json（全部 JSON 配置）+ sidedesk.db（VACUUM INTO 一致性快照，已合并 WAL）。
        /// 先写 .tmp 再替换，避免中途失败留下半截 zip。</summary>
        private static void BuildBackupZip(string destZip)
        {
            string tmpZip = destZip + ".tmp";
            string? dbSnap = null;
            try
            {
                if (File.Exists(tmpZip)) File.Delete(tmpZip);
                using (var zip = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
                {
                    var entry = zip.CreateEntry("config-bundle.json", CompressionLevel.Optimal);
                    using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                        w.Write(BuildConfigBundleJson(indented: true));

                    // SQLite 快照（db 不存在时跳过，例如全新安装未落库）
                    dbSnap = Path.Combine(Path.GetTempPath(), $"sidedesk-db-snap-{Guid.NewGuid():N}.db");
                    if (LocalDbService.CreateSnapshot(dbSnap))
                        zip.CreateEntryFromFile(dbSnap, "sidedesk.db", CompressionLevel.Optimal);
                }
                File.Move(tmpZip, destZip, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"tmpZip cleanup failed: {ex.Message}"); }
                try { if (dbSnap != null && File.Exists(dbSnap)) File.Delete(dbSnap); } catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"dbSnap cleanup failed: {ex.Message}"); }
            }
        }

        /// <summary>从最后一次本地备份恢复所有配置与数据库。返回恢复的文件数（-1 表示失败/无备份）。</summary>
        public static int RestoreLocalBackup()
        {
            try
            {
                // 新格式 zip：先整体替换 SQLite（含连接池释放与 WAL 边车清理），再写回 JSON 配置
                // （其中 windows.json 会被 ReimportJsonIfExists 重新导入新 db，与备份时点一致）
                if (File.Exists(LastBackupZip))
                    return RestoreFromZipFile(LastBackupZip);
                // 旧格式兼容：纯 JSON bundle
                if (!File.Exists(LastBackupFile)) return -1;
                return RestoreFromBundleJson(File.ReadAllText(LastBackupFile));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Backup] restore failed: {ex.Message}");
                return -1;
            }
        }

        /// <summary>从任意 zip 备份包恢复所有配置与数据库（先替换 SQLite 快照，再写回 JSON 配置）。
        /// 返回恢复的文件数（-1 表示失败）。</summary>
        public static int RestoreFromZipFile(string zipPath)
        {
            string tmp = Path.Combine(Path.GetTempPath(), $"sidedesk-restore-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(tmp);
                ZipFile.ExtractToDirectory(zipPath, tmp);
                string dbSnap = Path.Combine(tmp, "sidedesk.db");
                if (File.Exists(dbSnap))
                {
                    try { LocalDbService.ReplaceDbWithFile(dbSnap); }
                    catch (Exception ex) { Framework.RuntimeLog.Debug($"[Backup] failed to replace SQLite db: {ex.Message}"); }
                }
                string bundle = Path.Combine(tmp, "config-bundle.json");
                if (!File.Exists(bundle)) return 0;
                return RestoreFromBundleJson(File.ReadAllText(bundle));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Backup] restore from zip failed: {ex.Message}");
                return -1;
            }
            finally
            {
                try { Directory.Delete(tmp, true); } catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"tmp dir cleanup failed: {ex.Message}"); }
            }
        }

        /// <summary>从用户选择的备份文件恢复：自动识别 .json 配置包或 .zip 备份包（含无扩展名，按 zip 处理）。
        /// 返回恢复的文件数（-1 表示失败）。</summary>
        public static int RestoreFromBackupFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return -1;
                if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                    return RestoreFromBundleJson(File.ReadAllText(path));
                return RestoreFromZipFile(path);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Backup] restore from file failed: {ex.Message}");
                return -1;
            }
        }

        /// <summary>把打包 JSON 中的文件写回各自的原始位置。返回写回的文件数。</summary>
        public static int RestoreFromBundleJson(string json)
        {
            int count = 0;
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Object)
                return 0;

            foreach (var prop in filesEl.EnumerateObject())
            {
                string? fileContent = prop.Value.GetString();
                if (fileContent == null) continue;
                string target = MapBackupKeyToPath(prop.Name);
                try
                {
                    var dir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(target, fileContent);
                    count++;
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[Backup] failed to write back {prop.Name}: {ex.Message}");
                }
            }

            // 窗口配置主存储已改为 SQLite：若备份写回了 windows.json，需重新导入 sidedesk.db，
            // 否则重启后仍读旧 db，恢复不生效
            try
            {
                string windowsJson = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SideDesk", "windows.json");
                if (File.Exists(windowsJson))
                    LocalDbService.ReimportJsonIfExists(windowsJson);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Backup] failed to re-import windows.json into SQLite: {ex.Message}");
            }
            return count;
        }

        /// <summary>将备份键映射回原始文件路径（与 BuildConfigBundleJson 的键命名一致）。</summary>
        private static string MapBackupKeyToPath(string key)
        {
            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");
            // 主配置(app-settings.json)、用户模板(user-templates.json)、程序注册表(program-registry.json)
            // 均已迁到 %LocalAppData%\SideDesk\ 根目录，备份 key 即文件名，默认映射直接命中
            return Path.Combine(local, key);
        }

        #endregion

        /// <summary>收集本地全部配置文件，打包成一个 JSON 负载。</summary>
        public static string BuildConfigBundleJson(bool indented = false)
        {
            var files = new Dictionary<string, string>();

            // 1) %LocalAppData%\SideDesk\ 下的全部 *.json（app-settings.json、user-templates.json、
            //    program-registry.json、quickgroups.json、bookmarks.json、aitools.json、settings.json 等）
            string localFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");
            AddJsonFilesFromFolder(files, localFolder);

            // 窗口配置主存储为 SQLite（windows.json 已停止写盘）：备份时从内存实时序列化，
            // 键名沿用 windows.json，与恢复路径（写回后 ReimportJsonIfExists 导入 db）保持一致
            try
            {
                if (Application.Current is App app && app.WindowConfigs != null)
                    files["windows.json"] = NJson.JsonConvert.SerializeObject(app.WindowConfigs, NJson.Formatting.Indented);
            }
            catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"serialize windows.json failed: {ex.Message}"); }

            // 主配置(app-settings.json)、用户模板(user-templates.json)、程序注册表(program-registry.json)
            // 已迁到 %LocalAppData%\SideDesk\ 根目录，由上面第 1) 步的 *.json 遍历统一收录，无需再单独添加

            var payload = new
            {
                app = "SideDesk",
                machine = Environment.MachineName,
                syncedAt = DateTime.Now.ToString("o"),
                files
            };
            return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = indented });
        }

        private static void AddJsonFilesFromFolder(Dictionary<string, string> files, string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var path in Directory.GetFiles(folder, "*.json"))
                {
                    string key = Path.GetFileName(path);
                    TryAddFile(files, path, key);
                }
            }
            catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"collect dir scan failed: {ex.Message}"); }
        }

        private static void TryAddFile(Dictionary<string, string> files, string path, string key)
        {
            try
            {
                if (File.Exists(path))
                    files[key] = File.ReadAllText(path);
            }
            catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"collect file failed ({key}): {ex.Message}"); }
        }

        #region 资源排序同步

        /// <summary>
        /// 推送资源排序到服务端。
        /// resourceType: "bar" / "item" / "row"
        /// serverIds: 按当前顺序排列的加密服务端 ID 列表
        /// corpId: 团队模块行调序时传入（团队加密串，user_id 置 0，全团队共享顺序）
        /// </summary>
        public async Task PushResourcePosAsync(string resourceType, List<string> serverIds, string? corpId = null)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (string.IsNullOrEmpty(settings.AccountToken)) return;
            if (serverIds == null || serverIds.Count == 0) return;

            try
            {
                var items = serverIds
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Select((id, idx) => new { resourceServerId = id, posInx = idx })
                    .ToList();
                if (items.Count == 0) return;

                var payload = new { resourceType, items, corpId };
                string json = NJson.JsonConvert.SerializeObject(payload);
                Framework.RuntimeLog.Debug($"[CloudSync] sort push POST {ResourcePosEndpoint}: type={resourceType}, count={items.Count}, corpId={corpId}");

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, ResourcePosEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                string respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Framework.RuntimeLog.Debug($"[CloudSync] sort push response HTTP {(int)resp.StatusCode}: {respBody.Substring(0, Math.Min(respBody.Length, 200))}");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] sort push failed: {ex.Message}");
            }
        }

        /// <summary>
        /// 轻量接口：确保单个模块已同步到服务端，返回加密的 serverId。
        /// 如果模块已有 ServerId 则直接返回，否则调用 /sidebar/sync/item 创建。
        /// </summary>
        public async Task<string?> EnsureItemServerIdAsync(Models.PanelItem item, string barServerId)
        {
            if (!string.IsNullOrEmpty(item.ServerId)) return item.ServerId;

            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (string.IsNullOrEmpty(settings.AccountToken) || string.IsNullOrEmpty(barServerId)) return null;

            try
            {
                // 构建与全量同步一致的 item 载荷（去除列表数据）
                var itemData = BuildItemData(item);
                // 团队 ID 为服务端加密串，直接透传，由后端解析
                string? corpId = null;
                if (item.OwnerType == "team" && !string.IsNullOrEmpty(item.TeamId))
                    corpId = item.TeamId;

                var payload = new
                {
                    barServerId,
                    item = new
                    {
                        localId = item.Id,
                        type = item.Type.ToString(),
                        title = item.Title,
                        corpId,
                        data = itemData
                    }
                };
                string json = NJson.JsonConvert.SerializeObject(payload);
                Framework.RuntimeLog.Debug($"[CloudSync] create module POST {CreateItemEndpoint}: localId={item.Id}");

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, CreateItemEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                string respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Framework.RuntimeLog.Debug($"[CloudSync] create module response: {respBody}");

                var root = JObject.Parse(respBody);
                if (root["code"]?.ToObject<int>() == 200)
                {
                    var serverId = root["data"]?["serverId"]?.ToString();
                    if (!string.IsNullOrEmpty(serverId))
                    {
                        item.ServerId = serverId;
                        return serverId;
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] create module failed: {ex.Message}");
                return null;
            }
        }

        #endregion
}
