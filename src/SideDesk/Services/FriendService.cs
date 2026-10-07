using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services
{
    #region API 数据模型

    /// <summary>好友用户信息</summary>
    public class FriendUser
    {
        // 后端加密串（encrypt2 确定性密文，不暴露真实数字 ID）；本地存储/匹配与回传均用此串
        [JsonProperty("userId")] public string UserId { get; set; } = "";
        [JsonProperty("nickName")] public string NickName { get; set; } = "";
        [JsonProperty("userName")] public string UserName { get; set; } = "";
        [JsonProperty("avatar")] public string Avatar { get; set; } = "";
        [JsonProperty("isOnline")] public int IsOnline { get; set; }
        [JsonProperty("lastOnlineTime")] public DateTime? LastOnlineTime { get; set; }
    }

    /// <summary>好友请求</summary>
    public class FriendRequest
    {
        // 请求记录加密 ID（encrypt2 串），处理时原样回传后端
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("createdAt")] public DateTime? CreatedAt { get; set; }
        [JsonProperty("fromUser")] public FriendUser? FromUser { get; set; }
    }

    #endregion

    /// <summary>
    /// 好友服务：对接后端好友接口。基址、Bearer 注入、信封解包与认证失败记账统一走
    /// <see cref="BackendApiClient"/>（#384）—— 本类只写「方法 + 路径 + 载荷 + 回落值」。
    /// </summary>
    public sealed class FriendService
    {
        // 单例身份交由组合根（ADR-0025）：本类不再自持静态实例；构造放宽到 internal 供
        // Composition/AppBootstrap 登记，消费方经 AppContainer.Resolve 取用（#270 批次 6）

        private readonly BackendApiClient _api = new("[Friend]", TimeSpan.FromSeconds(30));

        internal FriendService() { }

        /// <summary>最近一次请求是否因认证失败（401/403）</summary>
        public bool LastAuthFailed => _api.LastAuthFailed;

        /// <summary>网络层失败的统一回落文案（业务失败时仍用后端返回的 msg）</summary>
        private static string NetError => Framework.Lang.T("common.networkError");

        #region 1. 搜索用户

        /// <summary>GET /api/friend/search?keyword=xxx</summary>
        public async Task<List<FriendUser>?> SearchUserAsync(string keyword)
        {
            var r = await _api.SendAsync(HttpMethod.Get,
                $"/api/friend/search?keyword={Uri.EscapeDataString(keyword)}").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<FriendUser>>() ?? new List<FriendUser>() : null;
        }

        #endregion

        #region 2. 发送好友请求

        /// <summary>POST /api/friend/add — Body: { friendUserId(加密串) }</summary>
        public async Task<(bool ok, string msg)> AddFriendAsync(string friendUserId)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/friend/add",
                new JObject { ["friendUserId"] = friendUserId }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        #endregion

        #region 3. 好友请求列表

        /// <summary>GET /api/friend/requests</summary>
        public async Task<List<FriendRequest>?> GetRequestsAsync()
        {
            var r = await _api.SendAsync(HttpMethod.Get, "/api/friend/requests").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<FriendRequest>>() ?? new List<FriendRequest>() : null;
        }

        #endregion

        #region 4. 处理好友请求

        /// <summary>POST /api/friend/handle — Body: { requestId(加密串), action }</summary>
        public async Task<(bool ok, string msg)> HandleRequestAsync(string requestId, string action)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/friend/handle",
                new JObject { ["requestId"] = requestId, ["action"] = action }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        #endregion

        #region 5. 好友列表

        /// <summary>GET /api/friend/list</summary>
        public async Task<List<FriendUser>?> GetFriendListAsync()
        {
            var r = await _api.SendAsync(HttpMethod.Get, "/api/friend/list").ConfigureAwait(false);
            return r.Data is JArray arr ? arr.ToObject<List<FriendUser>>() ?? new List<FriendUser>() : null;
        }

        #endregion

        #region 6. 删除好友

        /// <summary>DELETE /api/friend/remove — Body: { friendUserId(加密串) }</summary>
        public async Task<(bool ok, string msg)> RemoveFriendAsync(string friendUserId)
        {
            var r = await _api.SendAsync(HttpMethod.Delete, "/api/friend/remove",
                new JObject { ["friendUserId"] = friendUserId }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        #endregion

        #region 7. 我的好友码

        /// <summary>GET /api/friend/myCode，返回（好友码, 是否允许被搜索）</summary>
        public async Task<(string? code, bool allowSearch)> GetMyCodeAsync()
        {
            var r = await _api.SendAsync(HttpMethod.Get, "/api/friend/myCode").ConfigureAwait(false);
            // 取不到 data（网络失败或后端失败）时与原来一样回落 (null, true)
            var code = r.Data?["friendCode"]?.Value<string>();
            var allow = (r.Data?["allowFriendSearch"]?.Value<int>() ?? 1) == 1;
            return (code, allow);
        }

        #endregion

        #region 8. 更换好友码

        /// <summary>POST /api/friend/refreshCode</summary>
        public async Task<string?> RefreshCodeAsync()
        {
            // 空 JObject 序列化即 "{}"，与原实现的显式 "{}" 请求体等价
            var r = await _api.SendAsync(HttpMethod.Post, "/api/friend/refreshCode", new JObject()).ConfigureAwait(false);
            return r.Data?["friendCode"]?.Value<string>();
        }

        #endregion

        #region 9. 设置是否允许被搜索

        /// <summary>POST /api/friend/setSearchable</summary>
        public async Task<(bool ok, string msg)> SetSearchableAsync(bool allow)
        {
            var r = await _api.SendAsync(HttpMethod.Post, "/api/friend/setSearchable",
                new JObject { ["allow"] = allow ? 1 : 0 }).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        #endregion

        #region 10. 修改本人资料（昵称/头像）

        /// <summary>PUT /api/friend/profile — Body: { nickName?, avatar? }，无权限要求，变更后后端实时通知好友</summary>
        public async Task<(bool ok, string msg)> UpdateMyProfileAsync(string? nickName, string? avatar)
        {
            var body = new JObject();
            if (nickName != null) body["nickName"] = nickName;
            if (avatar != null) body["avatar"] = avatar;

            var r = await _api.SendAsync(HttpMethod.Put, "/api/friend/profile", body).ConfigureAwait(false);
            return (r.Ok, r.TransportFailed ? NetError : r.Msg);
        }

        #endregion

        #region 11. 头像缓存直传（OSS 缓存区）

        /// <summary>云盘缓存配置（后端 ossCache 配置下发）</summary>
        private sealed class OssCacheConfig
        {
            [JsonProperty("bucket")] public string Bucket { get; set; } = "";
            [JsonProperty("region")] public string Region { get; set; } = "";
            [JsonProperty("domain")] public string Domain { get; set; } = "";
            [JsonProperty("avatarPrefix")] public string AvatarPrefix { get; set; } = "cache/avatar";
        }

        private static OssCacheConfig? _ossCacheConfig;

        /// <summary>GET /api/friend/ossCacheConfig（结果缓存）</summary>
        private async Task<OssCacheConfig?> GetOssCacheConfigAsync()
        {
            if (_ossCacheConfig != null) return _ossCacheConfig;
            var r = await _api.SendAsync(HttpMethod.Get, "/api/friend/ossCacheConfig").ConfigureAwait(false);
            if (r.Data is not JObject obj) return null;
            _ossCacheConfig = obj.ToObject<OssCacheConfig>();
            return _ossCacheConfig;
        }

        /// <summary>
        /// 头像图片直传 OSS 缓存区（STS 凭证 → V1 签名直传），返回公读访问 URL；失败返回 null。
        /// ossKey 格式：{avatarPrefix}/{yyyyMMddHHmmssfff}_{随机}.jpg
        /// </summary>
        public async Task<string?> UploadAvatarToCacheAsync(byte[] imageBytes)
        {
            try
            {
                if (imageBytes == null || imageBytes.Length == 0) return null;

                var cfg = await GetOssCacheConfigAsync().ConfigureAwait(false);
                if (cfg == null || string.IsNullOrEmpty(cfg.Domain)) return null;

                // STS 凭证复用云盘服务的通用上传凭证接口（/api/common/upload/request-sts-token）
                var sts = await Composition.AppContainer.Resolve<CloudDriveService>().RequestStsTokenAsync().ConfigureAwait(false);
                if (sts == null || string.IsNullOrEmpty(sts.AccessKeyId)) return null;

                string ossKey = $"{cfg.AvatarPrefix.Trim('/')}/{DateTime.Now:yyyyMMddHHmmssfff}_{Random.Shared.Next(1000, 10000)}.jpg";
                // 上传目标 bucket/region 以后端 ossCache 配置为准（STS 响应里的 bucket 仅作兜底）
                string bucket = string.IsNullOrEmpty(cfg.Bucket) ? sts.Bucket : cfg.Bucket;
                string region = string.IsNullOrEmpty(cfg.Region) ? sts.Region : cfg.Region;
                // bucket 为私有 ACL 时，头像对象须单独设 public-read 才能匿名访问
                bool uploaded = await PutBytesToOssAsync(sts, bucket, region, ossKey, imageBytes, "image/jpeg", publicRead: true).ConfigureAwait(false);
                if (!uploaded) return null;

                return $"{cfg.Domain.TrimEnd('/')}/{ossKey}";
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Friend] 头像缓存上传失败: {ex.Message}");
                return null;
            }
        }

        /// <summary>OSS V1 签名直传（字节数组版，可指定 Content-Type；publicRead=true 时对象 ACL 设为公读）</summary>
        private async Task<bool> PutBytesToOssAsync(StsTokenResult sts, string bucket, string region, string ossKey, byte[] data, string contentType, bool publicRead = false)
        {
            try
            {
                string url = $"https://{bucket}.{region}.aliyuncs.com/{ossKey}";
                string date = DateTime.UtcNow.ToString("R");

                // x-oss-* 头须按字典序拼接参与签名（object-acl 在 security-token 之前）
                string canonicalizedOssHeaders = publicRead
                    ? $"x-oss-object-acl:public-read\nx-oss-security-token:{sts.SecurityToken}\n"
                    : $"x-oss-security-token:{sts.SecurityToken}\n";
                string canonicalizedResource = $"/{bucket}/{ossKey}";
                string stringToSign = $"PUT\n\n{contentType}\n{date}\n{canonicalizedOssHeaders}{canonicalizedResource}";
                using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(sts.AccessKeySecret));
                string signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));

                using var content = new ByteArrayContent(data);
                content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

                using var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = content };
                req.Headers.TryAddWithoutValidation("Date", date);
                req.Headers.TryAddWithoutValidation("Authorization", $"OSS {sts.AccessKeyId}:{signature}");
                if (publicRead) req.Headers.TryAddWithoutValidation("x-oss-object-acl", "public-read");
                req.Headers.TryAddWithoutValidation("x-oss-security-token", sts.SecurityToken);

                // OSS 直传不走统一信封（第三方协议），故用裸客户端
                using var resp = await _api.Http.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    string errBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Framework.RuntimeLog.Debug($"[Friend] 头像 OSS 上传失败: HTTP {(int)resp.StatusCode} - {errBody}");
                    return false;
                }
                await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[Friend] 头像 OSS 上传异常: {ex.Message}");
                return false;
            }
        }

        #endregion
    }
}
