// =============================================================================
// SenseVoice 模型预置下载器（ADR-0014）
//
// 用途：把 SenseVoice-Small int8（sherpa-onnx 版）预置到指定目录，使
// SenseVoiceRecognizer.IsModelPresent() 为真——它是语音工厂的首选引擎（五家横评主力），
// 缺模型时工厂会静默回落到 Whisper，**流式出字与整理文字随之失效**。所以本工具是
// 「微信化」这条链路的随包前提，不是可选项。
//
// 用法：dotnet run --project tools/sensevoice-downloader -- <模型目录>
//   release 打包：预置进 packDir/models/sensevoice
//   开发机本地：src\SideDesk\bin\Debug\net10.0-windows10.0.19041\models\sensevoice
//
// 为什么下 tar.bz2 而不是逐文件 HTTP：上游同时提供 HuggingFace 单文件与 GitHub release
// 打包件，**实测目标网络（中国大陆）HuggingFace 与 hf-mirror 均不可达，只有 GitHub release 通**。
// 逐文件方案在这个网络里拿不到模型，等于没有。解压走系统自带的 bsdtar（Windows 10+ 与
// GitHub Actions 的 windows-latest 都带，实测 libarchive 3.8.8 含 bz2lib），**零新依赖**。
// =============================================================================
using System.Diagnostics;
using System.Security.Cryptography;

const string TarballUrl =
    "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/" +
    "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17.tar.bz2";

// 整包 SHA-256（下载完成即校验，防止拿到半截文件或换了内容的同名包）。
// 模型文件自身的哈希另算（见 ModelFileSha256）。
const string TarballSha256 = "7d1efa2138a65b0b488df37f8b89e3d91a60676e416f515b952358d83dfd347e";

// model.int8.onnx 的 SHA-256：落盘前校验。这是「模型确实是我们评测过的那一份」的唯一凭据——
// 少了它，上游换权重、CDN 返回错误页都会被静默接受，而识别质量的变化无从追查。
// 该值与 HuggingFace 上同名单文件的哈希一致（互为佐证：GitHub 打包件与 HF 单文件是同一份字节）。
const string ModelFileSha256 = "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51";

const long ModelFileBytes = 239233841;

if (args.Length < 1)
{
    Console.Error.WriteLine("用法: SenseVoiceDownloader <模型目录>");
    Console.Error.WriteLine("  例: dotnet run --project tools/sensevoice-downloader -- .\\src\\SideDesk\\bin\\Debug\\net10.0-windows10.0.19041\\models\\sensevoice");
    return 2;
}

var target = Path.GetFullPath(args[0]);
Directory.CreateDirectory(target);
Console.WriteLine($"[sensevoice-downloader] 目标目录: {target}");

var modelPath = Path.Combine(target, "model.int8.onnx");
var tokensPath = Path.Combine(target, "tokens.txt");

// ---------- ① 已就位则跳过（按哈希判定，不只看存在） ----------
if (File.Exists(modelPath) && File.Exists(tokensPath)
    && new FileInfo(modelPath).Length == ModelFileBytes
    && string.Equals(await Sha256Async(modelPath), ModelFileSha256, StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("[sensevoice-downloader] 模型已就位且哈希匹配，跳过");
    return 0;
}

var temp = Path.Combine(Path.GetTempPath(), "sensevoice-dl-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
try
{
    // ---------- ② 下载 ----------
    var tarball = Path.Combine(temp, "sv.tar.bz2");
    Console.WriteLine($"[sensevoice-downloader] 下载 {TarballUrl}");
    using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
    await using (var src = await http.GetStreamAsync(TarballUrl))
    await using (var dst = File.Create(tarball))
    {
        await src.CopyToAsync(dst);
    }
    Console.WriteLine($"[sensevoice-downloader] 下载完成 {new FileInfo(tarball).Length / 1024 / 1024} MB");

    var got = await Sha256Async(tarball);
    if (!string.Equals(got, TarballSha256, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"整包哈希不符：期望 {TarballSha256}，实际 {got}");

    // ---------- ③ 解压（bsdtar；不引 NuGet，.NET 的 System.Formats.Tar 不支持 bzip2） ----------
    Console.WriteLine("[sensevoice-downloader] 解压（tar -xjf）");
    RunTar(tarball, temp);

    // ---------- ④ 在解压树里找文件（上游包名带版本号，不写死目录名） ----------
    var foundModel = Directory.EnumerateFiles(temp, "model.int8.onnx", SearchOption.AllDirectories).FirstOrDefault()
        ?? throw new InvalidOperationException("解压后未找到 model.int8.onnx");
    var foundTokens = Directory.EnumerateFiles(temp, "tokens.txt", SearchOption.AllDirectories).FirstOrDefault()
        ?? throw new InvalidOperationException("解压后未找到 tokens.txt");

    // ---------- ⑤ 落盘 + 校验 ----------
    File.Copy(foundModel, modelPath, overwrite: true);
    File.Copy(foundTokens, tokensPath, overwrite: true);

    var finalHash = await Sha256Async(modelPath);
    if (!string.Equals(finalHash, ModelFileSha256, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"模型哈希不符：期望 {ModelFileSha256}，实际 {finalHash}");

    Console.WriteLine($"[sensevoice-downloader] 完成: {modelPath}（{new FileInfo(modelPath).Length / 1024 / 1024} MB）");
    return 0;
}
finally
{
    try { Directory.Delete(temp, recursive: true); } catch { /* 临时目录清不掉不该让下载算失败 */ }
}

/// <summary>调用系统 bsdtar 解压。找不到 tar 时报出可执行的补救说明，而不是一个裸的 Win32Exception。</summary>
static void RunTar(string archive, string intoDir)
{
    var psi = new ProcessStartInfo("tar")
    {
        WorkingDirectory = intoDir,
        RedirectStandardError = true,
        RedirectStandardOutput = true,
        UseShellExecute = false,
    };
    psi.ArgumentList.Add("-xjf");
    psi.ArgumentList.Add(archive);

    Process proc;
    try
    {
        proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 tar");
    }
    catch (Exception ex)
    {
        throw new InvalidOperationException(
            "解压失败：系统没有可用的 tar（Windows 10+ 自带 C:\\Windows\\System32\\tar.exe）。" +
            "请确认 System32 在 PATH 中，或手动解压该 tar.bz2 后把 model.int8.onnx 与 tokens.txt 放进目标目录。" +
            $"底层错误：{ex.Message}", ex);
    }

    var err = proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    if (proc.ExitCode != 0)
        throw new InvalidOperationException($"tar 退出码 {proc.ExitCode}：{err.Trim()}");
}

/// <summary>流式算 SHA-256（模型 200MB+，不整个读进内存）。</summary>
static async Task<string> Sha256Async(string path)
{
    await using var fs = File.OpenRead(path);
    using var sha = SHA256.Create();
    var hash = await sha.ComputeHashAsync(fs);
    return Convert.ToHexString(hash).ToLowerInvariant();
}
