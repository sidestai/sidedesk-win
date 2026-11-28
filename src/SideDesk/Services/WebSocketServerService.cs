using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services
{
    /// <summary>
    /// 本地 WebSocket 服务端：程序启动时监听 127.0.0.1:19191，
    /// 供浏览器扩展 / 外部程序与 SideDesk 双向通信。
    /// <para>
    /// 传输层是原始 <see cref="TcpListener"/> + 自实现 RFC 6455（见 <see cref="WsProtocol"/>），
    /// 不走 <c>HttpListener.AcceptWebSocketAsync</c>：后者依赖 Windows http.sys 的升级 API，
    /// Wine 未实现（#584），且 Windows 上还要求 URL ACL（非管理员会拒绝监听）。
    /// </para>
    /// </summary>
    /// <summary>
    /// WebSocket 客户端元数据
    /// </summary>
    public class WsClientInfo
    {
        public Guid Id { get; set; }
        public string UniqId { get; set; } = "";     // 扩展端生成的唯一标识
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public int? TabId { get; set; }
        public DateTime ConnectedAt { get; set; } = DateTime.Now;
    }

    public sealed class WebSocketServerService
    {

        /// <summary>监听地址</summary>
        public const string Host = "127.0.0.1";
        /// <summary>监听端口</summary>
        /// <summary>监听端口：RuntimeConfig 读取（环境变量 SIDESK_WS_PORT > runtime-config.json ws.port > 默认 19191，issue #39）</summary>
        public static readonly int Port = Framework.RuntimeConfig.GetInt("ws.port", Framework.RuntimeConfig.WebSocketPortDefault);

        private TcpListener? _listener;
        private CancellationTokenSource? _cts;
        private readonly ConcurrentDictionary<Guid, WsConnection> _clients = new();
        private readonly ConcurrentDictionary<Guid, WsClientInfo> _clientInfo = new();
        private volatile bool _running;

        /// <summary>收到文本消息时触发（参数：客户端Id, 消息文本）</summary>
        public event Action<Guid, string>? MessageReceived;
        /// <summary>客户端接入时触发</summary>
        public event Action<Guid>? ClientConnected;
        /// <summary>客户端断开时触发</summary>
        public event Action<Guid>? ClientDisconnected;

        /// <summary>服务端是否正在运行</summary>
        public bool IsRunning => _running;
        /// <summary>当前连接的客户端数量</summary>
        public int ClientCount => _clients.Count;
        /// <summary>当前连接客户端的稳定快照（用于一次请求只接受预期收件人应答）</summary>
        public IReadOnlyCollection<Guid> ConnectedClientIds => _clients.Keys.ToArray();

        /// <summary>由组合根构造（<see cref="Composition.AppBootstrap"/>）：构造为空，监听器由 <c>Start()</c> 起。</summary>

        internal WebSocketServerService() { }

        /// <summary>
        /// 启动服务端（幂等：已运行时重复调用无副作用）
        /// </summary>
        public void Start()
        {
            if (_running) return;
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                _cts = new CancellationTokenSource();
                _running = true;
                Framework.RuntimeLog.Debug($"[WebSocketServer] started, listening on ws://{Host}:{Port}/");
                _ = AcceptLoopAsync(_cts.Token);
            }
            catch (Exception ex)
            {
                _running = false;
                Framework.RuntimeLog.Debug($"[WebSocketServer] start failed: {ex.Message}");
            }
        }

        /// <summary>
        /// 停止服务端并断开所有连接
        /// </summary>
        public void Stop()
        {
            if (!_running) return;
            _running = false;

            try { _cts?.Cancel(); } catch { }

            foreach (var kv in _clients)
            {
                try { kv.Value.Abort(); kv.Value.Dispose(); } catch { }
            }
            _clients.Clear();

            try { _listener?.Stop(); } catch { }
            _listener = null;

            try { _cts?.Dispose(); } catch { }
            _cts = null;

            Framework.RuntimeLog.Debug("[WebSocketServer] stopped");
        }

        /// <summary>
        /// 接受连接主循环
        /// </summary>
        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested && _listener != null)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[WebSocketServer] accept connection error: {ex.Message}");
                    continue;
                }

                _ = HandleClientAsync(client, token);
            }
        }

        /// <summary>
        /// 处理单个客户端连接的生命周期：握手（非升级请求由 <see cref="WsConnection.AcceptAsync"/>
        /// 回 400）→ 收消息 → 断开清理。
        /// </summary>
        private async Task HandleClientAsync(TcpClient client, CancellationToken token)
        {
            var id = Guid.NewGuid();
            WsConnection? conn = null;
            try
            {
                client.NoDelay = true;
                conn = await WsConnection.AcceptAsync(id, client, text => OnMessage(id, text), token).ConfigureAwait(false);
                if (conn == null)
                {
                    try { client.Close(); } catch { }
                    return;
                }

                _clients[id] = conn;
                _clientInfo[id] = new WsClientInfo { Id = id };
                ClientConnected?.Invoke(id);
                Framework.RuntimeLog.Debug($"[WebSocketServer] client connected: {id} (current {_clients.Count})");

                await conn.RunAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[WebSocketServer] connection handling error [{id}]: {ex.Message}");
            }
            finally
            {
                _clients.TryRemove(id, out _);
                _clientInfo.TryRemove(id, out _);
                conn?.Dispose();
                ClientDisconnected?.Invoke(id);
                Framework.RuntimeLog.Debug($"[WebSocketServer] client disconnected: {id} (current {_clients.Count})");
            }
        }

        private void OnMessage(Guid id, string text)
        {
            Framework.RuntimeLog.Debug($"[WebSocketServer] message received [{id}]: {text}");
            MessageReceived?.Invoke(id, text);
        }

        /// <summary>
        /// 向指定客户端发送文本消息
        /// </summary>
        public async Task SendAsync(Guid clientId, string message)
        {
            if (_clients.TryGetValue(clientId, out var conn))
            {
                try
                {
                    Framework.RuntimeLog.Debug($"[WebSocketServer] sending message [{clientId}]: {message}");
                    await conn.SendTextAsync(message).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[WebSocketServer] send failed [{clientId}]: {ex.Message}");
                }
            }
            else
            {
                Framework.RuntimeLog.Debug($"[WebSocketServer] send skipped [{clientId}]: socket missing (current={_clients.Count})");
            }
        }

        /// <summary>客户端元数据更新时触发</summary>
        public event Action? ClientInfoUpdated;

        /// <summary>
        /// 更新客户端元数据（由 register 消息触发）
        /// </summary>
        public void UpdateClientInfo(Guid clientId, string uniqId, string title, string url, int? tabId)
        {
            if (_clientInfo.TryGetValue(clientId, out var info))
            {
                info.UniqId = uniqId;
                info.Title = title;
                info.Url = url;
                info.TabId = tabId;
                ClientInfoUpdated?.Invoke();
            }
        }

        /// <summary>
        /// 获取所有已连接客户端的元数据列表
        /// </summary>
        public List<WsClientInfo> GetConnectedClients()
        {
            return _clientInfo.Values.ToList();
        }

        /// <summary>
        /// 向所有已连接客户端广播文本消息
        /// </summary>
        public Task BroadcastAsync(string message) => BroadcastAsync(ConnectedClientIds, message);

        public async Task BroadcastAsync(IEnumerable<Guid> clientIds, string message)
        {
            var recipients = clientIds.ToArray();
            Framework.RuntimeLog.Debug($"[WebSocketServer] broadcasting, recipient count={recipients.Length}");
            foreach (var clientId in recipients)
            {
                if (!_clients.TryGetValue(clientId, out var conn)) continue;
                try
                {
                    Framework.RuntimeLog.Debug($"[WebSocketServer] broadcast to client [{clientId}]: {message}");
                    await conn.SendTextAsync(message).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[WebSocketServer] broadcast failed [{clientId}]: {ex.Message}");
                }
            }
        }
    }
}
