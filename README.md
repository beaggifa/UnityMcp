# Unity MCP (`com.beaggifa.unity-mcp`)

纯 Editor 的 Unity MCP（Model Context Protocol）服务器：不需要 Node/relay 等外部桥接进程，直接在 Unity Editor 内监听 `127.0.0.1`，同时支持 **Streamable HTTP** 与旧版 **HTTP+SSE**。可作为 UPM 包（`Packages/com.beaggifa.unity-mcp`）安装，也可直接放到 `Assets/Plugins` 使用，两种方式功能一致。

- 包名 `com.beaggifa.unity-mcp`，版本 `0.1.1`
- 主程序集 `UnityMcp.Editor`（仅 Editor，C# 9 / .NET Standard 2.1，Newtonsoft JSON）；可选 `UnityMcp.Editor.Testing`（存在 `com.unity.test-framework` 时提供 `run_tests` / `get_test_job`）
- 菜单 `Tools/Unity MCP`；依赖 `com.unity.nuget.newtonsoft-json` `3.2.2`

## 安装

两种安装位置任选其一，**同一工程只保留一种**（同时存在会出现同名程序集冲突）：

- **GitHub Release 离线包**：
  - `UnityMcp-<version>-Packages.zip`：解压到工程的 `Packages/`，得到 `Packages/com.beaggifa.unity-mcp/`（UPM 嵌入式）。
  - `UnityMcp-<version>-AssetsPlugins.unitypackage`：在 Unity 中通过 `Assets → Import Package → Custom Package...` 导入，得到 `Assets/Plugins/com.beaggifa.unity-mcp/`（需手动添加下文的 Newtonsoft 依赖）。
- **UPM Git URL**：在 `Packages/manifest.json` 的 `dependencies` 加入
  ```json
  "com.beaggifa.unity-mcp": "https://github.com/beaggifa/UnityMcp.git#v0.1.1"
  ```
  或在 Package Manager 中用「Add package from git URL」填同地址。
- **Add package from disk**：Package Manager → `+` → 选择本包 `package.json`。
- **UPM 嵌入式（`Packages/com.beaggifa.unity-mcp`）**：把整个包目录复制到工程的 `Packages/com.beaggifa.unity-mcp/`（`Tests~` 带 `~` 后缀不会被导入，可保留或删除）；`package.json` 会自动解析 `com.unity.nuget.newtonsoft-json` 依赖。
- **Assets 插件（`Assets/Plugins`）**：把 `Editor/` 目录复制到 `Assets/Plugins/com.beaggifa.unity-mcp/Editor/`（`package.json`、`Tests/`、`Tests~/`、`.github/` 为包元数据与开发测试资源，无需复制）。该方式不经过 Package Manager，需自行在 `Packages/manifest.json` 的 `dependencies` 加入 `"com.unity.nuget.newtonsoft-json": "3.2.2"`；需要 `run_tests` / `get_test_job` 时再加入 `"com.unity.test-framework": "1.1.33"`。

可选依赖（两种安装方式相同）：

| 能力 | 依赖 | 未安装时 |
|---|---|---|
| `run_tests` / `get_test_job` | `com.unity.test-framework` | 不编译 Testing 程序集，工具不注册 |
| `manage_probuilder` | `com.unity.probuilder` | 返回 `tool_unavailable` |
| `execute_code` | Roslyn（`Microsoft.CodeAnalysis.CSharp`） | 返回 `roslyn_unavailable` |
| `manage_asset_gen` 等生成/导入/Blender 工具 | 外部生成服务、`gltfast`、BlenderMCP 等 | 返回 `not_configured` / `gltf_importer_missing` / `blender_unavailable` |

## 使用

1. 打开菜单 **Tools → Unity MCP**。默认 Auto Start 开启，端口 `8765`（占用时依次尝试 `8766`…`8799`）；面板顶部固定显示状态与启停按钮。
2. 面板 6 个页签：**服务器**（启停、端口、Token、自检、运行信息）、**客户端**（7 种客户端配置片段与写入）、**连接**（首次连接批准、会话断开）、**工具**（搜索、分组与单工具启停）、**日志**（搜索、过滤、复制、清空）、**设置**（外部生成服务与界面语言说明）。
3. 界面语言自动跟随 Unity Editor：简体中文显示中文，其余显示英文。
4. 启动后写入 `Temp/unity-mcp.json` 发现文件（`port`、`pid`、`unityVersion`、`runtime`、`packageVersion`、`projectPath`、`startedAtUtc`、`sessions`、`endpoints`），**不包含 token**。

生命周期：

