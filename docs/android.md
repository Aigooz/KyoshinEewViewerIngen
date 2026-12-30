# KEVi Android 版

Android 版复用桌面端的 Avalonia 界面和共享业务层，包名为
`net.ingen084.kyoshineewviewer`。当前版本为 `1.2.9`（versionCode 10209），
最低支持 Android 6.0（API 23），目标 API 36。

## 功能范围

手机端复用桌面端的监测逻辑和系列控件，包括强震监测、紧急地震速报、
地震情报、津波情报、雨云雷达、QZSS 灾危通报、地图、系列详情、声音、
通知与设置。移动壳层额外提供：

- “功能 / 地图 / 设置”三项 Material 3 底部导航（图标胶囊激活态、始终显示文字、
  48dp 触达），声音控制不占用一级导航。
- 全屏手机设置页，覆盖外观、功能、通知、声音、地图、强震监测和高级设置。
- 地图缩放、复位、当前位置保存和图片分享。
- 历史地震回放、观测点编辑、NIED CSV 导入、反馈和诊断日志分享。
- 主题选择、窗口主题和震度主题编辑。
- 全新的 EEW 顶部警报条，显示“第 N 报”或“第 N 报 / 最终报”、警报类型、
  震源和最大震度；点击可直接进入强震监测。
- 地震情报页使用移动端专用单列布局；历史地震整行可点击，震度数据库筛选
  以独立页面展示，各地震度情报按单列树形列表呈现。
- 津波情报页同样使用移动端专用单列布局（报告概要 + 分级区域列表），
  不再以内嵌桌面控件的方式展示。
- “功能”作为壳层内的页面呈现，保留顶部标题栏与底部
  “功能 / 地图 / 设置”导航，不再以全屏遮罩覆盖整个界面。
- Android 返回键按筛选页、各地震度页、地震详情的层级依次返回；地震详情
  打开时隐藏地图和地图浮层，避免桌面面板叠加造成错位。

后台监测由前台数据同步服务维持，并显示一条持续通知。系统省电策略、
厂商后台限制、通知权限以及 Android 15 及以上的前台服务限制仍可能中断接收。
用户应允许 KEVi 通知，并建议将应用加入电池优化白名单。

## GitHub 更新

应用从以下公开仓库的 GitHub Releases 检查 Android 更新：

`https://github.com/Aigooz/KyoshinEewViewerIngen/releases`

Release 工作流会为每个标签生成两个 APK：

- `KEVi-<tag>-android-arm64.apk`：Android 真机。
- `KEVi-<tag>-android-x64.apk`：x86_64 模拟器。

应用根据设备首选 ABI 选择对应文件。启动、回到前台以及前台服务运行期间会
触发自动检查；同一进程最多每小时检查一次。发现新版本后会发送应用更新通知，
点击通知直接打开版本页。

更新下载使用 GitHub Release Asset API，并在 GitHub 提供 SHA-256 digest 时启用
官方网页下载与镜像备用源：

- `HttpClient.Timeout` 设为 `Timeout.InfiniteTimeSpan`，不设置应用层下载总时长。
- 内置 GitHub 加速镜像 `gh-proxy.com`、`ghproxy.net`、`gh.nxnow.top`、
  `gh.monlor.com`、`ghfast.top`，用于网络受限地区加速下载。清华 TUNA 等高校
  镜像只镜像白名单仓库、实测不覆盖本仓库，因此未接入。
- 下载前并行探测各源 1 KB Range（单源超时 12 秒），按实测响应速度优先选用最快的
  可用源；探测失败不会永久淘汰源。官方 JSON API 明确返回 4xx 时才跳过该源；
  镜像仅在有 SHA-256 digest 时启用。
- 首轮使用标准完整 `GET`，要求 HTTP 200、资产字节总数匹配且无
  `Content-Encoding`；断线后才用 `Range: bytes=N-` 从实际落盘长度续传，
  并要求 HTTP 206、`Content-Range` 起点和总长完全匹配。
- 使用单连接顺序写入；连接 30 秒没有读取进展时从最后成功字节重连。瞬时网络错误
  持续重试，单次退避上限 2.5 秒；不设置总失败次数上限或下载熔断。
- 每轮结束后都以文件实际长度重新确定续传位置，避免显示进度与落盘字节错位。
- 下载完成后立即持久化待安装 APK，即使应用进程被系统回收，也能在版本页
  重新打开系统安装器。
- GitHub 提供 SHA-256 digest 时会先校验 APK，再交给 Android 安装器。
- 下载完成后由系统安装器显示最终安装确认，应用不会静默安装。

内置更新使用不带令牌的 GitHub API。仓库和对应 Release 必须公开；私有仓库
对匿名请求返回 404，应用无法检查或下载更新。不要把 GitHub Personal Access
Token 写入 APK，运行时随包分发的令牌无法保密。

## 发布签名

Release 工作流要求以下四个 GitHub Actions Secrets 全部存在：

