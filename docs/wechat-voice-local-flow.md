# 微信 PC 语音输入：客户端**本地**流程（实测整理）

- 日期：2026-09-28
- 对象：微信 PC 4.1.15.13（`C:\Program Files\Tencent\Weixin\4.1.15.13`）
- 方法：静态取证（WRE + Kuna）+ **运行期实测**（`wre-agent` 只读写活体内存 +
  自写多靶金丝雀示踪器，7/15 个函数入口打计数器）
- **本文只讲"本地"这一段**：从按下热键到音频离开本机为止。云端识别本身看不到。

> **证据等级标注**：每条结论后面标【实测】【静态】【推断】。
> 【实测】= 在活的微信进程里量到的；【静态】= 从二进制里读出来的；
> 【推断】= 由前面两者推的，**没有直接验证**。

---

## 一、一句话总览

```
按住 Ctrl+Win
  │
  ├─① 会话编排（Weixin.dll）      读配置、建会话状态
  ├─② 采集（WASAPI / WebRTC ADM） 拿麦克风，**显式要裸音频**
  ├─③ 编码（VoipEngine.dll）      Opus
  └─④ 上行（ilink + Cronet）      出网，到腾讯云的 ASR
                                    （此后本地不可见）
```

**本地的音频前处理：没有。** 自研 DSP 没有、WebRTC APM 没有、系统 APO **被它自己显式关掉**。
微信是**把裸麦克风音频送上去**，识别质量靠**云端大模型**。【实测 + 静态】

---

## 二、逐环详解

### ① 会话编排 —— `Weixin.dll`

| 事实 | 证据 |
|---|---|
| 编排代码在 **`Weixin.dll` 主模块**里，不在插件里 —— 源文件名 `xeditor_app_voice_input_bridge.cc`、`xeditor_app.cc`、`xeditor_pbmsg_util.h` 等直接编译进去了 | 【静态】 |
| 有一个**配置键分发表** `sub_186a704b0`（RVA `0x6a704b0`）：按枚举 `a0 ∈ [0x24,0x5a]` 拼出键名再当 bool 读 | 【静态】 |
| 该分发表**每次语音输入会话被调用 3 次** | 【实测】+3 |
| 它读的键里有 **`clicfg_xwechat_voice_input_ilink`** 与 **`clicfg_xwechat_voice_input_opus`** —— 即"上行走 ilink"与"用 Opus"两个开关 | 【静态】 |
| 同族键还有 `clicfg_xwechat_voice_message_trans_ilink*`（**语音消息转写**，另一条功能） | 【静态】 |

**容易误判的一点**：`ClientEnter/ExitVoiceInput`、`ClientStart/Update/EndVoiceInputComposition`、
`VoiceInputSessionInfo`、`IVoiceInput*` 这一大族字符串，是 **XEditor 应用侧的会话/UI 状态机**。
其中 `ClientEnterVoiceInputSuccess`（RVA `0x21ca4f0`）**在我实测的每一次语音输入里都是 0 ——
包括确认出字的那几次**。⇒ **它不在"出文字"这条链路上，不能当成功标志用。**【实测】

### ② 采集 —— WASAPI，且**显式要裸音频**

采集初始化函数 `sub_18694ae80`（RVA `0x694ae80`）反编译 + 指令级复核：

```c
sub_18694ae80(ADM对象 a0, int a1 /*channels*/) {
    log("%s({channels=%d})", "SetCommunicationsCategoryAndMaybeRawCaptureMode", a1);

    // QueryInterface 取 IAudioClient2（IID 字面值在整个 DLL 里只出现这一次）
    hr = (*(a0 + 0x210))->QueryInterface(IID_IAudioClient2, &client);

    props = *(AudioClientProperties*)0x189a9df20;   // {cbSize=16, bIsOffload=0, eCategory=3, Options=0}
    if (a1 == 1001)          props.eCategory = 0;    // AudioCategory_Other  ← 实测走这条
    if (a1 == 1001 || 1<=a1<=8) props.Options = 1;   // AUDCLNT_STREAMOPTIONS_RAW

    hr = client->SetClientProperties(&props);        // vtable +0x80
    if (FAILED(hr)) log("... (ERROR: IAudioClient2::SetClientProperties=[...])");  // 只记日志，不回退
}
```

**运行期实测（这是本节最硬的部分）**：

