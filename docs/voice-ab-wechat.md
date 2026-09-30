# 微信 PC 侧语音转写采集手册（A/B 对比用）

- 目的：拿到微信对**同一份音频**的转写文本，与 SideDesk 侧对比（见 `docs/voice-wechat-gap.md`）
- 语料：`tools/voice-ab/corpus/`（由 `tools/voice-ab/make-corpus.ps1` 生成，含 `ground-truth.tsv`）
- 产出：`tools/voice-ab/results/wechat.tsv`（格式见文末）

> SideDesk 侧的采集是全自动的（`VoiceAbHarnessTests`），结果已在
> `tools/voice-ab/results/sidedesk.tsv`。本手册只讲微信那侧——那侧驱动不了，必须人工。

## 为什么必须用虚拟声卡

微信只从**麦克风**取音。要让两边听到**同一份信号**，只能把音频文件的输出直接接到麦克风输入：

```
播放器 → CABLE Input（虚拟扬声器）→ CABLE Output（虚拟麦克风）→ 微信
```

外放 + 对着麦克风放是不行的：音频会过扬声器、房间、麦克风三道，
两侧听到的已经不是同一段信号，算出来的 CER 里混着"音源不同"这个混淆项，结论不可用。

## 步骤

### 1. 装虚拟声卡（一次性）

装 [VB-CABLE](https://vb-audio.com/Cable/)（免费），装完**重启**。

### 2. 让 SideDesk 先退场

SideDesk 装着全局键盘钩子（默认拦截 Ctrl+B）。测微信时**先退出 SideDesk**，
免得两边抢键或互相干扰。测 SideDesk 那侧时再启动它——那侧本来就走量测台，不需要开界面。

### 3. 校准三处设备

| 位置 | 设成 |
|---|---|
| Windows「声音设置 → 输出」 | **CABLE Input** |
| 微信「设置 → 语音与视频 → 麦克风」 | **CABLE Output** |
| 播放器输出 | 默认设备（即 CABLE Input） |

设完可以先用微信的「发送语音消息」试一条，确认能录到、能转文字。

### 4. 逐条采集

对 `corpus/` 里的每个 wav：

1. **先按**住 `Ctrl+Win`（微信的语音输入热键，开始录音）
2. 再播放该 wav（开头会录进一点静音，无害）
3. 放完后再松开 `Ctrl+Win`
4. 从微信的输入框里把识别文本复制出来

> ⚠️ 顺序不能反。先播后按会把句首吞掉；松手太早会截尾。
> 每条之间停顿两秒，避免上一条的尾巴串到下一条。

### 5. 也采一轮「整理文字」

微信识别完会有「整理文字」按钮。把**同一条**的整理结果**另存一份**——
最终报告要分「原始转写」与「整理后」两栏对比 SideDesk 的规则层/LLM 层。

### 6. 落盘

`tools/voice-ab/results/wechat.tsv`，制表符分隔，**第一行表头**：

```
file	text
clip01.wav	<微信识别出的文本>
clip02.wav	<...>
clip03.wav	<...>
```

整理后的另存为 `wechat-polished.tsv`（同格式）。

### 7. 算 CER

```powershell
powershell -ExecutionPolicy Bypass -File tools\voice-ab\cer.ps1 `
    -Hypothesis tools\voice-ab\results\wechat.tsv -Label 微信
```

脚本会把 `raw`（只去标点）与 `norm`（再把数字写法折叠等价）两个 CER 都打出来，
两个都要写进报告——SideDesk 带 ITN，只报 raw 会冤枉它；只报 norm 又会掩盖数字听错。

## 关于「TTS 语料这一轮」的定位

`make-corpus.ps1` 生成的是 **CosyVoice2 合成的干净语音**，SideDesk 侧跑出来
`norm CER = 0.0%`（三条全对，`raw 2.9%` 全部来自「三点→3点」这类 ITN 写法差异）。

**这意味着 TTS 这一轮区分不出两个系统**——输入太干净，云端大模型与本地小模型都会拿满分。
它的价值是**把流程跑通、拿到可复现的基线**，不是"两边真实水平"。

**真正能拉开差距的是真人录音**，那里才有语速、吞音、口音、环境噪声、口水词。
所以报告里两轮分开写，TTS 轮明确标注"不具区分度"。

真人录音放 `corpus/` 即可（同样 16k/16bit/mono WAV，44 字节规范头），
同步更新 `ground-truth.tsv`——**基准文本必须逐字对应所录内容**，否则 CER 无意义。
