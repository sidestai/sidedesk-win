# Build & Packaging

> **English edition.** Source of truth: [build.md](../build.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

## Prerequisites

- .NET SDK **10.0** (10.0.100-rc.2 works locally; `net10.0-windows10.0.19041`)
- Windows (WPF + WinForms + WebView2)

## Main Project

```powershell
dotnet build SideDesk.slnx -c Debug                     # 4 source projects (SideDesk + SystemCleaner + PomodoroSidecar + DshSidecar) + 3 test projects
dotnet build src/SideDesk/SideDesk.csproj -c Release    # release build
dotnet build src/SideDesk/SideDesk.csproj -p:ApiRegion=en   # international backend domain
```

- **ApiRegion**: `zh|en` compile switch → `API_REGION_ZH/EN` define constants → backend domain switch (see `Constants.cs`). Defaults to zh.
- After the build, a `[WinRT slimming]` step deletes `Microsoft.Windows.SDK.NET.dll`/`WinRT.Runtime.dll` (a csproj custom Target; expected).
- Version numbers are generated automatically: `1.0.<days since 2025-01-01>.<HHmm>`, computed by the csproj — no manual edits.

## Plugins

```powershell
dotnet build plugins/SystemCleaner/SystemCleaner.csproj -c Debug   # → src/SideDesk/bin/.../plugins/SystemCleaner/
dotnet build plugins/DeskClock/DeskClock.csproj -c Debug           # → _PACK/market-samples/DeskClock/
dotnet build plugins/HelloWorld/HelloWorld.csproj -c Debug         # → _PACK/market-samples/HelloWorld/
```

DeskClock/HelloWorld are not in the slnx (market samples; build individually as needed); DeskPet/HelloWorldHtml/TavernAI have no csproj (pure-static HTML or packaged samples). SystemCleaner lands in the host bin; the rest go to `_PACK` market samples.

## i18n Toolchain

```powershell
powershell -ExecutionPolicy Bypass -File tools/i18n/gen-dicts.ps1    # rebuild dictionaries
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1  # consistency check (must run before committing)
```

## Release (tag-triggered CI packaging, three-environment split)

| Environment | Trigger | Signing | Artifacts |
|---|---|---|---|
| **staging (internal beta)** | `git tag v1.0.626-beta && git push origin v1.0.626-beta` (or manual Actions dispatch) | Unsigned | prerelease Release + artifact (name contains staging) |
| **production** | `git tag v1.0.626 && git push origin v1.0.626` | `VPK_SIGN_PARAMS` (warns and produces an unsigned package if unset) | official Release (automatic changelog) |

Flow: Release build → read the exe FileVersion's first three parts as packVersion → `vpk pack` → artifact (90 days) + GitHub Release (permanent; staging marked Pre-release).

- Environments approval gate (production requires the owner's approval before running): **pending admin** — create `staging`/`production` in Settings→Environments, then uncomment the `environment:` lines in release.yml
- Known boundary: beta packages are **manually installed betas** — the in-app update source is single (Constants.cs points at the production CDN); switching the beta auto-update channel requires app-side work (future issue)
- Production update-source upload (cdn.bigjing.com) needs CDN credentials as a secret, not yet wired: Release artifacts currently must be published to the update source by hand
- Version numbers are generated from the build time by the csproj (`1.0.<days>`); the tag name should match the built artifact's version

### Local manual packaging (debug fallback)

```powershell
dotnet build src/SideDesk/SideDesk.csproj -c Release
$exe = "src\SideDesk\bin\Release\net10.0-windows10.0.19041\SideDesk.exe"
$vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$packVer = "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart)"
vpk pack --packId com.desktxp.sidedesk --packDir src\SideDesk\bin\Release\net10.0-windows10.0.19041 --mainExe SideDesk.exe --shortcuts None --outputDir src\SideDesk\bin\updates --exclude ".*\.pdb$|.*/logs/.*|.*\.xml$" --packVersion $packVer
```

> Note: the WinRT projection files (Microsoft.Windows.SDK.NET.dll / WinRT.Runtime.dll) **must be kept** in the output — WebView2.Wpf genuinely depends on them; deleting them crashes CDP scenarios (see the historical note in the csproj comments).

### Whisper voice model bundling (issue #44, shipped with the package)

The installer bundles whisper-tiny (~132MB, offline local speech recognition; see `docs/decisions/0006-whisper-asr.md`):

- **Automatic in release.yml**: before packing, `tools/whisper-downloader` downloads the model into `packDir/models/` (SDK pulls from the Microsoft Foundry catalog; first CI run ~25s)
- **Local manual packaging**: run first
  ```powershell
  dotnet run --project tools/whisper-downloader -- src\SideDesk\bin\Release\net10.0-windows10.0.19041\models
  ```
  then `vpk pack` as usual (the model directory has no .xml/.pdb, so the existing --exclude does no harm)
- **Running Debug on a dev machine**: same command with the target directory swapped to `src\SideDesk\bin\Debug\net10.0-windows10.0.19041\models`
  (at runtime `ModelCacheDir` is fixed to `{exe directory}/models`; without a model it silently falls back to the system SAPI — functionality is not interrupted)
- Model files **do not go into git**; Velopack delta does not re-upload unchanged model files (updates don't repeat the 132MB)

### SenseVoice voice model bundling (**preferred engine**, ADR-0014, shipped with the package)

> ⚠️ This step is not optional. `VoiceEngineFactory`'s auto tier **picks SenseVoice first**, and only silently falls back to Whisper when the model is missing;
> the Whisper tier has `SupportsPartialResults => false` — **without falling back to it, the entire streaming pipeline (text-as-you-speak,
> mid-sentence revisions, text cleanup) is dead**. The built package looks like it recognizes speech but actually regressed to the old "one blob after you finish talking" behavior.

The installer bundles SenseVoice-Small int8 (`model.int8.onnx` ~228MB + `tokens.txt`; see
`docs/decisions/0014-voice-streaming-typing.md`):

- **Automatic in release.yml**: before packing, `tools/sensevoice-downloader` downloads into `packDir/models/sensevoice/`
- **Local manual packaging**:
  ```powershell
  dotnet run --project tools/sensevoice-downloader -- src\SideDesk\bin\Release\net10.0-windows10.0.19041\models\sensevoice
  ```
  then `vpk pack` as usual
- **Running Debug on a dev machine**: same command, target directory swapped to
  `src\SideDesk\bin\Debug\net10.0-windows10.0.19041\models\sensevoice`
  (the runtime directory is decided by `SenseVoiceRecognizer.ModelDir`: default `{exe directory}/models/sensevoice`,
  overridable via the environment variable `SIDESK_SENSEVOICE_MODEL_DIR` — a dev/test seam, same pattern as Whisper's ADR-0003)
- **Source & extraction**: upstream offers both a single HuggingFace file and a GitHub release archive. **Measured on the target network
  (mainland China), HuggingFace and hf-mirror are both unreachable; only the GitHub release works**, hence the downloader uses tar.bz2;
  extraction uses the built-in bsdtar (present on Windows 10+ and GitHub Actions windows-latest) — **zero NuGet dependencies**.
  Both the archive and the model file are SHA-256 verified (the model hash matches the upstream HF single file — cross-evidence)
- **Idempotent**: if the target directory exists and the model hash matches, it is skipped — reruns don't re-download
- Model files **do not go into git**; Velopack delta does not re-upload unchanged model files