| 测量 | 结果 |
|---|---|
| 该函数一次会话被调用几次 | **1 次**（桩记数） |
| 传进去的 `a1` 是多少 | **1001**（把桩改成 `mov [rax],edx` 直接读参数；`0x8903e9 & 0xFFFF`） |
| `SetClientProperties` 成功还是失败 | **成功**（计数器打在调用后的成功/失败分支上，两分支互斥：失败 0 / 成功 +1） |
| `winmm!waveInOpen / waveInStart / PrepareHeader / AddBuffer / Close` | **全 0** —— 出字的会话里也是 0 |

**⇒ 结论**：`a1 = 1001` 是代码里的哨兵值，对应
**`AudioCategory_Other` + `AUDCLNT_STREAMOPTIONS_RAW`**。
也就是说微信**主动**要求"裸采集"：既不要 `Communications` 类别，也**绕过端点效果（APO）**。
采集 API 是 **WASAPI（WebRTC ADM）**，**不是 WinMM**。【实测】

**静态旁证**：

- `Communications` 属性字面值 `0x189a9df20` 在全 DLL 里**只被引用 1 处**（就是上面这个函数）；
  另有第二个同款字面值 `0x1899d4640`，**引用 0 处（死数据）**
- `IAudioClient2` 的 IID 字面值在全 DLL 里**只出现 1 次**（还是这个函数）
- ⇒ **`Weixin.dll` 不给任何流设 `Communications` 类别**【静态】

**已知残洞**：属性与 IID 若在栈上用 `mov` 立即数**内联构造**，会绕过上述字面值。
不能 100% 排除（对编译器不常见），但**不影响本节的实测结论** —— `a1 = 1001` 是直接量到的。

### ③ 编码 —— `VoipEngine.dll`（动态加载）

| 事实 | 证据 |
|---|---|
| 语音输入会话里 **`VoipEngine!VoiceOpus_Create` 被调用 1 次** | 【实测】+1 |
| 同一会话里 **`VoipEngine!VoiceOpusStream_Create` 为 0** | 【实测】 |
| ⇒ **编码走 `VoiceOpus_*` 这一族，不是 `VoiceOpusStream_*`** | 【实测】 |
| `VoipEngine.dll` 的导出里确实有 `VoiceOpus_Create` / `VoiceOpusStream_*` / `SKP_Silk_SDK_*` / `VCodec*` | 【静态】 |
| `VoipEngine.dll` **不导出**任何 `XVE_*` / AEC / AGC / VAD / ASR 符号 —— 它内部那套腾讯 NN 前端（`mcfusion_aec` / `cfn_ns` / `wave_agc` / `NNAEC` / `wave_vad`）与 ASR tap（`XVE_GetAudioDataForAsr`、`mcfusion_aec_16k_asr.xnet`）**按名字调不到**，服务的是通话/字幕 | 【静态】 |

### ④ 上行 —— ilink + Cronet

| 事实 | 证据 |
|---|---|
| 上行线程入口 `ilink_stream.dll+0xa4d20` **每次语音输入会话被进入 1 次** | 【实测】+1 |
| 语音输入**开始的那一刻**（三次独立会话，签名逐条相同）同时新建：`ilink_stream.dll` 线程 ×1 + `mmcronet.dll`（Cronet）线程 ×2 | 【实测】 |
| 配置开关 `clicfg_xwechat_voice_input_ilink` / `_opus` 由 ① 的分发表读取 | 【静态】 |
| ⇒ **上行 = Opus over ilink 到云端**，与抓包到的"Opus / ~1.6 kB 包 / `extshort.weixin.qq.com` + MMTLS"一致 | 【实测 + 推断】 |

**线程起始地址探针的一个坑（记录备查）**：`Weixin.dll+0x637ab0` / `+0x11c2f0` 这两个**新线程入口是通用跳板**
（`GetCurrentThread` + `DuplicateHandle` + `SetLastError` 那套 MSVC 线程代理），
**只能说明"起了个 C++ 线程"，不能说明是哪个子系统**。有辨识力的是**跨模块**的那几个
（`ilink_stream` / `mmcronet`）。另外腾讯用老式 `SetThreadName`（走 `RaiseException(0x406D1388)`），
`GetThreadDescription` **读不到名字**（128 个线程读到 0 个）。【实测】

### ⑤ 云端 ASR 与文本回传 —— **本地不可见**

- 识别在**云端**，本地没有 NN 前端【实测：自研 DSP 与 WebRTC APM 命中全为 0】
- 回传的文本经 XEditor 注入输入框
- 出网且加密（MMTLS），**本地观测不到**；只能由 UI 行为间接反映

### ⑥ 日志这条路：整体关闭

