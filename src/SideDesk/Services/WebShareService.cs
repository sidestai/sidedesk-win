using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Web;

namespace SideDesk.Services;

/// <summary>
/// 网页弹窗分享服务（#57）：渠道表 + 本机进程检测 + 分享动作规划 + 页内悬浮按钮注入脚本生成。
/// 桌面端能力矩阵（2025-09 官方文档核实，见 issue #57）：
/// - 钉钉/飞书有官方 scheme（打开客户端承载链接）→ SchemeShare
/// - 微信/QQ/企业微信无公开桌面分享接口 → ClipboardSummon（复制+唤起+提示粘贴）
/// 策略表数据驱动：厂商未来开放接口只改 Channels 表，不改逻辑。
/// 本类保持纯逻辑（进程检测/规划/脚本生成），剪贴板与窗口前台等副作用由调用方（WebViewWindow）执行。
/// </summary>
public static class WebShareService
{
    /// <summary>分享渠道定义：进程名任一存活即出现；ShareSchemeTemplate 非空 = 有官方分享接口。</summary>
    public sealed record Channel(
        string Id,
        string NameKey,           // i18n 语义键（品牌名在各语言的呈现）
        string Emoji,             // 按钮图标（无外部资源依赖，任何站点 CSP 下可用）
        string[] ProcessNames,    // 本机进程名（不含 .exe，大小写不敏感，多版本别名并列）
        string? ShareSchemeTemplate, // 官方分享 scheme 模板，{url} 占位；null = 无官方接口
        string? SummonScheme);    // 唤起 scheme（聚焦客户端），null = 直接找窗口前台

    // 渠道表：顺序即面板展示顺序
    internal static readonly Channel[] Channels =
    {
        new("wechat", "webshare.wechat", "💬",
            new[] { "Weixin", "WeChat" },                     // 4.x 改名 Weixin.exe，3.x 为 WeChat.exe
            null, "weixin://"),
        new("wecom", "webshare.wecom", "🏢",
            new[] { "WXWork" },
            null, "wxwork://"),
        new("qq", "webshare.qq", "🐧",
            new[] { "QQ" },
            null, null),
        new("feishu", "webshare.feishu", "🪶",
            new[] { "Feishu" },
            // 飞书 AppLink：在内置浏览器打开链接（精确 host 需装机验证，失败自动回退唤起）
            "feishu://applink.com/client/browser/open?url={url}", "feishu://"),
        new("dingtalk", "webshare.dingtalk", "📌",
            new[] { "Dingtalk", "DingTalkLite" },
            // 钉钉统一跳转协议：PC 侧边栏打开链接（open.dingtalk.com 官方文档）
            "dingtalk://dingtalkclient/page/link?url={url}&pc_slide=true", "dingtalk://"),
    };

    /// <summary>渠道是否在本机运行（进程名任一命中即视为运行）。</summary>
    internal static bool IsRunning(Channel channel)
    {
        foreach (var name in channel.ProcessNames)
        {
            try { if (Process.GetProcessesByName(name).Length > 0) return true; }
            catch { /* 查询失败按未运行处理 */ }
        }
        return false;
    }

    /// <summary>当前可分享渠道（仅本机在跑的），顺序同渠道表。</summary>
    public static List<Channel> GetAvailableChannels() => Channels.Where(IsRunning).ToList();

    /// <summary>
    /// 分享动作规划结果：调用方按序执行——剪贴板 → scheme 启动/窗口前台 → toast 提示。
    /// 纯数据便于单测；HintKey 为 i18n 键，HintArg 为其 {0} 实参（已翻译的渠道显示名）。
    /// </summary>
    public sealed record SharePlan(
        string? CopyText,            // 需放进剪贴板的文本（null=不需要）
        string? LaunchUri,           // 需 Process.Start 的 URI（官方 scheme / 唤起 scheme）
        string[]? ForegroundProcess, // scheme 启动失败时按进程名找窗口前台（兜底）
        string HintKey,              // toast 提示 i18n 键
        string HintArg);

    /// <summary>
    /// 规划一次分享：有官方接口的渠道（钉钉/飞书）触发 scheme；无接口的（微信/QQ/企微）
    /// 统一"复制标题+链接 → 唤起客户端 → 提示粘贴"。未运行/未知渠道返回 null。
    /// </summary>
    public static SharePlan? PlanShare(string channelId, string title, string url)
    {
        var channel = Channels.FirstOrDefault(c => c.Id == channelId);
        if (channel == null || !IsRunning(channel)) return null;

        // 统一先复制：scheme 渠道复制也无害（用户可二次利用），无接口渠道这是主通路
        var copyText = string.IsNullOrWhiteSpace(title) ? url : $"{title}\r\n{url}";

        var displayName = Framework.Lang.T(channel.NameKey);
        if (!string.IsNullOrEmpty(channel.ShareSchemeTemplate))
        {
            var uri = channel.ShareSchemeTemplate!.Replace("{url}", HttpUtility.UrlEncode(url));
            return new SharePlan(copyText, uri, channel.ProcessNames, "webpopup.schemeOpened", displayName);
        }
        return new SharePlan(copyText, channel.SummonScheme, channel.ProcessNames, "webpopup.summonHint", displayName);
    }

