using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// 不可信层的出网白名单（ADR-0028 / #292）：闸按**信任层**取值 —— 沙箱侧默认全拒，
/// 逐主机授权后放行；可信层不受影响。HTTP 与 DNS 经接缝注入，**不打真网**。
///
/// <para>夹具要点：模块级授权（能力族）与出网白名单是**两道不同的闸** —— 前者管"能不能调 http.*"，
/// 后者管"能去哪"。所以本文件的用例都先把模块级授权备好，再验白名单的效果。</para>
/// </summary>
[Collection("PomodoroServiceSeam")]
public class ModuleSandboxHttpPolicyTests : IDisposable
{
    private const string Module = "sandbox-mod";

    private readonly string _authDir;

    public ModuleSandboxHttpPolicyTests()
    {
        _authDir = Path.Combine(Path.GetTempPath(), "sd-egress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
        ModuleAuthorizationStore.Set(Module, ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "http.*" });
        ModuleApiBus.DnsResolverOverride = _ => new[] { IPAddress.Parse("93.184.216.34") };   // 合规公网地址
        ModuleApiBus.HttpHandlerOverride = () => new FakeHandler();
    }

    public void Dispose()
    {
        ModuleAuthorizationStore.DirOverride = null;
        ModuleApiBus.DnsResolverOverride = null;
        ModuleApiBus.HttpHandlerOverride = null;
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("ok", Encoding.UTF8, "text/plain"),
            });
    }

    private static Task<ModuleApiBus.BusResult> Fetch(string url, ModuleTrustTier tier)
        => ModuleApiBus.Default.InvokeAsync(Module, new[] { "http.*" }, "http.fetch",
            JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?> { ["url"] = url })).RootElement,
            tier);

    [Fact]
    public async Task 不可信层_未授权主机_拒_码是domain_not_authorized()
    {
        var r = await Fetch("https://api.example.com/v1/x", ModuleTrustTier.Untrusted);
        Assert.False(r.Ok);
        Assert.Equal(2009, r.ErrorCode);          // 不是 2003（那是 ADR-0023 的卫兵），也不是空结果
        Assert.Contains("domain_not_authorized", r.ErrorMessage);
    }

    [Fact]
    public async Task 不可信层_授权后_放行到真出站()
    {
        ModuleAuthorizationStore.GrantHttpDomain(Module, "api.example.com");
        var r = await Fetch("https://api.example.com/v1/x", ModuleTrustTier.Untrusted);
        Assert.True(r.Ok);
    }

    [Fact]
    public async Task 可信层_不受白名单限制()
    {
        // 同一模块、同一目标、**未授权** —— 可信层照样放行：白名单是给不可信层的（ADR-0028 §2.3）
        var r = await Fetch("https://api.example.com/v1/x", ModuleTrustTier.Trusted);
        Assert.True(r.Ok);
    }

    [Fact]
    public async Task 白名单不替代黑名单_授权了内网仍被SSRF卫兵拦()
    {
        ModuleAuthorizationStore.GrantHttpDomain(Module, "127.0.0.1");
        var r = await Fetch("http://127.0.0.1:9/x", ModuleTrustTier.Untrusted);
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);          // 过了白名单，倒在海名单上 —— 两层都在
    }

    [Theory]
    [InlineData("a.example.com", true)]
    [InlineData("a.b.example.com", true)]
    [InlineData("example.com", false)]            // 父域要单独授权
    [InlineData("evil-example.com", false)]       // 后缀不等价
    [InlineData("example.com.evil.net", false)]
    public async Task 通配_只覆盖子域(string host, bool allowed)
    {
        ModuleAuthorizationStore.GrantHttpDomain(Module, "*.example.com");
        var r = await Fetch("https://" + host + "/x", ModuleTrustTier.Untrusted);
        Assert.Equal(allowed, r.Ok);
    }

    [Fact]
    public async Task 不可信层_缺url_拒为denied而不是放行()
    {
        var r = await ModuleApiBus.Default.InvokeAsync(Module, new[] { "http.*" }, "http.fetch",
            JsonDocument.Parse("{}").RootElement, ModuleTrustTier.Untrusted);
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
    }

    [Fact]
    public void 授权_归一且幂等_撤销后可逆()
    {
        ModuleAuthorizationStore.GrantHttpDomain(Module, "API.Example.com");        // 大小写归一
        ModuleAuthorizationStore.GrantHttpDomain(Module, "https://api.example.com/v1");  // 整条 URL 贴进来
        var list = ModuleAuthorizationStore.ListHttpDomains(Module);
        Assert.Single(list);
        Assert.Equal("api.example.com", list[0]);
        Assert.True(ModuleAuthorizationStore.IsHttpDomainGranted(Module, "api.example.com"));

        ModuleAuthorizationStore.RevokeHttpDomain(Module, "api.example.com");
        Assert.False(ModuleAuthorizationStore.IsHttpDomainGranted(Module, "api.example.com"));
        Assert.Empty(ModuleAuthorizationStore.ListHttpDomains(Module));
    }

    [Fact]
    public void 无记录_判据为假_fail_closed()
    {
        Assert.False(ModuleAuthorizationStore.IsHttpDomainGranted("never-seen", "api.example.com"));
        Assert.Empty(ModuleAuthorizationStore.ListHttpDomains("never-seen"));
    }

    [Fact]
    public void 空主机名_判据为假()
    {
        ModuleAuthorizationStore.GrantHttpDomain(Module, "api.example.com");
        Assert.False(ModuleAuthorizationStore.IsHttpDomainGranted(Module, ""));
        Assert.False(ModuleAuthorizationStore.IsHttpDomainGranted(Module, "other.example.com"));
    }
}
