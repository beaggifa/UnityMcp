# Changelog

All notable changes to this project will be documented in this file.

## [0.1.1] - 2027-01-01

首个基线版本。

### Added

- 纯 Editor 的 Unity MCP 服务器 UPM 包 `com.beaggifa.unity-mcp`（`UnityMcp.Editor`，C# 9 / .NET Standard 2.1），支持 `Packages/com.beaggifa.unity-mcp` 与 `Assets/Plugins` 两种安装位置，仅监听 `127.0.0.1`，支持 Streamable HTTP（`/mcp`）与旧版 HTTP+SSE（`/sse`、`/messages`），协议 `2025-11-25` / `2025-06-18` / `2025-03-26` / `2024-11-05`。
- 安全校验：可选 Token 鉴权（默认不要求 `Authorization`，可在面板开启；开启后支持 Bearer 与路径 Token 回退、401 响应）、常量时间比较、`Host`/`Origin` 校验、请求大小与 JSON 解析限制、首次连接批准模式、发现文件不含 token。
- 60 个工具（`core`、`scripting_ext`、`animation`、`ui`、`vfx`、`vision`、`profiling`、`testing`、`probuilder`、`docs`、`asset_gen`、`engineering`、`render`），支持分组/单工具启停、批量与自定义工具、MCP resources/prompts；含视觉截图与 MCP `image` 内容块、Sprite/组件/Prefab、资产生成与导入、Sketchfab 与 BlenderMCP 桥接。
- 面板 6 页签（服务器 / 客户端 / 连接 / 工具 / 日志 / 设置）：启停与运行信息、Token 与自检、7 种客户端配置生成与项目写入（合并、覆盖确认）、连接管理、工具搜索与分组启停、日志过滤，以及跟随 Unity Editor 的中英文界面切换。
- 生命周期处理：手动停止在会话内保持、程序集重载后恢复端口与发现文件、编辑器退出清理状态、编译中/停止中返回 503 并取消在途请求、清理失效发现文件。
- 发布自动化：推送 `v*` 标签自动创建 GitHub Release，生成 `UnityMcp-<version>-Packages.zip`（解压到 `Packages/com.beaggifa.unity-mcp`）与 `UnityMcp-<version>-AssetsPlugins.unitypackage`（导入到 `Assets/Plugins/com.beaggifa.unity-mcp`）两种安装包。
- 兼容 Unity 2021.3–7（CoreCLR），版本适配集中在 `Editor/Compat/McpCompat.cs`。

### Verified

- 86 个 NUnit EditMode 测试；5 个 Unity 版本（2021.3.45f2c1、2022.3.62f3c1、6000.3.31f1、6000.7.1f1、7000.0.0b2）分别以 `Packages/com.beaggifa.unity-mcp` 与 `Assets/Plugins/com.beaggifa.unity-mcp` 两种安装方式验证，编译 0 error / 0 warning，测试 86/86 通过。
- Release 两个安装包（`UnityMcp-0.1.1-AssetsPlugins.unitypackage` 导入与 `UnityMcp-0.1.1-Packages.zip` 解压到 `Packages/`）在 2021.3.45f2c1 与 7000.0.0b2 上验证，86/86 通过、0 error / 0 warning。
