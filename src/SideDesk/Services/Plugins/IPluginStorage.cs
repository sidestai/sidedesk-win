using System.Collections.Generic;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件专属 KV 存储（ADR-0032 S2，#414）：实例由宿主构造、<see cref="PluginId"/> 构造时锁死——
/// 插件拿到的句柄无法替他人读写。底层 <c>PluginDatabaseService</c>（plugin-data/&lt;id&gt;.db），
/// 与 sidecar store.*、HTML html.config 同库不同键空间；卸载即删文件（PluginAdminSeam.DeletePluginData）。
/// </summary>
public interface IPluginStorage
{
    /// <summary>本句柄锁死的插件 id。</summary>
    string PluginId { get; }

    /// <summary>读一个键；不存在返回 null。</summary>
    string? Get(string key);

    /// <summary>写入/更新一个键（value 为字符串；结构化数据由插件自行 JSON 序列化）。</summary>
    void Set(string key, string value);

    /// <summary>删除一个键；键不存在返回 false。</summary>
    bool Delete(string key);

    /// <summary>列出全部键（按字典序）。</summary>
    IReadOnlyList<string> Keys();
}

/// <summary>
/// native 插件的**可选**存储注入点（ADR-0032 S2）：实现 <c>ISideDeskPlugin</c> 之外再实现本接口，
/// 宿主在 <c>OnLoaded</c> 前注入锁死 pluginId 的 <see cref="IPluginStorage"/>。
/// 不并入 <c>ISideDeskPlugin</c>（既有契约零破坏，同 ICommandProvider 先例）。
/// </summary>
public interface IPluginStorageUser
{
    /// <summary>宿主注入的存储句柄（卸载时置回 null）；null = 宿主未注入（不应依赖非空）。</summary>
    IPluginStorage? Storage { get; set; }
}

/// <summary>默认实现（宿主构造给插件，锁死 id）。</summary>
internal sealed class PluginStorage : IPluginStorage
{
    public string PluginId { get; }

    public PluginStorage(string pluginId) => PluginId = pluginId;

    public string? Get(string key) => PluginDatabaseService.Get(PluginId, key);

    public void Set(string key, string value) => PluginDatabaseService.Set(PluginId, key, value);

    public bool Delete(string key) => PluginDatabaseService.Delete(PluginId, key);

    public IReadOnlyList<string> Keys() => PluginDatabaseService.Keys(PluginId);
}