| 通道 | 状态 |
|---|---|
| `%APPDATA%\Tencent\xwechat\log\mm_*.xlog` | **加密**（熵 8.00；2611 万字节里 `78 9c` 出现 361 次 ≈ 随机期望值）【实测】 |
| `OutputDebugString` | `Weixin.dll` **没有导入**【静态】 |
| 内部日志函数 `sub_186948800` | 第一句就是 `if (!*(int8*)(a0+0x270)) return;` —— **对象级日志开关**【静态】 |

---

## 三、关键地址表（微信 4.1.15.13，ImageBase `0x180000000`）

| 项 | RVA / VA |
|---|---|
| 采集初始化 `sub_18694ae80` | RVA `0x694ae80` |
| └ `SetClientProperties` 调用 | RVA `0x694af38`（`call [rax+0x80]`） |
| └ **失败分支** | RVA `0x694af45` |
| └ **成功分支** | RVA `0x694afb4` |
| `AudioClientProperties` 常量（被引用） | VA `0x189a9df20` = `{16,0,3,0}` |
| 同上（死数据） | VA `0x1899d4640` |
| `IAudioClient2` IID | VA `0x189a9f3f8` |
| ADM 函数名字符串 | VA `0x189a9ea78` |
| clicfg 键分发表 `sub_186a704b0` | RVA `0x6a704b0` |
| `clicfg_xwechat_voice_input_ilink` 串 | VA `0x189ac7d28` |
| 线程跳板 `sub_180637ab0` | RVA `0x637ab0` |
| `ilink_stream.dll` 上行线程入口 | RVA `0xa4d20` |
| `VoipEngine!VoiceOpus_Create` | RVA `0x6505e0` |

**代码洞**（打补丁用，都是 `0xCC` 填充）：`Weixin.dll .text` RVA `0x70ae993`(1645B) /
`winmm.dll fothk` RVA `0x1e015`(4075B) / `MMDevAPI.dll fothk` RVA `0x79015`(4075B)。
**可写计数位**：`Weixin.dll .data` RVA `0xb4e3c36`（410 字节全零区）。

---

## 四、明确"不知道"的

1. **为什么同一个 `SetClientProperties` 调用，在我的 PowerShell 探针进程里恒
   `E_INVALIDARG`、在微信进程里却成功** —— 未解释，不圆。
2. **ducking（说话时压低系统音量）的来源** —— 已证 `Weixin.dll` 不给任何流设
   `Communications`，所以**不该来自它的采集流**；大概率是渲染侧某条流或提示音，
   那条链路**没有设靶**。（`XPlayer.bin` 里存在 `cat=3` 与 `cat=3+RAW` 的字面值，
   但**未验证是否被引用**。）
3. **云端协议细节** —— 出网加密，本地看不到。
4. **音频从采集到编码之间的交接** —— 中间的队列/重采样/格式转换没有具体函数级证据。

---

## 五、复现方法

```bash
# 静态
WRE=/home/wangyi/wre-target-kunapath/debug/wre
export WRE_KUNA_BIN=/home/wangyi/wre-wt-r1/.tools/kuna/kuna
V="/mnt/c/Program Files/Tencent/Weixin/4.1.15.13/Weixin.dll"
$WRE xref    "$V" --target 0x189a9df20 --va          # 属性常量的引用（=1）
$WRE xref    "$V" --target 0x1899d4640 --va          # 第二个（=0，死数据）
$WRE decompile "$V" --symbol 0x18694ae80 --show 9000 # 采集初始化

# 运行期（需要交叉编译好的 wre-agent.exe，只读）
python3 /home/wangyi/patchtrace3.py <Weixin 主进程 PID> <等待秒数>
#   布防后按住 Ctrl+Win 说一句出字的话；检测到 ilink 上行线程动过即收尾判定并自动还原
```

**示踪器的三条安全闸**（都是踩过坑才加的）：
① 覆盖长度必须落在**指令边界**上（用 `objdump` 定，超出补 NOP）；
② 转发器 thunk（`jmp [rip+disp32]`）要**整条覆盖并重算 RIP 位移**；
③ 打补丁前**先读活体字节与文件比对**，不符即中止；还原走 `try/finally` 且**无条件执行**。

> ⚠️ 第一版用了固定 5 字节覆盖，把微信搞崩过一次（`ilink_stream+0xa4d20` 开头是
> `push rbx` + `sub rsp,0x20`，4 字节的指令被切在第 3 字节）。minidump 复盘见
> `docs/wechat-voice-pipeline.md` 第八节。
