# 评估：把采集从 WinMM 换到 WASAPI（+ 通信类别）

- 日期：2026-09-27
- 背景：`docs/wechat-voice-pipeline.md` v2 —— 微信语音输入靠 **WASAPI + 通信类别**启用系统音频增强
  （AEC/降噪/AGC 的 APO），而 SideDesk 用 WinMM `waveIn`、**不设类别**
- 结论：**放弃。**（原标题下的最初结论是"可行、但要先验一个前提"；2026-09-27 晚那个前提验完了，
  **验不过** —— 见文首 v3 补记与文末「建议」）

> ⚠️ **2026-09-28 重大更正：本文的"放弃"结论作废。**
>
> 本文（v3）据以否掉整条路的核心事实是"`IAudioClient2::SetClientProperties` 在本机恒返回
> `E_INVALIDARG`"。**那个测量本身没错，但结论外推错了** —— 它测的是
> **我那个 PowerShell 探针进程**，不是微信进程。
>
> **运行期直接测量微信进程**（金丝雀计数器打在 `sub_18694ae80` 里
> `SetClientProperties` 调用之后的**成功/失败分支**上，两分支互斥）：
>
> ```
> [12] ADM 设类别常 (函数入口)                   +1   ← 函数被调用了
> [13] ADM SetClientProperties >> 失败分支 <<     +0   ← 没走失败分支
> [14] ADM SetClientProperties >> 成功分支 <<     +1   ← 走了成功分支
> ```
>
> **⇒ 微信进程里这个调用成功了。** 旁证：用户实测微信语音输入会**压低系统音量**
> （ducking）—— 而 ducking 需要显式设 `Communications` 类别
> （已单独实测：开一条普通采集流 **不会** ducking，比值 0.902 / 对照 1.048）。
>
> **⇒ 本文的结论应从"放弃"改回"待重新评估"**：原来的否决理由是错的，
> 而第二节「技术可行性」（NAudio 设不了类别、要自己 P/Invoke、格式要转）仍然有效。
> **在重新跑那个对照实验（这次要用一个非 PowerShell 的宿主进程）之前，
> 不要按"白拿系统 APO"的收益预期动产品代码，但也不要再以本文的"放弃"为由排除它。**
>
> 尚不清楚的是：**为什么同一个调用在我的探针进程里失败、在微信进程里成功** ——
> 这一条没有被解释，如实记着。
>
> ### 追加（同日更晚）：微信请求的其实是**裸采集**，不是 Communications
>
> 把入口的桩改成 `mov [rax], edx` 直接读第二参数，实测 **`a1 = 1001`** ——
> 那是 `sub_18694ae80` 里的哨兵值，对应 `eCategory = Other` + `Options = RAW`。
> ⇒ **微信自己显式要的是"裸采集"**：既不是 Communications 类别，也绕过系统 APO。
>
> **对本文的两点影响：**
> 1. **"放弃"仍然作废** —— 否决理由（"本机设不进去"）是错误外推，这点不变。
> 2. **但"照着微信做"这个动机反转了** —— 微信并没有在吃系统 APO，
>    它在**回避**它。所以"换 WASAPI + 通信类别"若要立项，
>    理由只能是**SideDesk 自己判断系统 APO 对自研链路有增益**，
>    不能再写成"对齐微信的做法"。
>
> 做了一个更直接的版本：**四个采集客户端同时打开同一端点**（同一份声学信号，逐样本可比），
> 各设不同 `AudioClientProperties`。结果第一步就没过：
>
> **`IAudioClient2::SetClientProperties` 在本机返回 `E_INVALIDARG (0x80070057)`** ——
> 全部 **7 个活动端点**（2 采集 + 5 播放）、两种调用顺序、`cbSize` 4~64、类别 0/3/11/14、
> `Options` 0/1、手工缓冲区与 `Marshal.StructureToPtr`，**无一例外**。
>
> 已用同一接口上的四个独立对照排除"我写错了"：`Initialize`→S_OK、`GetBufferSize`→S_OK(96000 帧)、
> `GetMixFormat(NULL)`→E_POINTER、`GetService` 未初始化→`AUDCLNT_E_NOT_INITIALIZED`、
> `GetBufferSizeLimits` 初始化后→`AUDCLNT_E_ALREADY_INITIALIZED` —— 全部语义正确。
> 结构体定义也已对照 MSDN 原文核对（4 字段 16 字节）。
>
> **对本文的影响**：第二节「技术可行性」仍然有效（NAudio 设不了类别、要自己 P/Invoke、格式要转）；
> 但**第三节那个"值得做"的判断作废** —— 连设都设不进去，收益无从谈起。
> 完整证据、以及它对微信意味着什么 —— ~~（微信自己那次调用同样静默失败）~~
> **⚠️ 这句已作废**：见文首「重大更正」，运行期直接测量微信进程，那个调用**成功了**
> （成功分支 +1、失败分支 +0）。它是本文最初那版推测的一部分，留痕不删，但不要采信。
> 完整证据见 `docs/wechat-voice-pipeline.md` 第七节。

