using System.Globalization;

namespace SideDesk.E2eService;

/// <summary>
/// 服务运行参数（命令行 <c>--key value</c> 形态）。解析失败即退出，不做静默兜底——
/// 部署脚本与服务参数必须字面一致，猜错比报错危险。
/// </summary>
public sealed class E2eServiceOptions
{
    /// <summary>环回监听端口（默认 19295：19191/19192/19195 已被宿主产品占用，取同段空闲位）。</summary>
    public int Port { get; private set; } = 19295;

    /// <summary>被驱动的仓库根（须含 <c>tests/SideDesk.IntegrationTests</c>）。</summary>
    public string RepoRoot { get; private set; } = "";

    /// <summary>作业产物根目录：每个作业一个 <c>&lt;id&gt;/</c> 子目录（TRX / 原始日志 / job.json）。</summary>
    public string WorkDir { get; private set; } = "";

    /// <summary>dotnet 可执行文件。guest 上钉 <c>C:\dotnet\dotnet.exe</c>，避免 PATH 解析漂移。</summary>
    public string DotNetPath { get; private set; } = "dotnet";

    /// <summary>默认构建配置（作业可逐次覆盖）。</summary>
    public string Configuration { get; private set; } = "Debug";

    public static E2eServiceOptions Parse(string[] args)
    {
        var o = new E2eServiceOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (key)
            {
                case "--port": o.Port = ParsePort(Next()); break;
                case "--repo": o.RepoRoot = Require(Next(), key); break;
                case "--work-dir": o.WorkDir = Require(Next(), key); break;
                case "--dotnet": o.DotNetPath = Require(Next(), key); break;
                case "--configuration": o.Configuration = Require(Next(), key); break;
                default:
                    throw new ArgumentException($"未知参数：{key}（用法见 tools/e2e-service/README.md）");
            }
        }

        // RepoRoot 缺省：从当前目录向上找到含 SideDesk.slnx 的一层（本地直接 dotnet run 的便利路径）
        if (string.IsNullOrWhiteSpace(o.RepoRoot))
            o.RepoRoot = FindRepoRoot(Directory.GetCurrentDirectory())
                ?? throw new ArgumentException("未指定 --repo 且当前目录向上找不到 SideDesk.slnx");

        if (!Directory.Exists(Path.Combine(o.RepoRoot, "tests", "SideDesk.IntegrationTests")))
            throw new ArgumentException($"RepoRoot 下找不到 tests/SideDesk.IntegrationTests：{o.RepoRoot}");

        if (string.IsNullOrWhiteSpace(o.WorkDir))
            o.WorkDir = Path.Combine(o.RepoRoot, "artifacts", "e2e-service");
        Directory.CreateDirectory(o.WorkDir);

        return o;
    }

    private static int ParsePort(string? raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) || p < 1 || p > 65535)
            throw new ArgumentException($"--port 非法：{raw}");
        return p;
    }

    private static string Require(string? value, string key)
        => string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{key} 缺值") : value;

    private static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SideDesk.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