    /// <summary>
    /// 生成页内悬浮按钮注入脚本：右下角 fixed 圆形"分享"按钮（i18n 文案作 title），点击展开
    /// 渠道面板、再点收起；面板自底向上展开——复制固定为面板第一项（最顶），渠道随后（#57 终版交互）。
    /// 样式全部走 CSSOM（element.style）——不注入 style 标签文本，任何站点 CSP 下可用；
    /// 仅顶层文档注入（iframe 直接返回）；重复注入幂等（__sdFloatBar 哨兵）。
    /// labels 为宿主侧 Lang.T 翻译后的文案，JSON 序列化嵌入。
    /// </summary>
    public static string BuildInjectionScript(string copyLabel, string shareLabel)
    {
        // UnsafeRelaxedJsonEscaping：中文标签不转义为 \uXXXX，脚本可读可断言（引号仍转义，嵌入安全）
        var options = new JsonSerializerOptions(JsonSerializerDefaults.General)
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var labels = JsonSerializer.Serialize(new { copy = copyLabel, share = shareLabel }, options);
        return """
(function(){
  if (window.self !== window.top) return;
  if (window.__sdFloatBar) return;
  var L = __LABELS__;
  function style(el, s){ for (var k in s) el.style[k] = s[k]; }
  function btn(label, fn){
    var b = document.createElement('div');
    b.textContent = label;
    style(b, {padding:'6px 14px',borderRadius:'16px',background:'rgba(20,20,20,0.72)',color:'#fff',
      fontSize:'12px',lineHeight:'1',cursor:'pointer',userSelect:'none',opacity:'0.75',
      boxShadow:'0 2px 8px rgba(0,0,0,0.3)',transition:'opacity .15s',whiteSpace:'nowrap',
      fontFamily:'system-ui,-apple-system,"Segoe UI",sans-serif'});
    b.onmouseenter = function(){ b.style.opacity = '1'; };
    b.onmouseleave = function(){ b.style.opacity = '0.75'; };
    b.onclick = fn;
    return b;
  }
  // 圆形悬浮主按钮：固定 40px 圆，i18n 文案作 title 提示（避免长译文撑破圆形）
  function roundBtn(label, glyph, fn){
    var b = document.createElement('div');
    b.textContent = glyph;
    b.title = label;
    style(b, {width:'40px',height:'40px',borderRadius:'50%',background:'rgba(20,20,20,0.72)',
      color:'#fff',fontSize:'18px',lineHeight:'40px',textAlign:'center',cursor:'pointer',
      userSelect:'none',opacity:'0.75',boxShadow:'0 2px 8px rgba(0,0,0,0.3)',
      transition:'opacity .15s',fontFamily:'system-ui,-apple-system,"Segoe UI",sans-serif'});
    b.onmouseenter = function(){ b.style.opacity = '1'; };
    b.onmouseleave = function(){ b.style.opacity = '0.75'; };
    b.onclick = fn;
    return b;
  }
  function post(msg){ window.chrome.webview && window.chrome.webview.postMessage(msg); }
  var root = document.createElement('div');
  style(root, {position:'fixed',right:'16px',bottom:'16px',zIndex:'2147483647',display:'flex',
    gap:'8px',alignItems:'center'});
  var menu = document.createElement('div');
  style(menu, {position:'absolute',right:'0',bottom:'100%',marginBottom:'10px',display:'none',
    flexDirection:'column',gap:'6px',alignItems:'flex-end'});
  var toastEl = null;
  function toast(text){
    if (toastEl) toastEl.remove();
    toastEl = document.createElement('div');
    toastEl.textContent = text;
    style(toastEl, {position:'fixed',right:'16px',bottom:'62px',zIndex:'2147483647',padding:'8px 14px',
      borderRadius:'8px',background:'rgba(20,20,20,0.85)',color:'#fff',fontSize:'12px',
      boxShadow:'0 2px 8px rgba(0,0,0,0.3)',transition:'opacity .3s',opacity:'0',
      fontFamily:'system-ui,-apple-system,"Segoe UI",sans-serif'});
    document.body.appendChild(toastEl);
    requestAnimationFrame(function(){ toastEl.style.opacity = '1'; });
    setTimeout(function(){
      toastEl.style.opacity = '0';
      setTimeout(function(){ toastEl && toastEl.remove(); toastEl = null; }, 350);
    }, 2200);
  }
  // 圆形分享按钮：点击展开渠道面板，再点收起（面板外点击同样收起）
  root.appendChild(roundBtn(L.share, '↗', function(){
    if (menu.style.display === 'flex') { menu.style.display = 'none'; return; }
    post({type:'shareMenu'});
  }));
  root.appendChild(menu);
  window.__sdFloatBar = {
    showChannels: function(channels){
      menu.innerHTML = '';
      // 面板底部对齐向上展开：复制固定为第一项（最顶），渠道按宿主检测顺序随后
      menu.appendChild(btn('🔗 ' + L.copy, function(){ post({type:'copy'}); }));
      channels.forEach(function(ch){
        menu.appendChild(btn(ch.emoji + ' ' + ch.name, function(){ post({type:'share', id: ch.id}); }));
      });
      menu.style.display = 'flex';
      // 面板外点击收起
      setTimeout(function(){
        document.addEventListener('pointerdown', function close(ev){
          if (!root.contains(ev.target)) { menu.style.display = 'none'; }
          document.removeEventListener('pointerdown', close);
        });
      }, 0);
    },
    toast: toast
  };
  function mount(){ document.body && document.body.appendChild(root); }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', mount);
  else mount();
})();
""".Replace("__LABELS__", labels);
    }
}
