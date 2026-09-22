using System;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>Notification JSON 解析：Action 类型/载荷提取/Payload snake_case 映射（纯函数）</summary>
    public class NotificationParsingTests
    {
        // ---------- ParseActionType ----------

        [Theory]
        [InlineData("open_url", NotificationActionType.OpenUrl)]
        [InlineData("open_webview", NotificationActionType.OpenWebView)]
        [InlineData("open_settings", NotificationActionType.OpenSettings)]
        [InlineData("unknown_thing", NotificationActionType.Unknown)]
        [InlineData(null, NotificationActionType.Unknown)]
        [InlineData("", NotificationActionType.Unknown)]
        public void ParseActionType_Mappings(string? input, NotificationActionType expected)
            => Assert.Equal(expected, NotificationAction.ParseActionType(input));

        // ---------- NotificationAction.FromJson ----------

        [Fact]
        public void Action_FromJson_ValidToken()
        {
            var json = JToken.Parse(@"{""type"":""open_url"",""payload"":{""url"":""https://example.com""}}");
            var action = NotificationAction.FromJson(json);
            Assert.NotNull(action);
            Assert.Equal("open_url", action!.Type);
            Assert.Equal("https://example.com", action.GetPayloadString("url"));
        }

        [Fact]
        public void Action_FromJson_NullToken_ReturnsNull()
            => Assert.Null(NotificationAction.FromJson(null));

        // ---------- GetPayload helpers ----------

        [Fact]
        public void PayloadString_MissingKey_ReturnsFallback()
        {
            var action = new NotificationAction { Type = "open_url", Payload = new System.Collections.Generic.Dictionary<string, object>() };
            Assert.Equal("fallback", action.GetPayloadString("missing", "fallback"));
        }

        [Fact]
        public void PayloadNumber_ValidKey_ReturnsValue()
        {
            var action = new NotificationAction
            {
                Type = "test",
                Payload = new System.Collections.Generic.Dictionary<string, object> { ["count"] = 42L }
            };
            Assert.Equal(42, action.GetPayloadNumber("count"));
        }

        [Fact]
        public void PayloadBool_MissingKey_ReturnsFallback()
        {
            var action = new NotificationAction { Type = "test", Payload = new System.Collections.Generic.Dictionary<string, object>() };
            Assert.True(action.GetPayloadBool("missing", true));
        }

        // ---------- NotificationPayload.FromJson ----------

        [Fact]
        public void Payload_FromJson_FullMapping()
        {
            // timestamp 为毫秒整数（非 ISO 字符串）；priority/display_mode 字符串→枚举
            var json = JObject.Parse(@"{
                ""id"": ""notif-123"",
                ""title"": ""测试通知"",
                ""body"": ""内容"",
                ""timestamp"": 1758352800000,
                ""priority"": ""high"",
                ""display_mode"": ""silent""
            }");
            var payload = NotificationPayload.FromJson(json);
            Assert.NotNull(payload);
            Assert.Equal("notif-123", payload!.Id);
            Assert.Equal("测试通知", payload.Title);
            Assert.Equal("内容", payload.Body);
            Assert.Equal(NotificationPriority.High, payload.Priority);
            Assert.Equal(NotificationDisplayMode.Silent, payload.DisplayMode);
            Assert.Equal(2025, payload.Timestamp.Year); // 1758352800000 → 2025-09-20
        }

        [Fact]
        public void Payload_FromJson_IsReadNotParsed_RemainsFalse()
        {
            // is_read 不在 FromJson 映射内——IsRead 是通知中心本地状态（服务端已读走 ServerId + /api/notification/read 同步）
            var json = JObject.Parse(@"{""title"": ""t"", ""is_read"": true}");
            var payload = NotificationPayload.FromJson(json);
            Assert.False(payload!.IsRead);
        }

        [Fact]
        public void Payload_FromJson_BodyFallsBackToContent()
        {
            var json = JObject.Parse(@"{""title"": ""t"", ""content"": ""正文回退""}");
            var payload = NotificationPayload.FromJson(json);
            Assert.Equal("正文回退", payload!.Body);
        }

        [Fact]
        public void Payload_FromJson_MinimalFields()
        {
            var json = JObject.Parse(@"{""title"": ""最小""}");
            var payload = NotificationPayload.FromJson(json);
            Assert.NotNull(payload);
            Assert.Equal("最小", payload!.Title);
        }
    }
}
