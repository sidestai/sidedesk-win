using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// 数字员工后端 API 服务：从后端获取用户已选择的数字员工信息与状态。
/// 卡片展示的员工来自"我的员工"列表（sidedesk_user_digital_employee），多处展示数据唯一。
/// 基址、Bearer 注入、信封解包与认证失败记账统一走 <see cref="BackendApiClient"/>（#384）。
/// </summary>
public sealed class DigitalEmployeeApiService
{
    // 单例身份交由组合根（ADR-0025）：本类不再自持静态实例；构造放宽到 internal 供
    // Composition/AppBootstrap 登记，消费方经 AppContainer.Resolve 取用（#270 第 7 批）

    private readonly BackendApiClient _api = new("[DigitalEmployee]", TimeSpan.FromSeconds(15));

    internal DigitalEmployeeApiService() { }

    /// <summary>最近一次请求是否因认证失败（401/403）</summary>
    public bool LastAuthFailed => _api.LastAuthFailed;

    #region 1. 获取我的数字员工列表（卡片展示数据源）

    /// <summary>GET /api/digital-employee/my — 返回用户已选择的员工（含团队/状态设置）</summary>
    public async Task<List<RemoteDigitalEmployee>?> GetMyListAsync()
    {
        var r = await _api.SendAsync(HttpMethod.Get, "/api/digital-employee/my").ConfigureAwait(false);
        return r.Data is JArray arr ? arr.ToObject<List<RemoteDigitalEmployee>>() ?? new List<RemoteDigitalEmployee>() : null;
    }

    #endregion

    #region 2. 更新我的员工设置（状态/团队/备注）

    /// <summary>POST /api/digital-employee/updateMySetting — Body: { id, status?, teamName?, remark? }</summary>
    public async Task<(bool ok, string msg)> UpdateMySettingAsync(int id, string? status = null, string? teamName = null)
    {
        var body = new JObject { ["id"] = id };
        if (status != null) body["status"] = status;
        if (teamName != null) body["teamName"] = teamName;

        var r = await _api.SendAsync(HttpMethod.Post, "/api/digital-employee/updateMySetting", body).ConfigureAwait(false);
        // 网络层失败沿用原实现：回落异常原文（原来 catch 里返回的就是 ex.Message）
        return (r.Ok, r.TransportFailed ? r.TransportError ?? "" : r.Msg);
    }

    #endregion
}

/// <summary>后端"我的数字员工"数据结构（选择记录 + 员工基础信息合并）</summary>
public class RemoteDigitalEmployee
{
    /// <summary>选择记录ID（sidedesk_user_digital_employee.id）</summary>
    public int Id { get; set; }
    /// <summary>员工库ID（sidedesk_digital_employee.id）</summary>
    public int EmployeeId { get; set; }
    public int IsSystem { get; set; }
    public string Name { get; set; } = "";
    public string Emoji { get; set; } = "";
    public string Avatar { get; set; } = "";
    public string Role { get; set; } = "";
    public string Department { get; set; } = "";
    public string Skills { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>所属团队</summary>
    public string TeamName { get; set; } = "";
    /// <summary>状态：online/busy/offline</summary>
    public string Status { get; set; } = "online";
    /// <summary>备注</summary>
    public string Remark { get; set; } = "";
    public int SortOrder { get; set; }
    public DateTime? UpdatedAt { get; set; }

    /// <summary>状态显示文本</summary>
    [Newtonsoft.Json.JsonIgnore]
    public string StatusText => Status switch
    {
        "online" => Framework.Lang.T("common.online"),
        "busy" => Framework.Lang.T("digitalEmployee.busy"),
        "offline" => Framework.Lang.T("common.offline"),
        _ => Framework.Lang.T("common.online")
    };
}
