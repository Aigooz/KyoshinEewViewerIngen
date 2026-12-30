# 打包与分发目录说明

`dist/` 存放可直接安装/分发的成品（已加入 `.gitignore`，不进版本库）：

> 版本号规范：所有版本必须为语义化版本 `MAJOR.MINOR.PATCH`（如 `1.2.10`），并已写死进构建与发布流程，详见 `docs/versioning.md`。

| 平台 | 文件 | 说明 |
| --- | --- | --- |
| Windows | `dist/windows/KyoshinEewViewer.exe` | x64，自包含单文件，免安装，双击即用（当前 1.2.8） |
| Android 真机 | `dist/android/KEVi-1.2.8-android-arm64.apk` | arm64-v8a |
| Android 模拟器 | `dist/android/KEVi-1.2.8-android-x64.apk` | x86_64 |

## 源码位置

- Windows 桌面端：`src/KyoshinEewViewer.Desktop`（入口，Windows TFM）
- Android 端：`src/KyoshinEewViewer.Android`（Avalonia Android 壳层）
- 共享 UI / 业务逻辑：`src/KyoshinEewViewer`、`src/KyoshinEewViewer.Core`、`src/KyoshinEewViewer.Map` 等

改完源码后重新打包即可，命令见下。

## 修改后如何重新打包

一键全打（Windows + 两个安卓 APK）：

```powershell
pwsh -File .\build-packages.ps1
```

只打某个平台：

```powershell
pwsh -File .\build-packages.ps1 -Target windows
pwsh -File .\build-packages.ps1 -Target android
```

改版本号、并同时刷新仓库根的正式 exe：

```powershell
pwsh -File .\build-packages.ps1 -Version 1.2.8 -UpdateRoot
```

脚本使用共享 Android SDK `D:\Android\Sdk`，产物覆盖 `dist\windows` 与 `dist\android`。

## 安装 / 注意

- 本地构建的 APK 是 **debug 签名**：可 `adb install -r` 或侧载到“允许未知来源”的设备测试；无法直接覆盖已安装的**正式发行签名**版本（签名不同），需先卸载旧版。
- 需要与 GitHub Release 一致的**正式签名** APK 时，要配置 `.github/workflows/release.yml` 里 android 任务用到的四个签名密钥，并按其中的 `dotnet publish` 参数加上 `AndroidKeyStore` 等参数。
- Windows 版为便携单文件 exe，首次运行可能出现 SmartScreen 提示，选“仍要运行”即可。
- 重新打包会在 `KEVI-validation\bin`、`KEVI-validation\obj` 生成编译中间产物（已在 `.gitignore` 忽略），可随时清理。
