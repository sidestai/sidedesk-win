using System.Linq;
using SideDesk.Services;
using SideDesk.Services.AgentGateway;
using Xunit;
using Xunit.Abstractions;

namespace SideDesk.Tests;

/// <summary>
/// ADR-0013「宿主内置 chat 目录 ⊆ gateway chat 提供商表」契约断言（fixes #434）：
/// 宿主下拉里选得到、gateway providers.ts 里没有的服务商 = 「选得到、必失败」的目录漂移，
/// 此前仅靠约定无机制拦截。custom 豁免：网关表无此项，宿主 custom 区域靠 baseUrl+model
/// 直连放行（不在 id 清单内）。GatewayContract.ChatProviderIds 由 gen-contract.ts 从
/// providers.ts 生成，本断言与 verify.yml 的生成物漂移检查互补（那道只保证生成物与 TS 源一致，
/// 不保证宿主目录与清单的奇偶）。
/// </summary>
public class GatewayChatProviderContractTests
{
    private readonly ITestOutputHelper _output;

    public GatewayChatProviderContractTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void 内置chat目录_直连厂商须在网关提供商表_中转网关须自带放行要件()
    {
        var svc = new AIConfigService();
        var gatewayIds = GatewayContract.ChatProviderIds.ToHashSet();
        var builtins = svc.GetBuiltinModels().ToList();
        var hostIds = builtins.Select(m => m.Id).ToList();

        // 反向差异仅告警：网关表多出宿主未收录的服务商不是缺陷（宿主目录按需收录）
        var hostOnly = gatewayIds.Where(id => !hostIds.Contains(id)).ToList();
        if (hostOnly.Count > 0)
            _output.WriteLine($"[告警] 网关提供商表存在宿主未收录项（不拦截，供目录扩充参考）: {string.Join(", ", hostOnly)}");

        // 直连厂商（Region=cn/intl）必须进边车 provider 表，否则「语音面板选得到、网关报
        // unknown chat provider」。中转网关（Region=relay，#674）与 custom 同理不进表——
        // 边车对未知 provider 凭 baseUrl+model 放行（chat.ts:69），宿主下发侧已带生效模型。
        var drifted = hostIds
            .Where(id => id != "custom" && !gatewayIds.Contains(id)
                         && builtins.First(m => m.Id == id).Region != "relay")
            .ToList();
        Assert.True(drifted.Count == 0,
            $"宿主内置目录存在网关不认识的 chat 提供商: {string.Join(", ", drifted)}"
            + "——补 gateway/src/chat/providers.ts 并重跑 gen-contract.ts，或从 AIConfigService.BuiltinCatalog 移除");

        // 中转条目的放行要件：baseUrl 与默认模型缺一，下发即被边车拒（model 非空才放行）
        foreach (var g in builtins.Where(m => m.Region == "relay"))
        {
            Assert.False(string.IsNullOrWhiteSpace(g.ApiBaseUrl), $"中转条目 {g.Id} 缺 ApiBaseUrl——边车放行要求");
            Assert.False(string.IsNullOrWhiteSpace(g.DefaultModelId), $"中转条目 {g.Id} 缺 DefaultModelId——边车放行要求");
        }
    }
}