> ### v4 补记（2026-09-28，Phase 1/2 落地后）
>
> 本文写于 Phase 1/2 之前。三处已随本轮工作变化，逐条更正：
>
> **1. 第二节表格第 3 行作废：不需要升 TFM。** 实测（读 `project.assets.json` 与包目录）：
> `WasapiCapture` 在 **`NAudio.Wasapi` 2.4.0** —— 是个**独立包**，不是 `NAudio.Core`；
> 资产是 `lib/netstandard2.0/NAudio.Wasapi.dll`，而 `NAudio.Wasapi.dll`
> **已经在构建输出里**（`src/SideDesk/bin/Debug/net10.0-windows10.0.19041/`）。
> 它随 `NAudio` 元包传递引用进来 ⇒ **今天就能用，零新增依赖，不抬最低 OS 版本**。
> （同一个包目录下还有个 `net9.0-windows10.0.26100` 资产，那才是"升 TFM 才拿得到"的那份；
> netstandard2.0 那份一直都在。原文把两者当成了同一个。）
> 顺带记：`WdlResamplingSampleProvider` 确实在 `NAudio.Core.dll`（netstandard2.0），
> 所以第二节第 2 条要的重采样器也是现成的。
>
> **2. 第二节第 2 条（格式转换）基本做完了。** Phase 2 落了 `VoiceFormat`
> （规范格式的唯一引用点）+ `PcmFormatConverter`（`ToCanonical` / `FloatToInt16` /
> `DownmixToMono` / `Resample`，重采样走 `WdlResamplingSampleProvider`）。
> 48k/2ch/float32 → 16k/mono/int16 这条链**已有实现与 9 条测试**，不用再写。
> 当初列为"必须解决的问题"的东西，现在是**资产**。
>
> **3. 第二节第 1 条第 1 行的工作量下降。** `IAudioSource` 这个缝已经开好（ADR-0016），
> 所以"自写最小 WASAPI 采集"不再是接线改造，而是**新增一个 `IAudioSource` 实现**：
> 源内部把端点格式转成规范格式（转换器已就位），管线下游一字不动。
>
> **结论不变**：WASAPI **仍然不做**，但理由只剩原来那两条 ——
> **收益未验证**（需非 PowerShell 宿主重跑四类别对照）+ **动机已反转**
> （微信自选 `Other + RAW`，是在回避系统 APO）。
> "太难 / 要升 TFM / 格式要自己转"这三条**都不再是理由**。

## 一、已确证的事实（本次实测）

