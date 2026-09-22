using Microsoft.AI.Foundry.Local;

// Whisper 模型预置下载器（issue #44）：把 whisper-tiny 下载到指定目录（= 随包分发的 models 目录结构）。
// 用法：dotnet run --project tools/whisper-downloader -- <目标目录>
// 供 release 打包（预置进 packDir/models）与开发机本地准备（复制进 bin 输出目录）。
// 注意：SDK 的 CreateAsync 在内部错误时用 logger 记异常，传 null 会掩盖真实错误（NullReference）——必须给真 logger。
if (args.Length < 1)
{
    Console.Error.WriteLine("用法: WhisperDownloader <模型目录>（下载 whisper-tiny 到该目录）");
    return 2;
}

var target = Path.GetFullPath(args[0]);
Directory.CreateDirectory(target);
Console.WriteLine($"[whisper-downloader] 目标目录: {target}");

var config = new Configuration
{
    AppName = "SideDesk",
    ModelCacheDir = target,
    DisableNonessentialTelemetry = true,
};
await FoundryLocalManager.CreateAsync(config, SilentLogger.Instance, null!);
var catalog = await FoundryLocalManager.Instance.GetCatalogAsync(null!);
var model = await catalog.GetModelAsync("whisper-tiny", null!);

if (await model.IsCachedAsync(null!))
{
    Console.WriteLine("[whisper-downloader] 已存在，跳过下载");
}
else
{
    await model.DownloadAsync(_ => { }, null!);
    Console.WriteLine("[whisper-downloader] 下载完成");
}
var path = await model.GetPathAsync(null!);
Console.WriteLine($"[whisper-downloader] 完成: {path}");
return 0;

/// <summary>静默 logger：SDK 要求非空 ILogger（null 时内部错误会被 NRE 掩盖）</summary>
internal sealed class SilentLogger : Microsoft.Extensions.Logging.ILogger
{
    public static readonly SilentLogger Instance = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => false;
    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
        TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
}
