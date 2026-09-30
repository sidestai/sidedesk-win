using Xunit;

// 进程级集成测试本质串行：共享固定端口（19191/19195）、同一 %TEMP%\SideDesk-test 目录，
// 且 ProcessHost 启动时的防御性清理会杀掉并行测试刚拉起的进程。禁用程序集内测试并行。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