- 手动停止后本次编辑器会话内不再被 Auto Start 拉起；批处理模式（`-batchmode`）不自动启动。
- 脚本编译 / 程序集重载：`beforeAssemblyReload` 快速关停（等待在途请求 ≤ 100ms），记录原端口并在重载后恢复监听与发现文件。
- 编辑器退出：关停并清理发现文件与会话内状态，不保留恢复端口。
- 编译中或停止中：HTTP 端点返回 `503`（`Retry-After: 1`，或 `server_stopping`），在途请求取消并返回 JSON-RPC `-32000`；编译结束后自动恢复。
- 启动/重载时清理 PID 已失效的残留发现文件；接受循环异常退出时状态回退为 Stopped 并记录日志。

## 传输与协议

仅绑定 `127.0.0.1`，HTTP/1.1，自写 `TcpListener` 实现。

| 端点 | 方法 | 说明 |
|---|---|---|
| `/mcp` | `POST` | Streamable HTTP JSON-RPC；`initialize` 响应头返回 `Mcp-Session-Id` |
| `/mcp` | `GET` | 通知 SSE 流；`Accept` 需含 `text/event-stream`，未知会话 404 |
| `/mcp` | `DELETE` | 终止会话，返回 204 |
| `/sse` | `GET` | 旧版 HTTP+SSE：先返回 `endpoint` 事件，指向 `POST /messages?sessionId=...` |
| `/messages` | `POST` | 旧版 SSE 消息注入，协议 `2024-11-05` |

- 协议版本：支持 `2025-11-25`、`2025-06-18`、`2025-03-26`，未知版本回退 `2025-11-25`。JSON-RPC batch 仅 `< 2025-06-18` 允许；通知返回 `202`。
- 支持 `initialize`、`ping`、`tools/*`、`resources/*`、`prompts/*`、`logging/setLevel` 及取消/进度/列表变更通知。
- 工具结果统一信封 `{ success, message, data, code? }`；视觉工具把 PNG 以 `data.images` 返回，分发器抽取为标准 MCP `image` 内容块并从文本与 `structuredContent` 中移除 base64（`structuredContent` 仅 `2025-06-18+` 返回）。

鉴权（可选）：默认不要求 `Authorization`，本机回环即可直接连接。面板「服务器 → 访问 Token」开启「要求 Authorization」后，客户端需携带 `Authorization: Bearer <token>`，也支持路径回退 `/mcp/{token}`、`/sse/{token}`、`/messages/{token}`（两者同时存在时必须都正确）；未开启时请求头会被忽略。token 为 128 位随机值、常量时间比较，保存在 `EditorPrefs`（按项目路径隔离），**不写入日志、发现文件或错误响应**。

## 客户端配置

面板「客户端」页按所选客户端生成配置片段，并可写入项目配置（自动建目录、合并保留其它条目、覆盖前确认）：

| 客户端 | 写入路径 | 顶层键 | 条目差异 |
|---|---|---|---|
| Trae | `.trae/mcp.json` | `mcpServers` | 无 `type` |
| Cursor | `.cursor/mcp.json` | `mcpServers` | 无 `type` |
| WorkBuddy (CodeBuddy) | `.mcp.json` | `mcpServers` | 无 `type` |
| Qoder | `.mcp.json` | `mcpServers` | `type: "http"` |
| Claude Code | `.mcp.json` | `mcpServers` | `type: "http"` |
| VS Code 1.102+ | `.vscode/mcp.json` | `servers` | `type: "http"` |
| 通用 JSON | `.mcp.json` | `mcpServers` | 无 `type` |

未开启 Token 校验时生成的片段（`headers` 可省略）：

```json
{ "mcpServers": { "unity": { "url": "http://127.0.0.1:8765/mcp" } } }
```

开启后自动附加 `"headers": { "Authorization": "Bearer <TOKEN>" }`：

```json
{ "mcpServers": { "unity": { "url": "http://127.0.0.1:8765/mcp", "headers": { "Authorization": "Bearer <TOKEN>" } } } }
```

- 写入时会合并已有配置并保留其它条目，支持带注释与尾随逗号的 JSONC（WorkBuddy / CodeBuddy 文档允许）。WorkBuddy / CodeBuddy 省略 `type`，由 `url` 推断为 HTTP，兼容 WorkBuddy（`http`）与 CodeBuddy IDE（`streamableHttp`）的类型命名差异。
- Trae 需先在「设置 → MCP」开启「项目级 MCP」；Claude Code 与 Qoder 首次使用 `.mcp.json` 里的项目级服务器时需批准。
- Claude Code 项目级 CLI（开启 Token 校验时附加 `--header "Authorization: Bearer <TOKEN>"`）：`claude mcp add --transport http unity --scope project http://127.0.0.1:8765/mcp`。
- WorkBuddy 用户级配置为 `~/.codebuddy/.mcp.json`，CodeBuddy IDE 为 `~/.codebuddy/mcp.json`；Qoder 用户级为 `~/.qoder/settings.json`（Qoder CN IDE 为 `~/.qoder-cn/mcp.json`）；VS Code 新版 Copilot harness 使用工作区根 `.mcp.json`（顶层 `mcpServers`）。
- 仅支持旧版 SSE 的客户端把 URL 改为 `http://127.0.0.1:8765/sse`（开启 Token 校验时保留 `Authorization` 头）。
- `OPTIONS` 一律返回 `405`，不发 CORS 头。

