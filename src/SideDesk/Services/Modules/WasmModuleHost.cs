using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Wasmtime;

namespace SideDesk.Services.Modules;

/// <summary>
/// 沙箱资源预算（ADR-0026 §3）。全部是**硬上限**：超限即失败，没有"尽力而为"这一档。
/// 默认值按「一张卡片能用、拿不到整机」定：64 MiB 线性内存、512 KiB 栈、10k 表元素、单实例。
/// </summary>
public sealed record WasmLimits
{
    /// <summary>线性内存上限（<c>memory.grow</c> 到此为止）。</summary>
    public long MemoryBytes { get; init; } = 64L * 1024 * 1024;
    /// <summary>每个表的元素上限（间接调用表，防表爆炸）。</summary>
    public long TableElements { get; init; } = 10_000;
    /// <summary>实例数上限。</summary>
    public int MaxInstances { get; init; } = 1;
    /// <summary>表数上限。</summary>
    public int MaxTables { get; init; } = 4;
    /// <summary>内存数上限（多内存 = 逃逸现有读写的捷径，v1 只给 1）。</summary>
    public int MaxMemories { get; init; } = 1;
    /// <summary>WASM 栈上限（递归爆栈在沙箱里表现为 trap，不是进程崩溃）。</summary>
    public int MaxStackBytes { get; init; } = 512 * 1024;
    /// <summary>epoch 推进周期（毫秒）—— 抢占的时间粒度，见 <see cref="WasmModuleHost"/> 的预算一节。</summary>
    public int TickMs { get; init; } = 25;
    /// <summary>宿主交给模块写响应的工作缓冲大小（一次调用的回包上限）。</summary>
    public int OutBufferBytes { get; init; } = 64 * 1024;
}

/// <summary>
/// 不可信模块的 WASM 沙箱宿主（ADR-0026，#286 —— ADR-0018 §未决 / ADR-0019 §6 里那层"另立项"）。
///
/// <para><b>它补的是哪一层的洞</b>：Sidecar 层（<see cref="ModuleSidecarHost"/>）的子进程边界挡不住
/// 恶意子进程 —— 它能读写整个用户目录、能连网、能常驻。沙箱层把模块关进线性内存里，
/// 除了经 <see cref="ModuleApiBus"/> 声明的能力，它**碰不到任何东西**。</para>
///
/// <para><b>单一对称 ABI（<c>wasm-sandbox/v1</c>）</b>——两个方向走同一个信封
/// <c>{v:1,id,method,params}</c>（与 Sidecar 的 JSON-RPC 2.0 同形，也与 HTML 桥的信封同形）：</para>
/// <list type="bullet">
/// <item>宿主 → 模块：调导出 <c>sideDesk_invoke(inPtr,inLen,outPtr,outCap) -&gt; i32</c>，
/// 返回写入 out 缓冲的字节数；负数 = 模块自报 ABI 违约。</item>
/// <item>模块 → 宿主：调导入 <c>sideDesk.request(inPtr,inLen,outPtr,outCap) -&gt; i32</c>，同签名同语义。
/// 宿主把它路由进 <see cref="ApiBus"/> —— 即 **Sidecar 层与 WASM 层共用同一套能力实现与同一套三时刻判据**
/// （ADR-0019 §6 的"三层同一套能力 API"在这里是字面复用，不是文档承诺）。</item>
/// <item>模块须导出：内存 <c>memory</c>、<c>sideDesk_alloc(size) -&gt; ptr</c>（两方向都要在 guest 内存里落字节）、
/// <c>sideDesk_invoke</c>；可选导出 <c>sideDesk_initialize()</c>（无参无返回，实例化后立即调一次）。</item>
/// </list>
///
/// <para><b>预算与抢占</b>（ADR-0026 §3）：Wasmtime 48 的 <c>Store</c> **没有燃料 API**，
/// 抢占只能走 epoch —— 一个 <see cref="WasmLimits.TickMs"/> 周期的定时器在**有调用在飞时**
/// 推 <c>Engine.IncrementEpoch()</c>，调用前用 <c>SetEpochDeadline</c> 设好还有几拍到期，
/// 到期 trap 码是 <c>Interrupt</c>。所以墙钟预算的分辨率就是 <c>TickMs</c>，
/// 且**只在飞时推进**（空闲的沙箱不烧 CPU）。</para>
///
/// <para><b>不重启</b>：trap 之后的实例状态不可信（可能停在半次写入上），本类**不提供重启**——
/// 重试应由调用方丢弃本实例、用同一个 <see cref="ModuleBytes"/> 建新的（ADR-0026 §5）。
/// 这也让 <see cref="Dispose"/> 与执行中的调用天然互斥：调用方守住"没有在飞的调用才丢"。</para>
/// </summary>
public sealed class WasmModuleHost : IModuleRuntime
{
    /// <summary>ABI 版本闸（与 <see cref="ModuleSidecarHost.ProtocolVersion"/> 同一纪律：不认识就拒绝，不静默降级）。</summary>
    public const string AbiVersion = "wasm-sandbox/v1";