| 项 | 结论 | 怎么得到的 |
|---|---|---|
| WASAPI 采集可用 | ✅ NAudio 2.4.0 的 `WasapiCapture` 能打开两个采集端点 | 探针实跑 |
| 端点混音格式 | **48000Hz / 2ch / float32** —— 与当前管线假设的 16k/mono/int16 **都不一样** | 探针实跑 |
| 能否用 NAudio 设类别 | ❌ **`AudioClient.SetClientProperties` 不是公开 API**（`AudioClientProperties`/`AudioStreamCategory` 是公开的，但设不进去） | 反射 + 编译验证 |
| Windows 有哪些类别 | `Other / Communications / Speech / **VoiceTyping** / FarFieldSpeech / UniformSpeech / GameChat / Media …` | 反射枚举 |
| 本机端点是否有增强 | 两个采集端点都注册了效果包 `VocaEffectPack`；`Disable_SysFx = 0`（**未被禁用**） | 注册表 |
| **微信用的是哪个类别** | ❌ **本行的原始读数已被推翻**：~~`eCategory` = 3 = `AudioCategory_Communications`~~ —— 那是只读了**第一实参的类型标签**（`a1 = 1001` 是哨兵值，不是类别）。**运行期直读第二实参**得到的真值是 **`eCategory = Other` + `Options = AUDCLNT_STREAMOPTIONS_RAW`**，即**显式要裸采集、绕过系统 APO**。见文首「追加」段 | 反编译 + 运行期直读实参（哨兵 1001） |

**`VoiceTyping`** 这个类别值得一提：Windows 里字面就有"语音输入"专用的类别，
比 `Communications`（为通话设计）更对症。该试哪个需要实测。

## 二、三个必须解决的问题

### 1. 设类别：NAudio 给不了，得自己 P/Invoke

`IAudioClient2::SetClientProperties` 是设置类别的唯一入口，而 NAudio 把它封在私有里。
三条路：

| 方案 | 代价 | 评价 |
|---|---|---|
| **自写最小 WASAPI 采集**（P/Invoke `IMMDeviceEnumerator`/`IAudioClient`/`IAudioClient2`/`IAudioCaptureClient`） | ~300–400 行 | **推荐**：完全可控，且 WASAPI 自 Vista 就有，**不改动最低 OS 版本** |
| 反射塞 NAudio 的私有字段 | ~20 行 | 不可接受：依赖未公开实现，NAudio 升级即碎 |
| ~~升 TFM 到 `net10.0-windows10.0.26100` 换 NAudio 的 WASAPI 资产~~ | ~~小~~ | ❌ **作废（2026-09-28 实测更正）** —— 见下方 v4 补记第 1 条：**根本不需要升 TFM** |

### 2. 格式转换（48k/2ch/float32 → 16k/mono/int16）

现有整条管线（分段器、滑动窗口、SenseVoice）都**硬假设 16k/16bit/mono**。两处改动：

- **重采样**：48k→16k。NAudio 有 `WdlResamplingSampleProvider`（WDL 重采样，质量可用），
  或自写多相滤波。质量直接影响识别，**必须实测对比**，不能假定"重采样无损"。
- **降混 + 格式转换**：立体声→单声道（还是只取一路？取决于设备的实际声道布局），
  float32→int16（要定标定与限幅）。

另一条更省事的路：`AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM` —— 让 Windows 直接给 16k/mono，
自己不做重采样。**但这是否与"通信类别 + APO"兼容没有验证**，而且它自己也要过一次重采样。

### 3. 回退与并存

采集是**人命关天**的路径（换坏了整个语音功能就废了）。必须：
- 与现有 WinMM 路径**并存**，设置项切换，默认保持 WinMM 直到 A/B 证明更好
- WASAPI 失败（设备被独占、蓝牙免提切换、格式不支持）时**自动回落 WinMM**

## 三、工作量与风险

**工作量估计**：新增采集实现 ~300–400 行 + 重采样/降混接线 ~80 行 + 设置项与回退 ~60 行
+ 单测（格式转换、重采样、回退）~150 行。**约 600–700 行，1–2 天**量级。

**风险**：

