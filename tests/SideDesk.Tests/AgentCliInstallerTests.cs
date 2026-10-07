using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// agent CLI 兜底安装器（#164 / ADR-0024）：钉住「命令怎么拼」「npm 找不到怎么办」「失败怎么回报」——
/// 这三件事决定了用户点下去看到的是什么，而真实 npm 安装不在单测里跑（它要网络、要写用户全局目录）。
/// </summary>
public class AgentCliInstallerTests
{
    /// <summary>造一个只含 npm.cmd 的临时目录，模拟 PATH 命中</summary>
    private static string MakeNpmDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sidedesk-test-npm-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "npm.cmd"), "@echo off\r\n");
        return dir;
    }

    private static AgentCliInstaller.ProcessOutcome Ok(string output = "") => new(0, output);

    private static AgentCliInstaller.ProcessOutcome Fail(int code, string output = "") => new(code, output);

    [Fact]
    public void 拆分PATH_丢空段并去空白()
    {
        Assert.Empty(AgentCliInstaller.SplitPath(null));
        Assert.Empty(AgentCliInstaller.SplitPath("   "));

        var dirs = AgentCliInstaller.SplitPath("C:\\a;;  D:\\b  ;");
        Assert.Equal(new[] { "C:\\a", "D:\\b" }, dirs);
    }

    [Fact]
    public void 找npm_命中目录里的npm_cmd()
    {
        var dir = MakeNpmDir();
        try
        {
            var found = AgentCliInstaller.FindNpm(new[] { dir });
            Assert.NotNull(found);
            Assert.Equal("npm.cmd", Path.GetFileName(found));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 找npm_目录里没有就返回空()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sidedesk-test-empty-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(AgentCliInstaller.FindNpm(new[] { dir }));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 命令行_含包名且带global标记()
    {
        Assert.Equal("install -g " + AgentCliInstaller.PackageName, AgentCliInstaller.BuildArguments());
        var line = AgentCliInstaller.BuildCommandLine("C:\\tools\\npm.cmd");
        Assert.Contains(AgentCliInstaller.PackageName, line);
        Assert.Contains("-g", line);
        Assert.StartsWith("\"C:\\tools\\npm.cmd\"", line);
    }

    [Fact]
    public async Task 安装指定包_命令行如实拼传入包名()
    {
        var dir = MakeNpmDir();
        string? seenArgs = null;
        try
        {
            AgentCliInstaller.CliRunner runner = (_, args) =>
            {
                seenArgs = args;
                return Task.FromResult(Ok());
            };

            var r = await AgentCliInstaller.InstallPackageAsync("@google/gemini-cli", runner, new[] { dir });

            Assert.True(r.Ok);
            Assert.Equal("install -g @google/gemini-cli", seenArgs);
            Assert.Contains("@google/gemini-cli", r.Command);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 安装指定包_空包名抛参数异常()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            AgentCliInstaller.InstallPackageAsync(" "));
    }

    [Fact]
    public async Task 安装_没有npm_返回哨兵且不执行命令()
    {
        var ran = false;
        AgentCliInstaller.CliRunner runner = (_, _) =>
        {
            ran = true;
            return Task.FromResult(Ok());
        };

        var r = await AgentCliInstaller.InstallClaudeAsync(runner, new List<string> { "C:\\nonexistent-dir" });

        Assert.False(ran);
        Assert.False(r.Ok);
        Assert.True(r.IsNoNpm);
        Assert.Equal(AgentCliInstaller.ExitCodeNoNpm, r.ExitCode);
        Assert.Equal("", r.Command);   // 命令无从构造，就不该编一条出来
    }

    [Fact]
    public async Task 安装_退出码0视为成功()
    {
        var dir = MakeNpmDir();
        string? seenArgs = null;
        try
        {
            AgentCliInstaller.CliRunner runner = (file, args) =>
            {
                Assert.Equal("npm.cmd", Path.GetFileName(file));
                seenArgs = args;
                return Task.FromResult(Ok("added 1 package"));
            };

            var r = await AgentCliInstaller.InstallClaudeAsync(runner, new[] { dir });

            Assert.True(r.Ok);
            Assert.Equal(0, r.ExitCode);
            Assert.Equal(AgentCliInstaller.BuildArguments(), seenArgs);
            Assert.Contains("added 1 package", r.Output);
            Assert.Contains("npm.cmd", r.Command);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 安装_非零退出码如实回报命令与输出()
    {
        var dir = MakeNpmDir();
        try
        {
            AgentCliInstaller.CliRunner runner = (_, _) => Task.FromResult(Fail(1, "npm ERR! network"));

            var r = await AgentCliInstaller.InstallClaudeAsync(runner, new[] { dir });

            Assert.False(r.Ok);
            Assert.Equal(1, r.ExitCode);
            Assert.Contains("npm ERR! network", r.OutputTail);
            Assert.Contains(AgentCliInstaller.PackageName, r.Command);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 安装_宿主侧异常也变成结果而非抛出()
    {
        var dir = MakeNpmDir();
        try
        {
            AgentCliInstaller.CliRunner runner = (_, _) => throw new TimeoutException("超时");

            var r = await AgentCliInstaller.InstallClaudeAsync(runner, new[] { dir });

            Assert.False(r.Ok);
            Assert.Equal(AgentCliInstaller.ExitCodeHostError, r.ExitCode);
            Assert.Contains("超时", r.OutputTail);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 输出尾部_超长时截断且取末尾()
    {
        var dir = MakeNpmDir();
        try
        {
            var long1 = new string('a', 300);
            AgentCliInstaller.CliRunner runner = (_, _) => Task.FromResult(Fail(1, long1 + "TAIL"));

            var r = await AgentCliInstaller.InstallClaudeAsync(runner, new[] { dir });

            Assert.Equal(200, r.OutputTail.Length);
            Assert.EndsWith("TAIL", r.OutputTail);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