    /// <summary>宿主导入所在的模块名（WAT 里写作 <c>(import "sideDesk" "request" …)</c>）。</summary>
    public const string ImportModule = "sideDesk";

    /// <summary>模块 → 宿主的唯一导入名。</summary>
    public const string ImportRequest = "request";

    /// <summary>模块必须导出的分配器：<c>sideDesk_alloc(i32 size) -&gt; i32 ptr</c>，失败返回 0。</summary>
    public const string ExportAlloc = "sideDesk_alloc";

    /// <summary>模块必须导出的入口：<c>sideDesk_invoke(i32 inPtr, i32 inLen, i32 outPtr, i32 outCap) -&gt; i32</c>。</summary>
    public const string ExportInvoke = "sideDesk_invoke";

    /// <summary>可选导出：<c>sideDesk_initialize()</c>，实例化后调一次（返回类型/参数不符则启动失败）。</summary>
    public const string ExportInitialize = "sideDesk_initialize";

    private const string ExportMemory = "memory";

    /// <summary>
    /// "没有时间预算"的表达法。**不能用 0** —— 实测（Wasmtime 48.0.2）：<c>SetEpochDeadline(0)</c>
    /// 与"从未设置过"是同一种情况，都表示**已经到期**，下一次 epoch 检查立即 trap <c>Interrupt</c>；
    /// 只有远未来的 tick 数才是"不截止"。所以 store 一创建就得设它，否则连实例化都过不去。
    /// </summary>
    private const ulong NoDeadline = (ulong)uint.MaxValue;

    private readonly string _moduleId;
    private readonly IReadOnlyList<string> _declared;
    private readonly WasmLimits _limits;
    private readonly Engine _engine;
    private readonly Module _module;

    private Store? _store;
    private Linker? _linker;
    private Instance? _instance;
    private Memory? _memory;
    private Func<int, int>? _alloc;
    private Func<int, int, int, int, int>? _invoke;
    private Timer? _epochTimer;

    private int _inFlight;
    private int _idSeq;
    private int _started;
    private volatile bool _disposed;

    /// <summary>统一状态机字段（ADR-0027）：NotStarted → Starting → Ready → Exited（报废）。</summary>
    private int _runtimeState = (int)ModuleRuntimeState.NotStarted;

    /// <summary>串行闸：沙箱实例内部可变状态是单线程的（见 <see cref="InvokeAsync"/> 的并发语义）。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>模块声明的能力族（消费面）。判定由 <see cref="ApiBus"/> 的调用期判据用，本类不另设一套。</summary>
    public IReadOnlyList<string> DeclaredCapabilities => _declared;

    /// <summary>模块 id（能力请求以此上报给 <see cref="ModuleApiBus"/>：授权与审计都按它记账）。</summary>
    public string ModuleId => _moduleId;

    /// <summary>宿主能力总线。默认 <see cref="ModuleApiBus.Default"/>（与 Sidecar 层同一个实例）；测试可换成隔离实例。
    /// null = 未接总线（能力请求回 2003 host_bus_unavailable，fail-closed）。</summary>
    public ModuleApiBus? ApiBus { get; set; } = ModuleApiBus.Default;

    /// <summary>信任层：沙箱承载的都是不可信模块（ADR-0019 §6）。</summary>
    public ModuleTrustTier Tier => ModuleTrustTier.Untrusted;