## curl 验证

```bash
curl -i -sS -X POST "http://127.0.0.1:8765/mcp" \
  -H 'Content-Type: application/json' \
  -H 'Accept: application/json, text/event-stream' \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"curl","version":"1.0"}}}'
```

开启 Token 校验后追加 `-H "Authorization: Bearer $TOKEN"`（或改用 `/mcp/$TOKEN` 路径）。后续请求携带响应头中的 `Mcp-Session-Id` 与 `MCP-Protocol-Version: 2025-11-25`；结束会话用 `DELETE /mcp`。

## 安全模型

- 仅监听 `127.0.0.1`，校验 `Host`（`127.0.0.1` / `localhost` 且端口匹配）与同源 `Origin`，不支持远程访问。
- Token 校验可选：默认不要求 `Authorization`，可在面板开启；开启后支持 Bearer 与路径 Token 回退，常量时间比较。
- 请求头上限 16 KiB（`431`）、请求体上限 1 MiB（`413`）；JSON `MaxDepth 64`、`DateParseHandling.None`、`TypeNameHandling.None`。
- 首次连接批准模式（默认关）：开启后新会话需在面板 Accept 才可调用工具。
- 外部生成服务密钥只存本机 `EditorPrefs`，面板掩码显示，工具配置接口只返回是否已设置。

## 工具与分组

共 60 个工具，按分组或单工具启停，共享 `batch_execute`、`execute_custom_tool` 等核心能力：

| 分组 | 工具 |
|---|---|
| `core` | `manage_editor`、`manage_scene`、`manage_gameobject`、`find_gameobjects`、`manage_prefab`、`manage_prefabs`、`manage_components`、`manage_asset`、`refresh_unity`、`manage_script`、`create_script`、`delete_script`、`get_sha`、`find_in_file`、`manage_script_capabilities`、`apply_text_edits`、`script_apply_edits`、`validate_script`、`read_console`、`execute_menu_item`、`manage_tools`、`batch_execute`、`execute_custom_tool`、`debug_request_context`、`set_active_instance`、`unity_list_resources`、`unity_read_resource` |
| `scripting_ext` | `execute_code`、`manage_scriptable_object` |
| `animation` | `manage_animation`、`manage_sprite` |
| `ui` | `manage_ui` |
| `vfx` | `manage_shader`、`manage_material`、`manage_texture`、`manage_vfx` |
| `vision` | `manage_screenshot`、`capture_game_view`、`screenshot_game_view`、`screenshot_scene_view`、`screenshot_camera`、`screenshot_isolated` |
| `profiling` | `manage_profiler` |
| `testing` | `run_tests`、`get_test_job`（需 test-framework） |
| `probuilder` | `manage_probuilder`（需 ProBuilder） |
| `docs` | `unity_docs`、`unity_reflect` |
| `asset_gen` | `manage_asset_gen`、`generate_image`、`generate_audio`、`generate_model`、`import_model_file`、`import_model`、`blender_bridge` |
| `engineering` | `manage_build`、`manage_packages` |
| `render` | `manage_graphics`、`manage_physics`、`manage_camera` |

- MCP `resources/*` 与 `prompts/*` 提供工程信息/状态/场景/脚本/控制台资源及 `create_script`、`fix_console_errors`、`edit_scene`、`run_tests`、`explain_project` 提示模板。
- 视觉截图默认保存到 `Assets/Screenshots` 并返回内联 MCP `image`；`save_path` / `output_folder` 限制在工程 `Assets/` 内、不覆盖已有文件。Scene View 捕获/取景需交互式编辑器（批处理返回 `not_supported`）。
- 资产生成支持异步任务、状态查询/取消与落盘导入；`import_model_file` 支持 `.fbx` / `.obj` / `.glb` / `.gltf`；`import_model` 对接 Sketchfab；`blender_bridge` 通过 TCP `127.0.0.1:9876` 对接 BlenderMCP addon（`status` / `scene_info` / `object_info` / `screenshot` / `run_python` / `import_model`）。
- 工具命名与行为参考官方 Unity AI Assistant MCP 工具以及社区项目 CoplayDev/unity-mcp、IvanMurzak/Unity-MCP；其中 `blender_bridge` 对应 CoplayDev/unity-mcp 的同名工具与 `ahujasid/blender-mcp` 的 BlenderMCP 协议。