- `ANDROID_KEYSTORE_BASE64`
- `ANDROID_KEYSTORE_PASSWORD`
- `ANDROID_KEY_ALIAS`
- `ANDROID_KEY_PASSWORD`

四个值任一缺失时工作流直接失败，不会回退到调试签名。后续 APK 必须继续使用
同一个发行密钥，Android 才允许覆盖安装并保留应用数据。早期 `1.2.1` Release
曾使用调试签名，切换到固定发行签名时需要卸载旧版并安装一次新 APK。

标签必须匹配语义化版本 `MAJOR.MINOR.PATCH`，例如 `1.2.10`（规范与强制校验见 `docs/versioning.md`）。工作流使用标签解析
`versionName`，并按 `MAJOR * 10000 + MINOR * 100 + PATCH` 生成确定性的
`versionCode`（`1.2.8` 对应 `10208`），然后将 `draft: false` 的 Release
连同桌面端和 Android APK 一起发布。构建前后都会校验包名、版本号、ABI
以及 APK Signature Scheme v2/v3；调试签名会被拒绝。

## 构建

需要 .NET 10 SDK、Android SDK 平台 36 与 NDK。分别发布两个 ABI：

```powershell
dotnet publish src\KyoshinEewViewer.Android\KyoshinEewViewer.Android.csproj `
  -c Release -f net10.0-android `
  -r android-arm64 -p:AndroidPackageFormat=apk `
  -o out\android-arm64

dotnet publish src\KyoshinEewViewer.Android\KyoshinEewViewer.Android.csproj `
  -c Release -f net10.0-android `
  -r android-x64 -p:AndroidPackageFormat=apk `
  -o out\android-x64
```

Release 构建启用 Full AOT（`RunAOTCompilation=true`）并关闭 profile-guided
AOT（`AndroidEnableProfiledAot=false`），配置位于
`src/KyoshinEewViewer.Android/KyoshinEewViewer.Android.csproj`。

## 安装与更新

首次安装可直接侧载 APK：

```powershell
adb install -r out\android-arm64\*-Signed.apk
```

后续版本可在“设置 > 版本信息”中检查、下载并打开 Android 安装器，无需每次
重新寻找安装包。首次使用应用内安装时，Android 可能要求允许 KEVi 安装未知
应用；该权限只能由用户在系统设置中确认。

旧版 `1.2.4`/`1.2.5` 更新器在本机网络下可能停在 `0 KB`，或下载完成后因
分段字节错位而校验失败。升级到 `1.2.6` 需要手动安装一次；从 `1.2.6` 开始，
后续版本可使用完整 GET、断点续传、SHA-256 校验和系统安装器完成应用内更新。
下载源固定为 GitHub Releases，不使用下载熔断。

## 已验证

- 当前 1.2.8 x64 构建在 Android 15（API 35）x86_64 模拟器上完成构建和运行复查。
- 地震情报历史列表、震度数据库筛选页、各地の震度树形列表和 Android
  分层返回行为已在 1080 x 2340 竖屏模拟器中验证；页面与底部导航没有重叠。
- “功能”页与津波情报移动端页面已在 1080 x 2340 竖屏模拟器验证：
  功能页保留顶部标题栏和底部导航，津波页不再渲染桌面窗口，返回键可回到地图。
- 实时 EEW 顶部警报条已在模拟器中验证 `第03報` 到 `第04報・最終` 的更新，
  同时保留地震波传播图和最大震度显示。
- 手机设置首页、功能设置、通知、声音、地图和高级设置按 1080 x 2340
  竖屏宽度检查；设置页采用可滚动分组卡和统一的开关行。
- “关于此应用”和“许可证”使用手机宽度阅读布局，长句自动换行且无右侧裁切。
- 底部一级导航仅包含“功能 / 地图 / 设置”，系统手势安全区和页面标题不重叠。
- 全量共享业务层测试 526 项通过。
- 更新检查、ABI 资产选择、源探测、完整 GET、断线续传、SHA-256 校验和系统
  安装器入口已完成代码路径审查；从 `1.2.5` GitHub 资产真实下载的 64,696,770
  字节 APK 已通过 SHA-256 校验，系统安装器已成功打开。

本地截图和构建产物保存在 `KEVI-validation/`；该目录已整体加入 `.gitignore`，
不会推送到 GitHub。

## 已知限制

- 更新检查不携带访问令牌。发布仓库和对应 Release 必须保持公开，否则匿名 GitHub
  API 请求会返回 404。
- 必须在 GitHub Actions 中配置固定发行签名。早期调试签名 APK 不能与发行签名
  APK 直接覆盖安装，首次切换需要卸载重装。
- ARM64 包可以构建，但当前没有 ARM64 真机可做运行时实测；启动时间、音频和
  厂商后台策略仍需真机复验。
- 共享桌面系列控件保留其最小显示尺寸。高级设置中的桌面控件允许横向滚动，
  后续新增控件仍应逐个做窄屏复查。
- 如果系统回收应用进程后重建前台服务，本次版本不会伪称监测引擎已经恢复；
  进程级监测仍需重新启动应用或由系统限制解除后复测。