| 风险 | 说明 | 缓解 |
|---|---|---|
| **效果可能压根不作用于采集** | 注册表里注册的是"端点效果"，而 AEC/降噪/AGC 通常属于"模式效果"（按流类别生效）。**本机到底哪类、是否生效，没验** | **先验（见下）** |
| 重采样与降混损伤识别 | 多一道处理就多一次失真机会 | A/B 量 CER，不达标就不用 |
| 设备的"独占模式"或蓝牙免提切换 | WASAPI 共享模式在设备被独占时打不开 | 自动回落 WinMM |
| 采集延迟变化 | WASAPI 事件驱动通常延迟更低，但缓冲设置不同 | 与 ADR-0014 的节拍常量一起复测 |

## 四、收益预期（**未经实测，别当成承诺**）

**如果**系统增强确实作用于采集流，收益是：

- **白拿一套成熟的 AEC + 降噪 + AGC** —— 比 ADR-0015 自研的谱减降噪质量大概率更好、维护成本为零
- 直接对得上微信的那条通路（这就是它的做法）

**但**：`docs/decisions/0015-voice-frontend.md` 的实测已经表明，在**干净录音**上任何前处理都是中性的
（三组配置 CER 逐字相同）。所以**收益只有在带噪/低电平素材上才看得出来** ——
而那类素材目前没有。

## 五、建议：**别做**（该实验已跑，一票否决）

原文在这里提议"先花半天做一个值不值得做的实验"。**2026-09-27 晚跑了，结果是一票否决。**

实验做法（比原提议更直接）：**四个采集客户端同时打开同一端点**，各设不同
`AudioClientProperties`（`Other` / `Communications` / `Communications+RAW` / `VoiceTyping`）。
同时打开是关键 —— 四个客户端看到的是**同一份声学信号**，逐样本可比；
分四次录则声学条件不同，比了也不算数。

**第一步就卡死了**：`IAudioClient2::SetClientProperties` 在本机**恒返回 `E_INVALIDARG`**。
属性根本没设进去，后面那句"四份录音逐样本比对"自然无从谈起。

```
---- CAPTURE: 2 active endpoint(s) ----
  [0] {0.0.1.00000000}.{9d4a8235-...}  SetClientProperties(Comm)=0x80070057  (Comm+RAW)=0x80070057
  [1] {0.0.1.00000000}.{c83566ac-...}  SetClientProperties(Comm)=0x80070057  (Comm+RAW)=0x80070057
---- RENDER: 5 active endpoint(s) ----
  [0..4]                               SetClientProperties(Comm)=0x80070057  (Comm+RAW)=0x80070057
```

排除"探针写错"的四个对照（同一接口、同一次运行）：

| 对照 | 期望 | 实测 |
|---|---|---|
| `Initialize` | S_OK | `0x00000000` ✓ |
| `GetBufferSize` | S_OK + 合理帧数 | `0x00000000`，96000 帧 ✓ |
| `GetMixFormat(NULL)` | E_POINTER | `0x80004003` ✓ |
| `GetService`（未初始化） | `AUDCLNT_E_NOT_INITIALIZED` | `0x88890001` ✓ |
| `GetBufferSizeLimits`（已初始化） | `AUDCLNT_E_ALREADY_INITIALIZED` | `0x88890002` ✓ |

**结论：这条路的收益为零，不该做。** 回到 ADR-0015 的自研路线，
或者**换一台机器**重跑本页的探针（脚本 `%TEMP%\wasapi4cat.ps1` / `allep.ps1`）再判断 ——
本机是 Windows 11 24H2 (26100.9457)，不能推广到别的机器/驱动组合。

## 附：本次用到的探针结论对应的命令

```powershell
# 端点是否有增强、是否被禁用（Disable_SysFx 首字节 0 = 未禁用）
Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture' | ForEach-Object {
  $p = Get-ItemProperty -Path ($_.PSPath + '\Properties') -ErrorAction SilentlyContinue
  $fx = Get-ItemProperty -Path ($_.PSPath + '\FxProperties') -ErrorAction SilentlyContinue
  if ($p) { Write-Host $p.'{a45c254e-df1c-4efd-8020-67d146a850e0},2'; $fx }
}
```
