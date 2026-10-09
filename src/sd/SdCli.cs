using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace SideDesk.Cli;

/// <summary>
/// sd —— SideDesk 命令总线 CLI（ADR-0031 P3，#399）：list / describe / invoke。
/// 零项目引用（纯 HttpClient + System.Text.Json），连接运行中的宿主
/// （CommandBusHttpService，默认 127.0.0.1:19193）。
///
/// <para>端口解析与宿主 ADR-0005 同优先级链：env SIDESK_BUS_PORT &gt; sd.exe 旁
/// runtime-config.json 的 bus.port &gt; 默认 19193。</para>
///
/// <para>输出为英文短句 + 错误码（开发者调试面，i18n 豁免见 ADR-0031 §4）。
/// 退出码：0 成功；1 宿主不可达；2 用法错误；3 调用失败（含命令不存在）。</para>
/// </summary>
public static class SdCli
{
    /// <summary>宿主端点默认端口（与 RuntimeConfig.BusPortDefault 对齐；零引用故各自持有常量）。</summary>
    public const int DefaultPort = 19193;

    /// <summary>CLI 入口（可测：输出走注入的 TextWriter，baseUrl 可注入覆盖端口解析）。</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, string? baseUrl = null)
    {
        baseUrl ??= $"http://127.0.0.1:{ResolvePort()}";
        try
        {
            return args switch
            {
                ["list"] => ListAll(baseUrl, stdout, stderr, null),
                ["list", "--provider", var p] => ListAll(baseUrl, stdout, stderr, p),
                ["describe", var name] => Describe(baseUrl, stdout, stderr, name),
                ["invoke", var name] => Invoke(baseUrl, stdout, stderr, name, null, 10_000),
                ["invoke", var name, "--params", var p] => Invoke(baseUrl, stdout, stderr, name, p, 10_000),
                ["invoke", var name, "--timeout", var t] => Invoke(baseUrl, stdout, stderr, name, null, ParseTimeout(t, stderr)),
                ["invoke", var name, "--params", var p, "--timeout", var t] => Invoke(baseUrl, stdout, stderr, name, p, ParseTimeout(t, stderr)),
                ["invoke", var name, "--timeout", var t, "--params", var p] => Invoke(baseUrl, stdout, stderr, name, p, ParseTimeout(t, stderr)),
                ["help"] or ["--help"] or ["-h"] or [] => Usage(stdout, 0),
                _ => Usage(stderr, 2),
            };
        }
        catch (HttpRequestException ex)
        {
            var port = baseUrl;
            stderr.WriteLine($"error: SideDesk host not reachable at {port} ({ex.Message})");
            stderr.WriteLine("       start the SideDesk app, or set SIDESK_BUS_PORT / runtime-config.json bus.port");
            return 1;
        }
    }

    private static int Usage(TextWriter w, int exitCode)
    {
        w.WriteLine("sd - SideDesk command bus CLI");
        w.WriteLine();
        w.WriteLine("usage:");
        w.WriteLine("  sd list [--provider <id>]          list registered commands");
        w.WriteLine("  sd describe <provider.command>     show one command");
        w.WriteLine("  sd invoke <provider.command> [--params '<json>'] [--timeout <ms>]");
        w.WriteLine();
        w.WriteLine("port: env SIDESK_BUS_PORT > runtime-config.json (bus.port, next to sd.exe) > 19193");
        return exitCode;
    }

    private static int ListAll(string baseUrl, TextWriter stdout, TextWriter stderr, string? provider)
    {
        using var http = new HttpClient();
        var json = http.GetStringAsync($"{baseUrl}/commands").GetAwaiter().GetResult();
        using var doc = JsonDocument.Parse(json);
        var sb = new StringBuilder();
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            if (provider != null && c.TryGetProperty("providerId", out var p) && p.GetString() != provider) continue;
            sb.AppendLine(c.GetProperty("name").GetString());
        }
        if (sb.Length == 0)
        {
            stdout.WriteLine(provider == null ? "(no commands registered)" : $"(no commands from provider '{provider}')");
        }
        else
        {
            stdout.Write(sb.ToString());
        }
        return 0;
    }

    private static int Describe(string baseUrl, TextWriter stdout, TextWriter stderr, string name)
    {
        using var http = new HttpClient();
        var json = http.GetStringAsync($"{baseUrl}/commands/{Uri.EscapeDataString(name)}");
        stdout.WriteLine(Pretty(JsonDocument.Parse(json.GetAwaiter().GetResult()).RootElement.Clone()));
        return 0;
    }

    private static int Invoke(string baseUrl, TextWriter stdout, TextWriter stderr, string name, string? paramsJson, int timeoutMs)
    {
        JsonElement? args = null;
        if (paramsJson != null)
        {
            try { args = JsonDocument.Parse(paramsJson).RootElement; }
            catch (JsonException ex)
            {
                stderr.WriteLine($"error: --params is not valid JSON: {ex.Message}");
                return 2;
            }
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(timeoutMs + 5_000) };
        using var content = new StringContent(args?.GetRawText() ?? "null", Encoding.UTF8, "application/json");
        var response = http.PostAsync($"{baseUrl}/commands/{Uri.EscapeDataString(name)}/invoke?timeoutMs={timeoutMs}", content)
            .GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.TryGetProperty("ok", out var ok) && ok.GetBoolean())
        {
            if (root.TryGetProperty("result", out var r) && r.ValueKind != JsonValueKind.Null)
                stdout.WriteLine(Pretty(r.Clone()));
            return 0;
        }
        var code = root.TryGetProperty("errorCode", out var ec) ? ec.GetInt32() : 0;
        var message = root.TryGetProperty("errorMessage", out var em) ? em.GetString() : "unknown error";
        stderr.WriteLine($"error {code}: {message}");
        return 3;
    }

    private static int ParseTimeout(string t, TextWriter stderr)
    {
        if (int.TryParse(t, out var ms) && ms is > 0 and <= 120_000) return ms;
        stderr.WriteLine($"error: invalid --timeout '{t}' (expect 1..120000 ms)");
        return 10_000;
    }

    /// <summary>端口解析：env SIDESK_BUS_PORT &gt; sd.exe 旁 runtime-config.json 的 bus.port &gt; 默认。</summary>
    public static int ResolvePort()
    {
        var env = Environment.GetEnvironmentVariable("SIDESK_BUS_PORT");
        if (int.TryParse(env, out var p)) return p;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "runtime-config.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("bus.port", out var v) && v.ValueKind == JsonValueKind.Number
                    && v.TryGetInt32(out var fromFile))
                    return fromFile;
            }
        }
        catch { /* 配置损坏回落默认 */ }
        return DefaultPort;
    }

    private static string Pretty(JsonElement element) => JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });
}