    /// <summary>是否已实例化（<see cref="Start"/> 成功过）。</summary>
    public bool IsStarted => Volatile.Read(ref _started) == 1;

    /// <summary>统一状态机（ADR-0027）。沙箱不握手，Starting 仅在 <see cref="Start"/> 执行期间可见。
    /// **trap 不改状态**：边界失败不污染后续调用（既有用例钉住），实例是否作废是调用方的决定（ADR-0026 §6）。</summary>
    public ModuleRuntimeState State => (ModuleRuntimeState)Volatile.Read(ref _runtimeState);

    /// <summary>
    /// 模块上行事件。**沙箱 ABI v1 没有事件通道**（只有请求/响应两个方向），故本事件永不触发 ——
    /// 保留它是为了让统一契约在两层都可订阅（将来 ABI 扩事件时订阅方零改动）。
    /// 这不是"实现漏了"，是 ABI 的缺口；删掉它会让两层的事件面在类型上不对称。
    /// </summary>
    public event Action<string, JsonElement?>? EventReceived
    {
        add { /* ABI v1 无事件通道 */ }
        remove { }
    }

    /// <summary>边界失败的统一投影（ADR-0027）：实例化失败、执行期 trap / 预算耗尽 / ABI 违约。
    /// 与 <see cref="ModuleSidecarHost.Faulted"/> 同一轴。调用期失败既抛给调用方（异常）也广播在此 ——
    /// 观察者（池的审计）据此看到实例级故障，不必逐个调用点去接异常。</summary>
    public event Action<ModuleRuntimeFault>? Faulted;

    /// <summary>沙箱档（模块 id + 已装订的 wasm 字节），用于失败后按同一份字节重建实例。</summary>
    public byte[] ModuleBytes { get; }

    /// <summary>载入 WASM 字节流（不实例化；<see cref="Start"/> 才建商店与实例）。</summary>
    public static WasmModuleHost FromBytes(string moduleId, byte[] wasm,
        IReadOnlyList<string>? declaredCapabilities = null, WasmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(wasm);
        return Load(moduleId, wasm, declaredCapabilities, limits,
            engine => Module.FromBytes(engine, moduleId, wasm));
    }

    /// <summary>载入 WAT 文本（测试与工具用；产品路径走 <see cref="FromBytes"/>）。
    /// 注意 <see cref="ModuleBytes"/> 存的是 WAT 文本本身 —— 重建实例走本方法，不要喂给 FromBytes。</summary>
    public static WasmModuleHost FromWat(string moduleId, string wat,
        IReadOnlyList<string>? declaredCapabilities = null, WasmLimits? limits = null)
        => Load(moduleId, Encoding.UTF8.GetBytes(wat), declaredCapabilities, limits,
            engine => Module.FromText(engine, moduleId, wat));

