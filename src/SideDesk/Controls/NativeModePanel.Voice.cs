// ============================================================================
// NativeModePanel.Voice.cs — 语音会话编排（红线 #8：从 ~11.4k 行巨文件拆出）
// 三条入口共用同一套启停内核：全局热键 / 面板圆钮 / 手机扫码远程。
// 引擎抽象见 Services/Voice/IVoiceRecognizer（issue #44）。
// 本文件只做搬家，不改行为；流式改造见 NativeModePanel.VoiceStream.cs。
// 导航地图：docs/file-map.md
// ============================================================================
using SideDesk.Framework;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SideDesk.Controls
{
    public partial class NativeModePanel
    {
        private StackPanel? _voiceInputContainer;
        private Services.Voice.IVoiceRecognizer? _recognizer; // 引擎抽象（issue #44）：Whisper 优先、SAPI 兜底，由工厂选定
        private bool _isVoiceRecording = false;
        // 语音会话（热键或按钮长按触发）：累计识别文本；热键结束粘贴到焦点位置，按钮结束显示到浮动窗并复制剪贴板；
        // 按钮/状态控件引用供热键路径同步状态（工具栏未启用语音工具时容器仍会被创建）
        private bool _voiceSession = false;
        private bool _voiceSessionByHotkey = false;
        // 会话文本源已迁到 VoiceSessionBuffer（ADR-0014）：它同时承载水位线与版本号，
        // 供流式快照（VoiceTranscriptChanged）与注入路径消费。见 NativeModePanel.VoiceStream.cs
        // 暂时隐藏手机扫码入口，需要时改回 true
        private const bool ShowPhoneScanEntry = false;

        private TextBlock? _voiceStatusRef;
        private VoiceOrbButton? _voiceOrbRef;   // 圆形语音按钮（#84，状态视觉与气泡的唯一入口）
        private Border? _voiceScanRowRef;       // “手机扫码”行（悬停打开二维码浮层）
        private bool _voiceSessionByRemote = false; // 手机扫码远程会话标志（与热键/按钮路径互斥，避免误停）

        /// <summary>语音识别文本变化（本轮会话累计值；空串表示会话开始，热键与按钮长按模式均触发）</summary>
        public event Action<string>? VoiceTextChanged;

        /// <summary>按钮长按语音会话结束（松开按钮），参数为本轮累计文本</summary>
        public event Action<string>? VoiceButtonSessionCompleted;

        /// <summary>设置里的语音启动热键展示值（空时回落默认 Ctrl+B）</summary>
        private static string VoiceStartHotkeyDisplay
        {
            get
            {
                var hk = (Application.Current as App)?.AppSettings?.VoiceStartHotkey;
                return string.IsNullOrWhiteSpace(hk) ? "Ctrl+B" : hk;
            }
        }

        private void InitializeSpeechRecognition(TextBlock statusText, VoiceOrbButton orb)
        {
            try
            {
                // 引擎由工厂选定（auto=SenseVoice 随包优先 → Whisper → SAPI 兜底，issue #44/#83）；SAPI 特有物
                //（语法/输入设备/麦克风恢复/RecognizeCompleted）已下沉到 SapiVoiceRecognizer
                _recognizer = Services.Voice.VoiceEngineFactory.Create();

                // 增量识别事件：会话模式（热键/按钮/远程）逐句累计并实时推送显示；否则保留单句行为
                _recognizer.SentenceRecognized += recognizedText =>
                {
                    UiDispatch.Send(() =>
                    {
                        if (_voiceSession)
                        {
                            // 整句到达即稳定：写缓冲 + 置脏位，真正刷 UI 交给 120ms 泵（ADR-0014）
                            AppendSentenceToSession(recognizedText);
                        }
                        else
                        {
                            SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.recognized", recognizedText));
                            HandleVoiceInput(recognizedText);
                        }
                    });
                };

                // 流式快照（仅 SupportsPartialResults 的引擎触发）：未定稿尾部可回改，
                // 水位线之前的文本不再变动。同样只写缓冲 + 置脏位。
                _recognizer.TranscriptChanged += t => UiDispatch.Send(() => ApplyTranscript(t));

                // 收尾完成：退出录音态（圆钮复位为 Logo + "点我说话"，气泡延时收拢）
                _recognizer.Completed += () =>
                {
                    UiDispatch.Send(() =>
                    {
                        orb.SetRecording(false);
                        SetVoiceStatus(statusText, Framework.Lang.T("common.ready"));
                        _isVoiceRecording = false;
                        _voiceSession = false;
                        _voiceSessionByRemote = false; // 一并复位远程会话标志，避免残留影响下一轮会话的路径判定
                        StopVoiceUiPump();             // 尾帧兜底（正常停止路径已停过，此处幂等）
                    });
                };

                // 声波动画供源：引擎逐帧能量（音频线程回调，OnLevel 只写一个 int 位模式，不切线程）
                _recognizer.InputLevel += orb.OnLevel;

                if (!_recognizer.IsAvailable)
                    SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.voiceInitializationFailed", "no available engine"));

                // 点击切换录音：点击开始，再点一次停止（不再按住；Ctrl+B 走同一套启停路径）
                orb.ToggleRequested += async on =>
                {
                    if (on)
                    {
                        StartVoiceFromButton();
                        return;
                    }
                    string text = await StopVoiceFromButtonAsync(); // 等待尾段冲刷完成（最后一句不丢）
                    if (!string.IsNullOrWhiteSpace(text))
                        VoiceButtonSessionCompleted?.Invoke(text);
                };
            }
            catch (Exception ex)
            {
                SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.voiceInitializationFailed", ex.Message));
            }
        }

        /// <summary>
        /// 语音状态行写入的唯一入口：文本为"就绪"占位时整行收起（#83 用户反馈：不需要就绪行），
        /// 其余状态（聆听/识别结果/初始化失败/远程）显示。所有状态写入路径都必须走这里，
        /// 否则会出现"该显示时没显示/该收起时留一行空文案"的不一致。
        /// </summary>
        private static void SetVoiceStatus(TextBlock status, string text)
        {
            status.Text = text;
            status.Visibility = text == Framework.Lang.T("common.ready") ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StartVoiceRecognition(TextBlock statusText, VoiceOrbButton? orb)
        {
            try
            {
                _isVoiceRecording = true;
                // Logo/文字隐藏 → 声波柱随音量震动（热键与远程路径同样走这里）；
                // "正在聆听"只出现在圆钮气泡这一处（#83 用户反馈：底部状态行重复，已去掉）
                orb?.SetRecording(true);
                // 开麦延后到本帧绘制之后再执行（#83 用户反馈"点了按钮字慢半拍才出来"）：
                // 下面这些都会阻塞 UI 线程——WaveInEvent.StartRecording 要打开音频设备，
                // 浮动窗刷新要建窗/布局；同步执行会把"正在聆听"的可见时刻推到它们之后。
                // 视觉属性先改，帧末即绘；慢活排在渲染之后，两处状态因此同时上屏。
                DeferAfterPaint(() =>
                {
                    try
                    {
                        // 极快双击（点开→点停排在同一帧）会让停止先于开麦执行：此时不要再开麦，
                        // 否则麦克风会在"已停止"状态下打开且无人收尾
                        if (!_isVoiceRecording) return;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        _recognizer?.StartMic();
                        // 开麦耗时留痕（#83）：用户可见的"状态上屏延迟"就来自这里与浮动窗刷新
                        Framework.RuntimeLog.Debug("Voice", $"开麦耗时 {sw.ElapsedMilliseconds}ms（延后到绘制之后执行）");
                    }
                    catch (Exception ex)
                    {
                        SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.failedToStart", ex.Message));
                        _isVoiceRecording = false;
                        orb?.SetRecording(false);
                    }
                });
            }
            catch (Exception ex)
            {
                SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.failedToStart", ex.Message));
                _isVoiceRecording = false;
                orb?.SetRecording(false);
            }
        }

        /// <summary>
        /// 把动作排到本帧绘制之后执行（Background 优先级低于 Render）：用于"先把状态显示出来，
        /// 再做会阻塞 UI 线程的慢活"的场景。异常不得逃逸——后台优先级回调里抛出会打崩进程。
        /// </summary>
        private void DeferAfterPaint(Action action) =>
            UiDispatch.Post(action, DispatcherPriority.Background);

        /// <summary>停止并等待引擎收尾（SenseVoice/Whisper 冲刷尾段需等待转写；SAPI 即时返回，UI 复位由 Completed 驱动）</summary>
        private async Task StopVoiceRecognitionAsync(TextBlock statusText)
        {
            try
            {
                if (_recognizer != null) await _recognizer.StopAsync();
                _isVoiceRecording = false;
            }
            catch (Exception ex)
            {
                SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.failedToStop", ex.Message));
            }
        }

        /// <summary>当前是否正在语音识别（含热键/按钮会话；供多主窗口去重）</summary>
        public bool IsVoiceRecording => _isVoiceRecording;

        /// <summary>
        /// 全局热键启动语音识别：开始累计会话，底部语音按钮同步变为“正在聆听”红色状态。
        /// 返回 false 表示启动失败（引擎不可用等）。
        /// </summary>
        public bool StartVoiceFromHotkey()
        {
            try
            {
                if (_isVoiceRecording) return true;
                if (_voiceInputContainer == null) _voiceInputContainer = CreateVoiceInputContainer();
                if (_voiceOrbRef == null || _voiceStatusRef == null
                    || _recognizer == null || !_recognizer.IsAvailable) return false;

                _voiceSession = true;
                _voiceSessionByHotkey = true;
                Framework.RuntimeLog.Info("[Voice] start source=hotkey (#151 取证)");
                _sessionBuffer.Reset();
                StartVoiceUiPump();
                StartVoiceRecognition(_voiceStatusRef, _voiceOrbRef);
                // 浮动窗占位延后（建窗/布局是 UI 线程慢活，排前面会拖住圆钮上屏，见 DeferAfterPaint）
                DeferAfterPaint(() => VoiceTextChanged?.Invoke(""));
                return _isVoiceRecording;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceHotkey] start failed: {ex.Message}");
                _voiceSession = false;
                return false;
            }
        }

        /// <summary>
        /// 全局热键停止语音识别：返回本轮会话累计文本（仅热键启动的会话；按钮状态由 RecognizeCompleted 复位）。
        /// </summary>
        public async Task<string> StopVoiceFromHotkeyAsync()
        {
            if (!_voiceSession || !_voiceSessionByHotkey) return "";
            if (_voiceStatusRef != null)
                await StopVoiceRecognitionAsync(_voiceStatusRef);
            _voiceSession = false;
            StopVoiceUiPump();                          // 先冲最后一帧快照，再清缓冲（顺序不可换，否则会把空文本推给 UI）
            string text = _sessionBuffer.TakeFinal();
            return text;
        }

        /// <summary>圆钮点击说话：第一次点击开始录音（累计会话）</summary>
        private void StartVoiceFromButton()
        {
            try
            {
                if (_isVoiceRecording) return;
                if (_voiceOrbRef == null || _voiceStatusRef == null
                    || _recognizer == null || !_recognizer.IsAvailable) return;

                _voiceSession = true;
                _voiceSessionByHotkey = false;
                Framework.RuntimeLog.Info("[Voice] start source=button (#151 取证)");
                _sessionBuffer.Reset();
                StartVoiceUiPump();
                StartVoiceRecognition(_voiceStatusRef, _voiceOrbRef);
                // 浮动窗占位延后（同上：先让圆钮/气泡上屏）
                DeferAfterPaint(() => VoiceTextChanged?.Invoke(""));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceButton] start failed: {ex.Message}");
                _voiceSession = false;
            }
        }

        /// <summary>圆钮再点一次停止录音，返回本轮累计文本（远程会话进行中时忽略，避免误停远程识别）。internal 供 ESC 取消编排复用：调用后丢弃返回文本即「取消」(#781)。</summary>
        internal async Task<string> StopVoiceFromButtonAsync()
        {
            if (!_voiceSession || _voiceSessionByHotkey || _voiceSessionByRemote) return "";
            if (_voiceStatusRef != null)
                await StopVoiceRecognitionAsync(_voiceStatusRef);
            _voiceSession = false;
            StopVoiceUiPump();                          // 先冲最后一帧快照，再清缓冲（顺序不可换，否则会把空文本推给 UI）
            string text = _sessionBuffer.TakeFinal();
            return text;
        }

        // ==================== 手机扫码远程语音会话 ====================

        /// <summary>
        /// 手机扫码远程会话启动：把手机经后端 WS 中继的音频流喂给识别引擎（流式转写）。
        /// 与本地会话互斥：本地正在录音或会话进行中时返回 false；引擎不可用等启动失败也返回 false。
        /// </summary>
        public bool StartVoiceFromRemote(System.IO.Stream audioStream)
        {
            try
            {
                if (_isVoiceRecording || _voiceSession) return false;
                if (_voiceInputContainer == null) _voiceInputContainer = CreateVoiceInputContainer();
                if (_voiceOrbRef == null || _voiceStatusRef == null
                    || _recognizer == null || !_recognizer.IsAvailable) return false;

                _voiceSession = true;
                _voiceSessionByHotkey = false;
                _voiceSessionByRemote = true;
                Framework.RuntimeLog.Info("[Voice] start source=remote (#151 取证)");
                _sessionBuffer.Reset();
                StartVoiceUiPump();
                // 音频格式为冻结协议：16kHz/16bit/单声道裸 PCM（经阻塞缓冲流喂入）；
                // 麦克风恢复（SAPI 特有）已下沉到 SapiVoiceRecognizer 收尾自动处理
                _recognizer.StartStream(audioStream);
                StartVoiceRecognition(_voiceStatusRef, _voiceOrbRef);
                if (_voiceStatusRef != null) SetVoiceStatus(_voiceStatusRef, Framework.Lang.T("nativePanel.voiceRemoteListening"));
                DeferAfterPaint(() => VoiceTextChanged?.Invoke("")); // 浮动窗占位延后（同上）
                return _isVoiceRecording;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[MobileVoice] remote start failed: {ex.Message}");
                _voiceSession = false;
                _voiceSessionByRemote = false;
                return false;
            }
        }

        /// <summary>
        /// 手机扫码远程会话停止：返回本轮累计文本（识别收尾由引擎完成，按钮状态由 RecognizeCompleted 复位）。
        /// 结束后在 RecognizeCompleted 中恢复麦克风输入，确保本地按住录音之后仍可用；
        /// 异常中止（手机断连/超时）同样走此路径，是否粘贴由编排层定夺。
        /// </summary>
        public async Task<string> StopVoiceFromRemoteAsync()
        {
            if (!_voiceSession || !_voiceSessionByRemote) return "";
            _voiceSessionByRemote = false;
            if (_voiceStatusRef != null)
                await StopVoiceRecognitionAsync(_voiceStatusRef);
            _voiceSession = false;
            StopVoiceUiPump();                          // 先冲最后一帧快照，再清缓冲（顺序不可换，否则会把空文本推给 UI）
            string text = _sessionBuffer.TakeFinal();
            return text;
        }
    }
}
