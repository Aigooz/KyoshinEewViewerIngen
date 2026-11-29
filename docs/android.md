# KEVi Android 版

Android 版复用桌面端的 Avalonia 界面与共享业务层，包名为
`net.ingen084.kyoshineewviewer`，版本 `1.1`（versionCode 2），最低支持
Android 6.0（API 23），目标 API 36。

## 交付物

| 文件 | ABI | 大小 | SHA-256 |
| --- | --- | ---: | --- |
| `artifacts/KEVi-1.1-android-arm64.apk` | arm64-v8a | 61,158,422 B | `D2A01E14C18B9E103A7E70EDA7334FF657DC587F345DC4154A43CAC3A5644FA2` |
| `artifacts/KEVi-1.1-android-x64.apk` | x86_64 | 64,109,683 B | `DA9DFA757A1A34EF9211E8ED1F97C7FBB133BBE11BE076C72EC6C5815C4E73B5` |

ARM64 包用于 Android 真机，x64 包只用于模拟器。两包均通过 `apksigner`
v1/v2/v3 签名校验，包名、版本号、minSdk 23、targetSdk 36 与上述信息一致。
当前使用的是 Android 开发签名（`CN=Android Debug`），适合侧载试用，不适合
应用商店发行；正式发布前需使用独立发行密钥重新签名并妥善备份。

## 功能范围

手机端直接复用桌面端的监视逻辑和系列控件，包括强震监测、紧急地震速报、
地震情报、津波情报、雨云雷达、QZSS 灾危通报、地图、系列详情、声音、
通知与设置页。地图增加了放大/缩小、回到默认位置、当前位置保存和图片分享；
主界面提供静音与主音量浮层调节。功能抽屉和设置子页按手机屏宽重排；桌面端的多窗口改为全屏页
或覆盖层。移动端还提供历史地震回放、观测点编辑与 NIED CSV 导入、反馈和诊断日志分享、
版本检查、主题选择及窗口/震度主题编辑器。托盘、桌面自动更新和桌面启动项在 Android 上不运行。
主界面移动端导航收敛为“功能 / 地图 / 设置”三项，声音控制改为地图右侧的浮动按钮，
不再占用底部一级导航位置；顶部仅保留当前页面标题和设置入口。
基础设置页的重启通知开关使用独立固定列，窄屏下不会与说明文字重叠。

后台监测由前台数据同步服务维持，并占用一条持续通知。系统省电策略、厂商
后台限制、通知权限以及 Android 15 及以上的前台服务限制仍可能中断接收；
用户需要在系统设置中允许 KEVi 通知，并建议将应用加入电池优化白名单。
设置会持久化到 Android 应用私有目录。应用内反馈和诊断日志可通过系统分享面板
导出；工作流声音文件使用 Android 系统文件选择器，不依赖桌面窗口。权限请求
在 Activity 重建时会安全结束，后台服务启动失败也会在设置页明确显示。
“停止后台监测”只停止前台服务，应用可见期间共享监测引擎仍会继续接收数据。

## 与桌面端的差异

以下功能保留为桌面专属，Android 端不会伪造桌面窗口：系统托盘、Windows
自动更新、桌面启动项、原生多窗口、桌面串口 QZSS、调试菜单中的交互式地震
模拟器。Android 端已提供对应的全屏系列页、
前台服务通知、重启后恢复提醒、TCP QZSS、主题选择器和共享文件选择器；
窗口/震度主题编辑器也已改为移动端全屏编辑页。桌面 Debug 构建中的台风、落雷
和摇动验证器属于实验性系列，Release APK 不注册这些调试模块；这些模块若需使用，
应在桌面 Debug 构建中完成验证。

## 构建

需要 .NET 10 SDK、Android SDK 平台 36 与 NDK，再分别构建两个 ABI：

```powershell
dotnet build src\KyoshinEewViewer.Android\KyoshinEewViewer.Android.csproj `
  -c Release -f net10.0-android `
  -p:RuntimeIdentifier=android-arm64 -p:AndroidPackageFormat=apk `
  -p:AndroidSdkDirectory='D:\Android\Sdk'

dotnet build src\KyoshinEewViewer.Android\KyoshinEewViewer.Android.csproj `
  -c Release -f net10.0-android `
  -p:RuntimeIdentifier=android-x64 -p:AndroidPackageFormat=apk `
  -p:AndroidSdkDirectory='D:\Android\Sdk'
```

Release 构建启用 Full AOT（`RunAOTCompilation=true`）并关闭
profile-guided AOT（`AndroidEnableProfiledAot=false`），配置位于
`src/KyoshinEewViewer.Android/KyoshinEewViewer.Android.csproj`。签名包输出到
`KEVI-validation/bin/KyoshinEewViewer.Android/Release/net10.0-android/`。

## 安装

Android 真机直接侧载 ARM64 包：

```powershell
D:\Android\Sdk\platform-tools\adb.exe install -r `
  artifacts\KEVi-1.1-android-arm64.apk
```

也可把 APK 复制到手机后打开安装。首次启动需要允许通知，以接收地震、津波
和后台监视通知。

## 已验证

- 两个 APK 均通过 `apksigner` v1/v2/v3 签名校验和 `zipalign` 对齐校验；
  `aapt2` 核对包名、版本、minSdk 23、targetSdk 36 及各自 ABI 正确。
- x64 Release Full AOT 包在 Android 15（API 35）x86_64 模拟器上完成安装与
  冷启动；`am start -W` 返回 `Status: ok`、`LaunchState: COLD`、
  `TotalTime: 6619 ms`，未发现应用自身的 `FATAL EXCEPTION` 或 `ANR`。
- 前台服务状态显示 `isForeground=true`、`startRequested=true` 且启动命令
  成功；工作流声音按钮可打开系统 DocumentsUI 文件选择器；基础设置页的窄屏
  开关布局已通过截图复查。
- 全量共享业务层测试 526 项通过；此前 56 项 Android 相关聚焦测试也通过。
- 模拟器截图保存在 `KEVI-validation/complete3-settings-final.png`、
  `KEVI-validation/complete4-sound-action.png`、
  `KEVI-validation/complete4-sound-picker2.png` 和
  `KEVI-validation/final-settings-fixed-top.png`。

## 已知限制

- ARM64 包已构建并通过包结构及签名检查，但没有 ARM64 真机可做运行时实测；
  真机上的启动时间、音频和厂商后台策略仍需复验。
- 如果系统回收应用进程后重建前台服务，本次版本不会伪称监测引擎已经恢复；
  进程级监测仍需重新启动应用或由系统限制解除后复测。
- 共享桌面系列控件保留其最小显示尺寸，津波等宽表在竖屏下需要横向滑动；
  横屏显示正常。
- 启动时先显示轻量启动页，再异步构建共享业务层与首屏。验证模拟器上最新包的
  `am start -W` 约 6.6 秒，完整手机壳层随后继续加载；真机耗时仍会受到解包、
  AOT 预热和厂商后台策略影响。
- 桌面多窗口、托盘、自更新和桌面启动项由手机页面、通知或前台服务替代，
  不是逐控件照搬的桌面界面。