## 兼容性与校验

Unity 版本校验矩阵（全新 `Library` 编译 + EditMode 测试，共 86 个 NUnit 测试）：

| Unity 版本 | 运行时 | 编译 | 测试 |
|---|---|---|---|
| 2021.3.45f2c1 | Mono / CLR 4.0 | 0 error / 0 warning | 86 / 86 |
| 2022.3.62f3c1 | Mono / CLR 4.0 | 0 error / 0 warning | 86 / 86 |
| 6000.3.31f1 | Mono / CLR 4.0 | 0 error / 0 warning | 86 / 86 |
| 6000.7.1f1 | Mono / CLR 4.0 | 0 error / 0 warning | 86 / 86 |
| 7000.0.0b2 | CoreCLR / .NET 10 | 0 error / 0 warning | 86 / 86 |

- 每个版本分别以 `Packages/com.beaggifa.unity-mcp`（UPM）与 `Assets/Plugins/com.beaggifa.unity-mcp`（Assets 插件）两种方式安装验证，均为 0 error / 0 warning、86 / 86 通过。
- 版本差异集中在 `Editor/Compat/McpCompat.cs`：CoreCLR 新程序集 API、`EntityId`/`GetInstanceID`、已弃用或移除的 `QualitySettings` / `Camera` / `Physics` / `ShaderUtil` 等通过反射或新 API 访问；不支持的能力返回 `not_supported`。
- 测试工程来自 `Tests~/UnityProject`（复制到临时工程并引用本包）。批处理探针位于 `Tests~/Probes/`：`ReloadRecoveryProbe`（重载恢复）与 `SelfTestProbe`（经 `run_tests` 自跑测试）。

## 开发与测试

- `Editor/`：包本体；`Tests/Editor/`：86 个 EditMode 测试；`Tests~/UnityProject/` 与 `Tests~/Probes/` 为测试工程与探针。
- 本地跑测试时复制 `Tests~/UnityProject` 到包同级临时目录，把 `Packages/manifest.json` 中的引用改为 `file:../../..`（相对 `Packages/` 向上三级），然后运行：
  ```bash
  Unity.exe -batchmode -nographics -projectPath <临时工程> -runTests -testPlatform EditMode \
    -testResults logs/results.xml -logFile logs/test.log
  ```
- 验证 `Assets/Plugins` 方式时，把 `Editor/` 与 `Tests/` 复制到测试工程 `Assets/Plugins/com.beaggifa.unity-mcp/`，并把 `Packages/manifest.json` 改为只保留 `com.unity.nuget.newtonsoft-json` 与 `com.unity.test-framework`（移除包引用与 `testables`），再执行同一测试命令。
- 跨版本复用工程时删除 `Library/LastBuild.buildreport`，避免旧版本构建报告导致报错。
- `.github/workflows/ci.yml` 提供 `static-checks`（JSON/版本一致性/禁用 API/.meta 完整性/发布包预演）。
- 本地生成安装包：`python3 .github/scripts/build_release.py --tag v0.1.1 --out dist`。

## GUI 验证清单

以下面板交互需在 GUI 编辑器中确认：

1. 切换 Editor 语言为中/英文，确认面板所有页签、提示与对话框同步切换且无截断。
2. **服务器**：启动/停止/重启、端口冲突与校验、Token 校验开关与 Token、自检、运行信息；停止后编译脚本确认不会自动拉起；重启编辑器后自动恢复。
3. **客户端**：7 个客户端的片段高度、说明、复制与按路径写入（含合并与覆盖确认）。
4. **连接 / 工具 / 日志 / 设置**：批准与断开、搜索与启停及 `tools/list_changed`、日志过滤/复制/清空、`asset_gen` 配置与连通性自检。
5. 生命周期：调用进行中停止应收到取消错误；编译中客户端应收到 503 + `Retry-After` 并自动恢复；关闭编辑器后发现文件被清理。
6. 分别按 `Packages/com.beaggifa.unity-mcp` 与 `Assets/Plugins/com.beaggifa.unity-mcp` 两种方式安装，确认菜单 `Tools/Unity MCP`、面板与服务器均正常。

## 参考

- Unity AI Assistant MCP：<https://docs.unity3d.com/Packages/com.unity.ai.assistant@2.0/manual/unity-mcp-get-started.html>
- MCP 规范：<https://modelcontextprotocol.io/>
- 社区项目：<https://github.com/CoplayDev/unity-mcp>、<https://github.com/IvanMurzak/Unity-MCP>、<https://github.com/ahujasid/blender-mcp>