    /// <summary>载入 + 建引擎。<paramref name="loader"/> 决定按字节还是按文本解析：
    /// **WAT 必须走 <c>FromText</c>** —— Wasmtime 的 FromBytes 不做格式嗅探（喂 WAT 文本给它
    /// 报的是 "bad magic number"，一个会把人引向"文件坏了"的假线索）。</summary>
    private static WasmModuleHost Load(string moduleId, byte[] bytes,
        IReadOnlyList<string>? declaredCapabilities, WasmLimits? limits, Func<Engine, Module> loader)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
            throw new ArgumentException("模块 id 不能为空", nameof(moduleId));
        var lim = limits ?? new WasmLimits();
        var config = new Config()
            .WithEpochInterruption(true)      // 抢占的唯一手段（Store 无燃料 API）
            .WithMaximumStackSize(lim.MaxStackBytes)
            .WithWasmThreads(false)           // 无共享内存 → 无数据竞争面
            .WithGc(false)                    // 提案面收窄：v1 核心 + bulk memory
            .WithReferenceTypes(false)
            .WithSIMD(false)
            .WithRelaxedSIMD(false, false)    // 只关 SIMD 不关它会 panic（进程级 abort，不是异常）
            .WithBulkMemory(true);            // 主流工具链默认输出要用，且不引入新能力面
        var engine = new Engine(config);
        try
        {
            var module = loader(engine);
            return new WasmModuleHost(moduleId, bytes, declaredCapabilities ?? Array.Empty<string>(), lim, engine, module);
        }
        catch (Exception ex) when (ex is WasmtimeException or FormatException)
        {
            engine.Dispose();
            throw new ModuleSandboxException(WasmFailureKind.ModuleInvalid,
                $"模块 '{moduleId}' 不是合法 WASM/WAT（校验失败）：{ex.Message}", false);
        }
    }

    /// <summary>从磁盘载入（按扩展名判定：<c>.wat</c> 走 <see cref="FromWat"/>，其余走 <see cref="FromBytes"/>）。</summary>
    public static WasmModuleHost FromFile(string moduleId, string path,
        IReadOnlyList<string>? declaredCapabilities = null, WasmLimits? limits = null)
        => FromBytes(moduleId, System.IO.File.ReadAllBytes(path), declaredCapabilities, limits);

    private WasmModuleHost(string moduleId, byte[] bytes, IReadOnlyList<string> declared,
        WasmLimits limits, Engine engine, Module module)
    {
        _moduleId = moduleId;
        ModuleBytes = bytes;
        _declared = declared;
        _limits = limits;
        _engine = engine;
        _module = module;
    }

    /// <summary>
    /// 实例化并接上导入。缺必需导出 / 缺导入 / 超限额都在这里被检出
    /// （<see cref="WasmFailureKind.ModuleInvalid"/> 或 <see cref="WasmFailureKind.ExportMissing"/>），
    /// 不会等到第一次 <see cref="InvokeAsync"/> 才炸。
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
            throw new InvalidOperationException("沙箱已启动过（trap 后的实例不再复用：丢弃本实例重建，ADR-0026 §5）");

        Volatile.Write(ref _runtimeState, (int)ModuleRuntimeState.Starting);
        Store? store = null;
        Linker? linker = null;
        try
        {
            store = new Store(_engine);
            store.SetEpochDeadline(NoDeadline);   // 实例化前就必须设：默认 0 = 已到期（见 NoDeadline）
            store.SetLimits(
                memorySize: _limits.MemoryBytes,
                tableElements: (uint)_limits.TableElements,
                instances: _limits.MaxInstances,
                tables: _limits.MaxTables,
                memories: _limits.MaxMemories);

            linker = new Linker(_engine);
            linker.DefineFunction(ImportModule, ImportRequest, (Func<int, int, int, int, int>)OnGuestRequest);

            var instance = linker.Instantiate(store, _module);
            var memory = instance.GetMemory(ExportMemory)
                ?? throw new ModuleSandboxException(WasmFailureKind.ExportMissing,
                    $"模块未导出内存 '{ExportMemory}'（ABI {AbiVersion}）", false);
            var alloc = instance.GetFunction<int, int>(ExportAlloc)
                ?? throw new ModuleSandboxException(WasmFailureKind.ExportMissing,
                    $"模块未导出 '{ExportAlloc}(i32)->i32'（ABI {AbiVersion}）", false);
            var invoke = instance.GetFunction<int, int, int, int, int>(ExportInvoke)
                ?? throw new ModuleSandboxException(WasmFailureKind.ExportMissing,
                    $"模块未导出 '{ExportInvoke}(i32,i32,i32,i32)->i32'（ABI {AbiVersion}）", false);

            if (instance.GetFunctions().Any(f => string.Equals(f.Item1, ExportInitialize, StringComparison.Ordinal)))
                instance.GetAction(ExportInitialize)!.Invoke();

            _store = store;
            _linker = linker;
            _instance = instance;
            _memory = memory;
            _alloc = alloc;
            _invoke = invoke;
            _epochTimer = new Timer(OnEpochTick, null, _limits.TickMs, _limits.TickMs);
            Volatile.Write(ref _runtimeState, (int)ModuleRuntimeState.Ready);
        }
        catch (ModuleSandboxException ex)
        {
            RaiseFault(ex);
            RollbackFailedStart(store, linker);
            throw;
        }
        catch (WasmtimeException ex)
        {
            var fault = new ModuleSandboxException(WasmFailureKind.ModuleInvalid,
                $"模块 '{_moduleId}' 实例化被拒（缺导入 / 校验失败 / 触限额）：{ex.Message}", false);
            RaiseFault(fault);
            RollbackFailedStart(store, linker);
            throw fault;
        }
        catch
        {
            RollbackFailedStart(store, linker);
            throw;
        }
    }

    /// <summary>
    /// 启动失败的收尾（#291）：把**尚未交给字段**的局部 store/linker 释放掉，并把状态退回未启动。
    /// 修复前的形态是只复位 <c>_started</c>，于是每次"实例化被拒后重建"都留下一个 Store/Linker
    /// —— 而 ADR-0026 §6 规定**重建是唯一的重试方式**，这条路径会被反复走。
    /// </summary>
    private void RollbackFailedStart(Store? store, Linker? linker)
    {
        Interlocked.Exchange(ref _started, 0);
        Volatile.Write(ref _runtimeState, (int)ModuleRuntimeState.NotStarted);
        try { linker?.Dispose(); } catch { /* 收尾不抛，不掩盖原异常 */ }
        try { store?.Dispose(); } catch { }
    }

    /// <summary>
    /// 统一契约的启动入口：把同步的 <see cref="Start"/> 移到线程池，免得调用方被实例化阻塞。
    ///
    /// <para><b>为什么这里不实现 <paramref name="handshakeTimeoutMs"/> 的超时语义</b>：沙箱不握手，
    /// 实例化是**同步且不可安全中断**的（在飞时释放引擎 = 未定义行为）。它的耗时由引擎限额
    /// （栈 / 内存 / 表）与 Wasmtime 的校验界定 —— 比"用 Task.Delay 抢跑、背后继续实例化"
    /// 诚实。该参数在沙箱后端**不生效**：不是漏了，是没有可安全兑现的语义。</para>
    /// </summary>
    public Task StartAsync(int handshakeTimeoutMs = 5000) => Task.Run(Start);

    /// <summary>
    /// 调一次模块。返回 <see cref="ModuleReply"/> 的**语义与 Sidecar 层完全一致**：
    /// 业务失败（<c>IsError</c>）与成功 <c>Result</c> 严格分流；边界失败抛
    /// <see cref="ModuleSandboxException"/> —— 与 ADR-0018 §6 硬规则 3 同一条纪律，
    /// 沙箱里更要紧：trap 后返回 null 会让调用方分不清"模块说没有"与"模块炸了"。
    /// </summary>
    /// <summary>
    /// 调一次模块。**并发语义**（统一契约的一部分）：本后端把调用**串行化** —— 沙箱实例内部的可变状态
    /// （<c>Store</c> 的 epoch 截止、在飞标志、内存句柄、请求序号）都是单线程的，两次调用并发进来会互相破坏
    /// （预算被改写、内存句柄被换），且 Wasmtime 的 <c>Store</c>/<c>Instance</c> 本就不保证线程安全（#291）。
    /// 契约上调用方**不应依赖串行**：换成 Sidecar 后端后同一段代码是真并发 —— 那正是"各后端共一个契约"的意义。
    /// </summary>
    public async Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10_000)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => InvokeCore(method, parameters, timeoutMs)).ConfigureAwait(false);
        }
        catch (ModuleSandboxException ex)
        {
            RaiseFault(ex);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private ModuleReply InvokeCore(string method, object? parameters, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Volatile.Read(ref _started) != 1 || _invoke is null || _alloc is null || _memory is null)
            throw new ModuleSandboxException(WasmFailureKind.ModuleInvalid, "沙箱未启动：先调 Start()", false);
        if (string.IsNullOrEmpty(method))
            throw new ArgumentException("method 不能为空", nameof(method));

        var id = Interlocked.Increment(ref _idSeq).ToString();
        var reqBytes = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, method, parameters });

        var alloc = _alloc;
        var invoke = _invoke;
        var outCap = _limits.OutBufferBytes;
        var inPtr = alloc.Invoke(reqBytes.Length);
        if (inPtr == 0)
            throw new ModuleSandboxException(WasmFailureKind.Trapped,
                $"'{ExportAlloc}' 拒绝分配 {reqBytes.Length} 字节请求缓冲（模块内存预算用尽？）", false);
        var outPtr = alloc.Invoke(outCap);
        if (outPtr == 0)
            throw new ModuleSandboxException(WasmFailureKind.Trapped,
                $"'{ExportAlloc}' 拒绝分配 {outCap} 字节响应缓冲（模块内存预算用尽？）", false);
        reqBytes.CopyTo(_memory.GetSpan(inPtr, reqBytes.Length));

        var store = _store!;
        // 到期拍的换算：预算分辨率就是 TickMs，至少给一拍（否则 deadline=0 = 取消截止，永不中断）
        var ticks = (ulong)Math.Max(1, timeoutMs / Math.Max(1, _limits.TickMs));
        store.SetEpochDeadline(ticks);
        Volatile.Write(ref _inFlight, 1);
        int written;
        try
        {
            written = invoke.Invoke(inPtr, reqBytes.Length, outPtr, outCap);
        }
        catch (WasmtimeException ex)
        {
            throw Classify(ex);
        }
        finally
        {
            Volatile.Write(ref _inFlight, 0);
            store.SetEpochDeadline(NoDeadline);               // 复位成"不截止"（0 是立即到期，不是取消）
            if (!_disposed && _instance is { } inst)
                _memory = inst.GetMemory(ExportMemory) ?? _memory;   // guest 可能 grow 过内存 → 句柄换新
        }

        if (written < 0)
            throw new ModuleSandboxException(WasmFailureKind.AbiViolation,
                $"'{ExportInvoke}' 返回 {written}（负数 = 模块自报 ABI 违约）", false);
        if (written > outCap)
            throw new ModuleSandboxException(WasmFailureKind.AbiViolation,
                $"'{ExportInvoke}' 声称写了 {written} 字节 > 响应缓冲 {outCap}（拒绝越界读）", false);

        var payload = Encoding.UTF8.GetString(_memory.GetSpan(outPtr, written));
        try
        {
            return ParseReply(payload);
        }
        catch (JsonException ex)
        {
            throw new ModuleSandboxException(WasmFailureKind.AbiViolation,
                "响应不是合法 JSON（ABI 违约）：" + ex.Message + " | " + Truncate(payload), false);
        }
    }

    /// <summary>
    /// 模块 → 宿主的能力请求（导入回调）。**在 guest 的执行线程上同步执行** ——
    /// 所以宿主能力实现不得依赖"调用线程会空出来"（ADR-0023 §4 已定的串行 await 纪律）。
    /// 这里的任何异常都转成信封里的 error 帧回给模块：回调里抛异常会被 Wasmtime 变成一次 trap，
    /// 那会把"能力调用失败"误报成"模块坏了"。
    /// </summary>
    private int OnGuestRequest(int inPtr, int inLen, int outPtr, int outCap)
    {
        var id = "";
        try
        {
            if (inLen < 0 || inLen > 1024 * 1024)
                return WriteEnvelope(outPtr, outCap, ErrorEnvelope(id, -32600, "invalid request: 请求长度越界"));
            var text = Encoding.UTF8.GetString(_memory!.GetSpan(inPtr, inLen));
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            id = ReadString(root, "id");
            var method = ReadString(root, "method");
            if (method.Length == 0)
                return WriteEnvelope(outPtr, outCap, ErrorEnvelope(id, -32600, "invalid request: 缺 method"));
            var args = root.TryGetProperty("params", out var p) ? p.Clone() : (JsonElement?)null;

            var bus = ApiBus;
            if (bus is null)
                return WriteEnvelope(outPtr, outCap, ErrorEnvelope(id, 2003, "host_bus_unavailable"));

            // 判据只有一处：授权（安装时刻）+ 声明覆盖（握手时刻）都在 ApiBus 里（ADR-0019 §2）
            var res = bus.InvokeAsync(_moduleId, _declared, method, args,
                ModuleTrustTier.Untrusted).GetAwaiter().GetResult();
            return res.Ok
                ? WriteEnvelope(outPtr, outCap, OkEnvelope(id, res.Result))
                : WriteEnvelope(outPtr, outCap, ErrorEnvelope(id, res.ErrorCode, res.ErrorMessage));
        }
        catch (JsonException ex)
        {
            return WriteEnvelope(outPtr, outCap, ErrorEnvelope(id, -32700, "parse error: " + ex.Message));
        }
        catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Info("Modules",
                $"[wasm] 模块 {_moduleId} 的能力请求失败（转 error 帧，不留成 trap）：{ex.GetType().Name} {ex.Message}");
            return WriteEnvelope(outPtr, outCap, ErrorEnvelope(id, -32603, "internal error"));
        }
    }

    private int WriteEnvelope(int outPtr, int outCap, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > outCap) return -1;      // 与模块自报违约同一形态：模块给的缓冲太小
        bytes.CopyTo(_memory!.GetSpan(outPtr, bytes.Length));   // 越界会在这里抛（guest 传了非法地址）
        return bytes.Length;
    }

    private static string OkEnvelope(string id, object? result)
        => JsonSerializer.Serialize(new { v = 1, id, result });

    private static string ErrorEnvelope(string id, int code, string message)
        => JsonSerializer.Serialize(new { v = 1, id, error = new { code, message } });

    private static string ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>模块回的载荷 → <see cref="ModuleReply"/>（与 Sidecar 层的分流形状逐字一致）。</summary>
    private static ModuleReply ParseReply(string payload)
    {
        using var doc = JsonDocument.Parse(payload);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            var code = err.TryGetProperty("code", out var c) && c.TryGetInt32(out var ci) ? ci : -32000;
            return new ModuleReply
            {
                IsError = true,
                ErrorCode = code,
                ErrorMessage = ReadString(err, "message"),
                ErrorData = err.TryGetProperty("data", out var d) ? d.Clone() : null,
            };
        }
        if (!root.TryGetProperty("result", out var res))
            throw new ModuleSandboxException(WasmFailureKind.AbiViolation,
                "响应既无 result 也无 error：" + Truncate(payload), false);
        return new ModuleReply { Result = res.Clone() };
    }

    /// <summary>执行期的 trap → 两轴分类（ADR-0026 §4）：只有 epoch 截止与燃料耗尽算预算。</summary>
    private static ModuleSandboxException Classify(WasmtimeException ex)
    {
        if (ex is TrapException trap)
        {
            var kind = trap.Type is TrapCode.Interrupt or TrapCode.OutOfFuel
                ? WasmFailureKind.BudgetExhausted
                : WasmFailureKind.Trapped;
            return new ModuleSandboxException(kind,
                $"沙箱内 trap：{trap.Type} —— {trap.Message}",
                ModuleSandboxException.DefaultRecoverable(kind), trap.Type.ToString());
        }
        return new ModuleSandboxException(WasmFailureKind.Trapped, "沙箱执行失败：" + ex.Message, false);
    }

    private static string Truncate(string s, int max = 200) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>把边界失败广播给观察者（ADR-0027）。**只广播，不改状态** ——
    /// trap 后实例是否作废由调用方决定（ADR-0026 §6 的纪律是给调用方的；既有用例
    /// 「trap_归类Trapped_且实例不因此失效」钉住"边界失败不污染后续调用：deadline 已复位，
    /// 第二次调用照常"）。宿主自作主张报废实例会剪断调用方的取证与重试路径。</summary>
    private void RaiseFault(ModuleSandboxException ex)
    {
        try { Faulted?.Invoke(ModuleFault.From(ex)); }
        catch (Exception inner)
        {
            SideDesk.Framework.RuntimeLog.Warn("Modules", $"[wasm] Faulted 订阅者异常（忽略）：{inner.Message}");
        }
    }

    /// <summary>epoch 推进：只在有调用在飞时推（空闲沙箱不烧 CPU），空闲时不推也就不会误伤下一次调用。</summary>
    private void OnEpochTick(object? _)
    {
        if (_disposed || Volatile.Read(ref _inFlight) == 0) return;
        try { _engine.IncrementEpoch(); }
        catch (ObjectDisposedException) { /* Dispose 与最后一拍赛跑：无害 */ }
    }

    /// <summary>释放引擎与商店。调用方须保证**没有在飞的调用**（同任何宿主：边跑边拆是调用方的错）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _runtimeState, (int)ModuleRuntimeState.Exited);
        _epochTimer?.Dispose();
        _epochTimer = null;
        _invoke = null;
        _alloc = null;
        _memory = null;
        _instance = null;
        _linker?.Dispose();
        _linker = null;
        _store?.Dispose();
        _store = null;
        _engine.Dispose();
    }
}
