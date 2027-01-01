# Changelog

All notable changes to this project will be documented in this file.

## [0.2.0] - 2027-01-01

### Added

- 会话跨程序集重载延续：重载前通过 `SessionState` 暂存 Streamable HTTP 会话元数据（id、协议版本、客户端信息、批准状态等，最多 32 个 / 128 KiB），重载后恢复并保留原端口，旧 `Mcp-Session-Id` 与批准状态继续有效；手动停止与退出清理快照，旧版 SSE 或超过 TTL 的会话不恢复。
- 空闲会话清理：超过 12 小时无活动且无 SSE 订阅者、无在途请求的会话自动移除并触发 `Changed`，扫描最多每分钟一次（`McpSessionManager.SweepExpired`，测试可注入 `Clock`）。
- 端口回退持久化：首选端口被占用而回退时，将实际绑定端口写回项目设置作为新的首选端口。
- stdio 中继 `unity-mcp-relay`（`Relay~/`，.NET 8 自包含单文件，仅 BCL，不随 UPM 包分发）：供仅支持 stdio 的客户端（如 Claude Desktop）接入；支持 `--project` 发现文件跟随、`--port` / `--url` / `--token` / `--retry-seconds` / `--no-cache`，会话头捕获与透传、SSE 通知转发、`503` / 连接失败重试、发后断连不重试、`404` 重新握手并单次重放、取消通知、`initialize` / `tools/list` 离线缓存（`tools/call` 不使用缓存）、stdin EOF 清理会话；31 个 xunit 测试。
- 面板「客户端」新增「Claude Desktop (stdio)」片段（仅复制，不写盘），「设置」新增中继可执行文件路径（`RelayPath`，存 EditorPrefs，留空显示占位符）。
- CI 新增 `relay` job（.NET 8 运行中继测试并校验版本与 `package.json` 一致）与 csproj 版本一致性静态检查；Release workflow 新增 `win-x64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64` 中继构建矩阵，随 Release 发布 `UnityMcp-<version>-relay-<rid>[.exe|.tar.gz]`。

### Changed

- 版本号 `0.1.1 → 0.2.0`；客户端配置片段由 7 种增至 8 种。
- README 补充跨重载会话延续与批准保留、空闲会话 TTL、端口回退固定为首选端口、stdio 中继（产物、参数、Claude Desktop 配置示例、缓存目录）说明。

### Verified

- 95 个 NUnit EditMode 测试；5 个 Unity 版本（2021.3.45f2c1、2022.3.62f3c1、6000.3.31f1、6000.7.1f1、7000.0.0b2）以 `Packages/com.beaggifa.unity-mcp` 验证，2021.3.45f2c1 与 7000.0.0b2 另以 `Assets/Plugins/com.beaggifa.unity-mcp` 验证，编译 0 error / 0 warning，测试 95/95 通过。
- 31 个中继 xunit 测试通过；`win-x64` 自包含单文件裁剪发布成功；真实 Unity 2021.3.45f2c1 管道冒烟通过（脚本编译重载期间 `tools/call` 重试成功且会话保持，Editor 关闭后 `tools/list` 走缓存、`tools/call` 重试后报错，重启 Editor 后旧 session 404 重新握手并重放成功）；`build_release.py` 预演包不含 `Relay~`。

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
