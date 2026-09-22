using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// Models 序列化往返：JSON 序列化 → 反序列化 → 属性一致。
    /// 这些模型在运行时通过 Newtonsoft.Json 持久化到 SQLite/文件——往返正确性是数据不丢失的前提。
    /// </summary>
    public class ModelsSerializationTests
    {
        private static T Roundtrip<T>(T obj)
        {
            var json = JsonConvert.SerializeObject(obj, Formatting.Indented);
            return JsonConvert.DeserializeObject<T>(json)!;
        }

        // ---------- StickyNote ----------

        [Fact]
        public void StickyNote_Roundtrip()
        {
            var note = new StickyNote
            {
                Id = "test-id-123",
                Content = "测试内容 with unicode ✓ and 中文",
                CreatedAt = new DateTime(2026, 9, 20, 10, 30, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 9, 20, 11, 0, 0, DateTimeKind.Utc),
            };
            var result = Roundtrip(note);
            Assert.Equal(note.Id, result.Id);
            Assert.Equal(note.Content, result.Content);
            Assert.Equal(note.CreatedAt, result.CreatedAt);
            Assert.Equal(note.UpdatedAt, result.UpdatedAt);
        }

        [Fact]
        public void StickyNote_Defaults_NotLost()
        {
            var note = new StickyNote { Id = "x" };
            var result = Roundtrip(note);
            Assert.Equal("", result.Content);  // 默认空串经 JSON 往返仍为空串
        }

        // ---------- S3Source ----------

        [Fact]
        public void S3Source_Roundtrip_AllFields()
        {
            var s3 = new S3Source
            {
                Name = "我的S3",
                Endpoint = "https://s3.amazonaws.com",
                Region = "ap-northeast-1",
                Bucket = "test-bucket",
                AccessKeyId = "AKIA_TEST",
                SecretKeyEncrypted = "encrypted-data",
                SessionTokenEncrypted = "session-token",
                UsePathStyle = true,
                Prefix = "backup/",
                CorpId = "corp-123",
                CorpName = "测试团队",
            };
            var result = Roundtrip(s3);
            Assert.Equal(s3.Name, result.Name);
            Assert.Equal(s3.Endpoint, result.Endpoint);
            Assert.Equal(s3.Region, result.Region);
            Assert.Equal(s3.Bucket, result.Bucket);
            Assert.Equal(s3.AccessKeyId, result.AccessKeyId);
            Assert.Equal(s3.SecretKeyEncrypted, result.SecretKeyEncrypted);
            Assert.Equal(s3.SessionTokenEncrypted, result.SessionTokenEncrypted);
            Assert.Equal(s3.UsePathStyle, result.UsePathStyle);
            Assert.Equal(s3.Prefix, result.Prefix);
            Assert.Equal(s3.CorpId, result.CorpId);
            Assert.Equal(s3.CorpName, result.CorpName);
            Assert.Equal(s3.Id, result.Id);  // GUID 往返一致
        }

        [Fact]
        public void S3Source_List_Roundtrip()
        {
            var list = new List<S3Source>
            {
                new() { Name = "第一个" },
                new() { Name = "第二个", UsePathStyle = true },
            };
            var result = Roundtrip(list);
            Assert.Equal(2, result.Count);
            Assert.Equal("第一个", result[0].Name);
            Assert.Equal("第二个", result[1].Name);
            Assert.True(result[1].UsePathStyle);
            // Id 不冲突
            Assert.NotEqual(result[0].Id, result[1].Id);
        }

        // ---------- WebDavSource ----------

        [Fact]
        public void WebDavSource_Roundtrip()
        {
            var wd = new WebDavSource
            {
                Name = "公司网盘",
                Url = "https://dav.example.com",
                Username = "user@test.com",
                PasswordEncrypted = "enc-pass",
                CorpId = "corp-456",
            };
            var result = Roundtrip(wd);
            Assert.Equal(wd.Name, result.Name);
            Assert.Equal(wd.Url, result.Url);
            Assert.Equal(wd.Username, result.Username);
            Assert.Equal(wd.PasswordEncrypted, result.PasswordEncrypted);
            Assert.Equal(wd.CorpId, result.CorpId);
        }
    }
}
