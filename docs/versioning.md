# 版本号规范（语义化版本 Semantic Versioning）

本项目所有版本号**必须**遵循语义化版本规范，格式固定为：

```
主版本号（Major）.次版本号（Minor）.修订号（Patch）
```

即 `MAJOR.MINOR.PATCH`，三段均为**纯数字且不允许前导零**，例如 `1.2.10`。
这是硬性规则，已经写死进构建与发布流程；任何不符合该格式的版本号都会导致构建/发布失败。

## 语义

- **主版本号（Major）**：不兼容的重大改动时递增。
- **次版本号（Minor）**：向下兼容的新功能时递增。
- **修订号（Patch）**：向下兼容的问题修复时递增。

## 版本号在哪里定义

| 位置 | 字段 |
| --- | --- |
| Android 显示版本 | `src/KyoshinEewViewer.Android/KyoshinEewViewer.Android.csproj` 的 `ApplicationDisplayVersion` |
| Android versionCode | 同文件的 `ApplicationVersion`，按 `Major*10000 + Minor*100 + Patch` 计算（如 `1.2.10` → `10210`） |
| 桌面端版本 | 由发布标签或 `APP_VERSION` 传入 `common.props` 的 `Version` |
| 本地打包 | `build-packages.ps1 -Version <MAJOR.MINOR.PATCH>` |
| 发布标签 | Git tag，例如 `1.2.10` |

## 强制校验（写死在软件内）

版本规则在以下多个层面被强制，任何一层不符合都会失败：

1. **构建层**：`common.props` 的 `EnforceSemanticVersion` 目标在 `PrepareForBuild` 前校验
   `$(Version)`，Android 项目还会校验 `ApplicationDisplayVersion`。版本号不合规时 `dotnet build/publish` 直接报错终止。
2. **打包脚本层**：`build-packages.ps1` 在开始前用同样的正则校验 `-Version` 参数，不合规直接抛错。
3. **CI/发布层**：`.github/workflows/release.yml` 的 `publish`、`android` 与 `create-release`
   任务都会校验标签/版本，标签不是 `MAJOR.MINOR.PATCH` 时不会产出发布资产。
4. **代码层**：`KyoshinEewViewer.Core.Utils.SemanticVersionPattern` / `Utils.IsSemanticVersion`
   提供了唯一权威的正则，`SemanticVersionTests` 覆盖接受/拒绝用例，并断言当前 Android 显示版本合规。

统一正则：

```
^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$
```
