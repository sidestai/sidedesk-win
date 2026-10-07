using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services
{
    #region API 数据模型

    /// <summary>团队成员</summary>
    public class TeamMember
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>头像 URL（可为空，空时前端用首字占位圆）</summary>
        [JsonProperty("avatar")] public string? Avatar { get; set; }
    }

    /// <summary>团队</summary>
    public class Team
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("members")] public List<TeamMember> Members { get; set; } = new();
        /// <summary>团队码（加入团队凭证，供成员分享）</summary>
        [JsonProperty("inviteCode")] public string? InviteCode { get; set; }
        /// <summary>当前用户是否为该团队管理员（创建者）：可审批申请/邀请成员</summary>
        [JsonProperty("isAdmin")] public bool IsAdmin { get; set; }
    }

    /// <summary>团队加入申请（管理员视角）</summary>
    public class TeamApplication
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("teamId")] public string TeamId { get; set; } = "";
        [JsonProperty("teamName")] public string TeamName { get; set; } = "";
        [JsonProperty("applicantUserId")] public string ApplicantUserId { get; set; } = "";
        [JsonProperty("applicantName")] public string ApplicantName { get; set; } = "";
        [JsonProperty("applicantAvatar")] public string? ApplicantAvatar { get; set; }
    }

    /// <summary>团队邀请（被邀请人视角）</summary>
    public class TeamInvitation
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("teamId")] public string TeamId { get; set; } = "";
        [JsonProperty("teamName")] public string TeamName { get; set; } = "";
        [JsonProperty("inviterName")] public string InviterName { get; set; } = "";
    }

    /// <summary>团队数据模板（后端 team/list 返回项）</summary>
    public class TeamTemplateInfo
    {
        [JsonProperty("localId")] public string LocalId { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("category")] public string Category { get; set; } = "";
        [JsonProperty("targetUrl")] public string TargetUrl { get; set; } = "";
        [JsonProperty("selector")] public string Selector { get; set; } = "";
        [JsonProperty("refreshInterval")] public int RefreshInterval { get; set; } = 60;
        [JsonProperty("selectorType")] public string SelectorType { get; set; } = "";
        [JsonProperty("creatorName")] public string CreatorName { get; set; } = "";
    }

    /// <summary>团队组件库条目</summary>
    public class TeamLibraryItem
    {
        [JsonProperty("itemServerId")] public string ItemServerId { get; set; } = "";
        [JsonProperty("title")] public string? Title { get; set; }
        [JsonProperty("itemType")] public string ItemType { get; set; } = "";
        [JsonProperty("itemData")] public string? ItemData { get; set; }
        [JsonProperty("corpId")] public string? CorpId { get; set; }  // 服务端加密串，与团队列表的 id 格式一致
        [JsonProperty("isMine")] public bool IsMine { get; set; }
        [JsonProperty("creatorName")] public string CreatorName { get; set; } = "";
        [JsonProperty("createdAt")] public DateTime? CreatedAt { get; set; }
    }

    /// <summary>模块归属信息（批量查创建者/团队）</summary>
    public class ItemOwnerInfo
    {
        [JsonProperty("itemServerId")] public string ItemServerId { get; set; } = "";
        [JsonProperty("creatorName")] public string CreatorName { get; set; } = "";
        [JsonProperty("ownerType")] public string OwnerType { get; set; } = "personal"; // personal/team
        [JsonProperty("corpName")] public string CorpName { get; set; } = "";
    }

    #endregion

    /// <summary>
    /// 团队服务：对接后端团队接口。基址、Bearer 注入、信封解包与认证失败记账统一走
    /// <see cref="BackendApiClient"/>（#384）—— 本类只写「方法 + 路径 + 载荷 + 回落值」。
    /// 后端接口尚未实现，前端按约定契约开发，失败时返回 null 由 UI 优雅降级。
    /// </summary>
    public sealed class TeamService
    {
        private readonly BackendApiClient _api = new("[Team]", TimeSpan.FromSeconds(30));

        /// <summary>由组合根构造（<see cref="Composition.AppBootstrap"/>）。</summary>
        internal TeamService() { }

        /// <summary>最近一次请求是否因认证失败（401/403），供 UI 层判断是否需要刷新登录状态</summary>
        public bool LastAuthFailed => _api.LastAuthFailed;

        /// <summary>网络层失败的统一回落文案（业务失败时仍用后端返回的 msg）</summary>
        private static string NetError => Framework.Lang.T("common.networkError");

        #region 1. 团队列表

        /// <summary>GET /api/team/list — 返回团队数组（含成员列表）</summary>
        public async Task<List<Team>?> ListTeamsAsync()
        {
            var r = await _api.SendAsync(HttpMethod.Get, "/api/team/list").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<Team>>() ?? new List<Team>() : null;
        }

        #endregion

        #region 2. 创建团队

        /// <summary>POST /api/team/create — Body: { name }</summary>
        public async Task<Team?> CreateTeamAsync(string name)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/team/create",
                new JObject { ["name"] = name }).ConfigureAwait(false);
            return r.Data is JObject obj ? obj.ToObject<Team>() : null;
        }

        #endregion

        #region 3. 加入团队 / 邀请成员

        /// <summary>POST /api/team/join — Body: { code }，凭团队码申请加入（后端 WS 通知管理员）</summary>
        public async Task<(bool Ok, string Msg)> JoinTeamAsync(string code)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/team/join",
                new JObject { ["code"] = code }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        /// <summary>GET /api/team/applications — 管理员查看团队待处理加入申请</summary>
        public async Task<List<TeamApplication>?> GetApplicationsAsync()
        {
            var r = await _api.SendAsync(HttpMethod.Get, "/api/team/applications").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<TeamApplication>>() ?? new List<TeamApplication>() : null;
        }

        /// <summary>POST /api/team/application/handle — Body: { applicationId, action }，管理员审批加入申请</summary>
        public async Task<(bool Ok, string Msg)> HandleApplicationAsync(string applicationId, string action)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/team/application/handle",
                new JObject { ["applicationId"] = applicationId, ["action"] = action }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        /// <summary>POST /api/team/invite — Body: { corpId, userName }，管理员按用户名邀请成员（后端 WS 通知对方）</summary>
        public async Task<(bool Ok, string Msg)> InviteMemberAsync(string corpId, string userName)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/team/invite",
                new JObject { ["corpId"] = corpId, ["userName"] = userName }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        /// <summary>GET /api/team/invitations — 查看我收到的待处理团队邀请</summary>
        public async Task<List<TeamInvitation>?> GetInvitationsAsync()
        {
            var r = await _api.SendAsync(HttpMethod.Get, "/api/team/invitations").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<TeamInvitation>>() ?? new List<TeamInvitation>() : null;
        }

        /// <summary>POST /api/team/invitation/handle — Body: { applicationId, action }，处理收到的团队邀请</summary>
        public async Task<(bool Ok, string Msg)> HandleInvitationAsync(string applicationId, string action)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/team/invitation/handle",
                new JObject { ["applicationId"] = applicationId, ["action"] = action }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        #endregion

        #region 4. 团队组件库

        /// <summary>GET /api/sidebar/item/team-library[?corpId=X] — 返回指定团队的共享模块列表；省略 corpId 时返回所属全部团队</summary>
        public async Task<List<TeamLibraryItem>?> GetTeamLibraryAsync(string? corpId = null)
        {
            var path = string.IsNullOrEmpty(corpId)
                ? "/api/sidebar/item/team-library"
                : $"/api/sidebar/item/team-library?corpId={corpId}";
            var r = await _api.SendAsync(HttpMethod.Get, path).ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<TeamLibraryItem>>() ?? new List<TeamLibraryItem>() : null;
        }

        /// <summary>GET /api/sidebar/item/creators?ids=... — 批量查询模块创建者与归属（供「我的数据」展示）</summary>
        public async Task<Dictionary<string, ItemOwnerInfo>?> GetItemCreatorsAsync(IEnumerable<string> serverIds)
        {
            var ids = string.Join(",", serverIds.Where(s => !string.IsNullOrEmpty(s)).Distinct());
            if (string.IsNullOrEmpty(ids)) return new Dictionary<string, ItemOwnerInfo>();

            var r = await _api.SendAsync(HttpMethod.Get,
                $"/api/sidebar/item/creators?ids={Uri.EscapeDataString(ids)}").ConfigureAwait(false);
            if (r.Data is not JArray arr) return null;

            var list = arr.ToObject<List<ItemOwnerInfo>>() ?? new List<ItemOwnerInfo>();
            return list.Where(x => !string.IsNullOrEmpty(x.ItemServerId))
                       .GroupBy(x => x.ItemServerId)
                       .ToDictionary(g => g.Key, g => g.First());
        }

        #endregion

        #region 5. 团队数据模板（数据模板市场「团队模板」分类）

        /// <summary>POST /api/sidebar/data-template/team/save — 发布/更新团队模板（按 corpId + localId upsert）</summary>
        public async Task<(bool Ok, string Msg)> SaveTeamTemplateAsync(Models.DataTemplate tpl)
        {
            var body = new JObject
            {
                ["corpId"] = tpl.TeamId,
                ["localId"] = tpl.Id,
                ["name"] = tpl.Name,
                ["description"] = tpl.Description ?? "",
                ["category"] = tpl.Category ?? "",
                ["targetUrl"] = tpl.TargetUrl,
                ["selector"] = tpl.Selector,
                ["selectorType"] = tpl.SelectorType ?? "",
                ["refreshInterval"] = tpl.RefreshIntervalSeconds
            };
            var r = await _api.SendAsync(HttpMethod.Post, "/api/sidebar/data-template/team/save", body).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        /// <summary>POST /api/sidebar/data-template/team/delete — 删除团队模板（按 corpId + localId 定位，软删除）</summary>
        public async Task<(bool Ok, string Msg)> DeleteTeamTemplateAsync(string corpId, string localId)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/sidebar/data-template/team/delete",
                new JObject { ["corpId"] = corpId, ["localId"] = localId }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        /// <summary>POST /api/sidebar/data-template/market/save — 上传/更新个人公开市场模板（按 userId + localId upsert）</summary>
        public async Task<(bool Ok, string Msg)> PublishMarketTemplateAsync(Models.DataTemplate tpl)
        {
            var body = new JObject
            {
                ["localId"] = tpl.Id,
                ["name"] = tpl.Name,
                ["description"] = tpl.Description ?? "",
                ["category"] = tpl.Category ?? "",
                ["targetUrl"] = tpl.TargetUrl,
                ["selector"] = tpl.Selector,
                ["selectorType"] = tpl.SelectorType ?? "",
                ["refreshInterval"] = tpl.RefreshIntervalSeconds
            };
            var r = await _api.SendAsync(HttpMethod.Post, "/api/sidebar/data-template/market/save", body).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        /// <summary>GET /api/sidebar/data-template/market/detail?tid=X — 按加密行 ID 取市场模板详情（官方/团队通用）</summary>
        public async Task<Models.DataTemplate?> GetMarketTemplateAsync(string tid)
        {
            var r = await _api.SendAsync(HttpMethod.Get,
                $"/api/sidebar/data-template/market/detail?tid={Uri.EscapeDataString(tid)}").ConfigureAwait(false);
            if (r.Data is not JObject obj) return null;
            return new Models.DataTemplate
            {
                // Id 用后端 encrypt2 行 ID 密文（tid），不暴露内部主键/明文 localId；旧后端无 tid 时回退 localId
                Id = obj.Value<string>("tid") ?? obj.Value<string>("localId") ?? "",
                Name = obj.Value<string>("name") ?? "",
                Description = obj.Value<string>("description") ?? "",
                Category = obj.Value<string>("category") ?? "",
                TargetUrl = obj.Value<string>("targetUrl") ?? "",
                Selector = obj.Value<string>("selector") ?? "",
                SelectorType = obj.Value<string>("selectorType") ?? "",
                RefreshIntervalSeconds = obj.Value<int?>("refreshInterval") ?? 60,
                TeamId = obj.Value<string>("teamId") ?? ""
            };
        }

        /// <summary>GET /api/sidebar/data-template/team/list?corpId= — 团队内全部上架模板</summary>
        public async Task<List<TeamTemplateInfo>?> GetTeamTemplatesAsync(string corpId)
        {
            var r = await _api.SendAsync(HttpMethod.Get,
                $"/api/sidebar/data-template/team/list?corpId={Uri.EscapeDataString(corpId)}").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<TeamTemplateInfo>>() ?? new List<TeamTemplateInfo>() : null;
        }

        #endregion
    }
}
