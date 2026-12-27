# DSH 在桌宠中的使用说明

> 面向想搞清楚「桌宠的AI模式配置到底怎么运作」的读者。本文只描述**当前代码里真实发生的事**，
> 依据 `Assets/Pet/Scripts/Harness/`、`LLM/ChatController.cs`、`LLM/PetConfig.cs`
> 以及按需下载的 DSH runtime（`<persistentDataPath>/dsh-runtime`）的实际配置导出。

---

## 1. 一句话概括

桌宠把 **DeepSeek Harness SDK runtime（简称 DSH）** 当成一个**隐藏的后台智能体进程**来用：
桌宠每轮对话通过 stdio 上的 JSON-RPC 把用户消息（含图片）交给 DSH，DSH 内部的 agent 自己
多步调用工具、记住会话、产出正文与情绪/动作，桌宠再把它的事件翻译成统一的界面表现
（气泡、过程卡片、表情、动作、TTS）。

DSH 不是简单的「又一个大模型 API」——它是**跑在独立进程里的一整套 agent 运行时**。
桌宠只用了它的一个固定入口（`initialize` + `session/*` JSON-RPC），它内部挂了 125 个插件。
默认走内置 `deepseek-official` 适配器；也可以在「AI模式配置」里切到 OpenAI / 豆包 / 千问 / 自定义，
这时桌宠会生成一个 `llm-pi-ai` 的 profile patch，把所选厂商注册成 `starry-<preset>` 路由
（OpenAI 兼容 Chat Completions），agent 工具、技能、记忆等能力保持不变。

---

## 2. 整体架构

```mermaid
flowchart TD
    U[用户：文字 / 图片 / 语音转文字] --> CP[PetChatPanel 对话面板]
    CP --> CC[ChatController 对话状态机]
    CC --> REG{HarnessRegistry<br/>按优先级选AI模式配置}
    REG -->|brain=dsh| DB[DshBackend 默认AI模式配置]
    REG -->|brain=none 或 DSH 故障| LB[LocalBackend 本地直连保底]
    DB --> RT[PetDshRuntime<br/>管理隐藏子进程]
    DB --> RPC[PetDshJsonRpc<br/>stdio NDJSON]
    DB --> BR[PetDshSessionBridge<br/>会话事件→统一事件]
    RT --> EXE[(dsh-runtime.exe<br/>独立进程 / DSH_HOME)]
    RPC <-->|JSON-RPC 2.0<br/>stdin/stdout| EXE
    BR --> CC
    CC --> UI[气泡 + 过程卡片]
    CC --> EM[PetEmotionRouter → VRM 表情/动作]
    CC --> TT[语音播放 + 嘴型 PetLipSyncDriver]
```

关键分层（对应源码）：

| 层 | 类 / 文件 | 职责 |
|---|---|---|
| 统一后端契约 | `IHarnessBackend.cs` | 定义 `Capabilities / Send / Initialize / OnEvent` 与归一化事件 `HarnessEvent` |
| 后端调度 | `HarnessRegistry.cs` | 按 `["dsh","local"]` 选一个，支持故障降级 |
| 对话状态机 | `ChatController.cs` | 组合上下文、收事件、驱动 UI / 表情 / TTS |
| DSH 后端 | `DshBackend/DshBackend.cs` |  supervise 三个子模块、握手、保活、关闭 |
| 进程管理 | `DshBackend/PetDshRuntime.cs` | 找 exe、设环境变量、无窗口启动、优雅退出 |
| 传输 | `DshBackend/PetDshJsonRpc.cs` | stdio NDJSON 帧、后台线程读、主线程派发 |
| 会话桥 | `DshBackend/PetDshSessionBridge.cs` | session 事件 → 文本/思考/工具/情绪/动作 |
| 情绪路由 | `Harness/PetEmotionRouter.cs` | 情绪 → VRM blendshape + Animator trigger |

---

## 3. 启动与握手：DSH 是怎么被拉起来的

`PetConfig.Load()` → `ChatController.Awake()` → `BuildContext()` → `registry.Initialize(ctx, ...)`。
是否启动 DSH 由设置里的「AI模式配置」选择（`config.brain`）决定：

- `brain=dsh`：`BackendOrder = ["dsh","local"]`，DSH 优先，Local 保底。
- `brain=none`：顺序只剩 `["local"]`，**DSH 进程根本不会启动**（`HarnessRegistry.Initialize` 会跳过不在序列里的后端并主动 `Shutdown`）。

### 3.1 进程启动（`PetDshRuntime.Start`）

- 在 `persistentDataPath/dsh-runtime/`（或配置的 `dshRuntimeDir`，兼容旧的 `StreamingAssets/dsh-runtime`）里找 `deepseek-harness-sdk-runtime-win-x64.exe`。
- **运行时不再随安装包分发**：首次启用 DSH（或打开 DSH 配置）时，`PetDshRuntimeInstaller` 从 PyPI 官方包 `deepseek-harness-runtime-bin==0.2.3a3` 下载 win_amd64 wheel（约 85 MB），SHA-256 校验后解压到 `persistentDataPath/dsh-runtime/`；完成后 `ChatController` 自动重建后端切回 DSH。下载/失败状态在「设置 → AI模式配置 → DSH 运行时」中可见，可手动重试；下载期间使用 Local 保底。
- 尚未安装时后端标记不可用并自动降级，同时触发一次下载初始化。
- 以 `--profile sdk` 启动（`CreateNoWindow=true`），工作目录与 `DSH_HOME` 都指向
  `persistentDataPath/dsh-home`（或配置覆盖）。会话记录、附件、缓存都落在这个目录。
- 凭据只走环境变量：`DEEPSEEK_API_KEY` = DeepSeek 专用 Key（`config.dshApiKey`，留空回退主 Key），
  `STARRY_DSH_API_KEY` = 第三方服务商 Key（`dshProviders[provider].apiKey`，留空时给占位值
  `not-required`），`DSH_PERMISSION_MODE` = `danger-full-access`（默认）。日志输出会过滤含
  `sk-`/`api_key` 的行，避免泄密。Key 不会写入任何 patch 或 DSH 配置文件。
- **第三方服务商路由**：选中非 DeepSeek 服务商时，`PetDshRuntime.WriteLlmPatch` 每次启动生成
  `dsh-home/starry-llm.patch.yml`，以 `--patch` 注入 `llm-pi-ai` 的 `providers.starry-<preset>`
  （`apiKeyEnv: STARRY_DSH_API_KEY`、`api: openai-completions`、`baseURL`、`defaultInput: [text, image]`、
  128000 上下文 / 4096 输出）。DeepSeek 保持官方适配器，不需要这份 patch。
- **人格注入靠 profile patch**：`initialize` 没有系统提示词字段，而 runtime 自带的前缀是
  "You are a coding agent…"。桌宠每次启动把 `systemPrompt` + 一段「你是桌宠、两三句、别输出表格/代码」
  的附注写成 `starry-persona.patch.yml`，用 `--patch` 覆盖 runtime 的 `system-prompt.personaPrefix`。
  所以模型才像聊天而不是命令行工具。

### 3.2 initialize 握手（`DshBackend.SendHandshake`）

启动后第一条 JSON-RPC 请求（`id+method`）：

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{
  "cwd":"<DSH_HOME>",
  "provider":"deepseek-official",    // 第三方服务商为 starry-<preset>（如 starry-openai）
  "model":"deepseek-flash",          // DSH 独立模型配置，默认支持看图
  "reasoningEffort":"high",          // 仅 DeepSeek 官方适配器发送：high / off
  "approvalRequests":false
}}
```

- **`provider`**：DeepSeek 用 `deepseek-official`；第三方服务商使用 `starry-openai` /
  `starry-doubao` / `starry-qwen` / `starry-custom`（由 `starry-llm.patch.yml` 在启动时注册）。
  未配置该路由时传其他 provider 会被 runtime 拒绝（`no adapter registered` / `UNKNOWN_MODEL`）。
- **`model`**：DeepSeek 用 `config.dshModel`（默认 `deepseek-flash`）；其他服务商用
  `dshProviders[provider].model`（空则用预设默认模型）。注意 `deepseek-v4-flash` 是**纯文本**模型，
  配它会导致图片轮次被 runtime 以 `[image omitted because this model accepts text only]` 丢掉正文里的图像。
- **`reasoningEffort`** 只在会话创建时设定、之后不可变，所以改「深度思考」开关会触发整条后端重建。
  只有 DeepSeek 官方适配器接受它；第三方 pi-ai 路由不传该字段（模型是否思考由厂商默认值决定，
  传未声明的档位会让 initialize 报 `model ... does not support reasoning effort`）。
- 握手成功后若有 `config.harness.sessionId` 就 `session/resume` 续上旧会话，否则 `SetSession(null)` 生成新 id。
  新 id 通过 `SaveSessionId` 回调写回配置持久化。

### 3.3 通信协议（`PetDshJsonRpc`）

- **帧格式**：一行一个 JSON（NDJSON），JSON-RPC 2.0。`id+method` = 服务端请求，`id` only = 响应，`method` only = 通知。
- **线程模型**：后台线程 `ReadLoop` 只读 stdout 入线程安全队列；Unity 主线程每帧 `Pump()` 派发，
  保证所有回调都在主线程（可直接操作 UI / GameObject）。
- **服务端反向请求**：`approval/request`（工具审批）默认回 `allowed-once`，
  `user-question/ask` 回 `cancelled:true`，其他回空对象——runtime 会阻塞等回复，必须立即应答否则卡死。

---

## 4. 一轮对话是怎么走的

以用户发一句「这是谁？」并附一张图为例（Agent 模式）：

```mermaid
sequenceDiagram
    participant U as 用户
    participant P as PetChatPanel
    participant C as ChatController
    participant B as DshBackend/Bridge
    participant R as DSH runtime 进程
    U->>P: 文字 + 图片
    P->>C: SendWithImage(text, path)
    C->>C: 写入占位 assistant 气泡 / 建过程卡片
    C->>B: Send(text, TurnOptions{AgentLoop, ImagePath})
    B->>B: 图片读字节→base64 + MIME 嗅探
    B->>R: session/prompt {contentBlocks:[text, image]}
    R-->>C: session.event: assistant/message(文字/思考/tool-call)
    R-->>C: session.event: tool/call + tool/result（多步）
    R-->>C: session.status: idle / turn/end
    C->>C: FinishTurn 拼接正文、去 [mood:] 标签
    C->>P: TurnDone → 填气泡 + 过程卡片
    C->>EM: OnMood → VRM 表情 / Animator
    C->>TT: OnSpokenText → TTS + 嘴型
```

- **发送内容块**：`contentBlocks` 是数组。有文字加 `{type:"text"}`，有图片加
  `{type:"image", data:<base64>, mimeType:<嗅探结果>}`（已实测 runtime 会存成附件，
  `deepseek-flash` 通过 `read_image` 工具读它）。两者可只有其一（纯图片轮次也合法）。
- **回执 ≠ 结果**：`session/prompt` 返回的 `messageId` 只是排队回执。一轮真正的结束以
  `session.status=idle` 或 `turn/end` 事件为准；DSH 一次性给整段正文（`TurnDoneEvent`），
  没有增量 delta，桌宠把它整体填进气泡。
- **防卡死**：`ChatController` 有 120 秒静默看门狗，DSH 多步工具循环卡住时会放弃该轮，避免气泡永远「…」。

---

## 5. 用到了 DSH 的哪些能力

这是本文的重点。桌宠对 DSH 能力的取用分两类：**显式调用的接口**（协议层）和**随 runtime 自带、被 agent 实际使用的插件能力**。

### 5.1 显式使用的接口 / 能力

| 能力 | 用法 | 代码位置 |
|---|---|---|
| **Agent 多步循环（AgentTools）** | Agent 模式下把 `agentLoop=true` 传入，DSH 内部可连续多步调用工具直到产出答案；闲聊模式走单步 | `Capabilities` 声明 `AgentTools`；`TurnOptions.AgentLoop` |
| **会话记忆（Memory / LongTermMemory）** | DSH 会话是磁盘上可续的 transcript（`dsh-home/sessions/*.jsonl.zstd`），靠 `session/resume` + 持久化 `sessionId` 实现跨轮、跨启动记忆；「新建对话」会清 sessionId 让记忆归零 | `PetDshSessionBridge.Resume/SetSession`、`ChatController.ResetAgentSession` |
| **图片输入（视觉）** | 本地图片 base64 作为 image content block 发送 | `PetDshSessionBridge.Send`、`ImageAttachment` |
| **深度思考（reasoning）** | 开关注入 `reasoningEffort=high/off`；模型 `reasoning` 块单独画进过程卡片，不进正文气泡 | `DshBackend.SendHandshake`、`EmitTraceFor` |
| **工具链可见性（Tools）** | 每个 `tool/call`、`tool/result`、`llm/retry`、`turn/end` 都翻译成过程卡片条目，用户能看到 agent 在干什么 | `PetDshSessionBridge.EmitTraceFor` |
| **表情 / 动作 Function Calling** | 通过通用 `ToolRegistry` 把 `set_emotion` / `play_motion` 注册给模型（本地直连走 OpenAI `tools`，DSH 走 MCP server），模型调用后驱动 VRM blendshape 和 Animator trigger；兼容旧的 `mcp__starry__set_emotion` 前缀与正文 `[mood:happy\|0.8]` 兜底 | `ToolRegistry` → `ParseToolCall` → `PetEmotionRouter` |
| **语音输出（TTS 能力声明）** | DSH 声明 `TTS` capability；桌宠最终用 `OnSpokenText` 把干净正文交给自己接的火山 TTS 播放 + 嘴型同步（DSH 不直接出声） | `ChatController.HandleHarnessEvent` → `voicePlayer.Speak` |
| **权限 / 审批** | `danger-full-access` 预设 + `approvalRequests` 开关；runtime 发来的审批请求立即自动放行 | `PetDshRuntime.Start`、`DshBackend.HandleServerRequest` |
| **会话事件 / 状态通知** | `session.event`、`session.status`、`session.query.completed` 驱动思考态与过程卡片 | `HandleNotification` |
| **优雅关闭** | 退出时先发 `shutdown` 通知，2.5 秒不退出再强杀，保证不留孤儿进程 | `PetDshRuntime.Shutdown` |

### 5.2 runtime 自带、被 agent 实际用到的插件能力

下面是从随包 runtime 的合并配置（`--dump-config`，profile `sdk`，加载 `dsh-base` + `dsh-sdk-app` 两个 bundle，共约 125 个插件 id）里筛出的**工具/能力插件**。桌宠没有逐个配置它们——它们随 runtime 打包，agent 按 plan 自主调用；桌宠这边得到的回报就是「agent 能联网、能操作文件/进程、能记忆、能排程」，而过程卡片会显示这些调用。

| 类别 | 代表性插件 / 工具 | 意味着桌宠的 agent 能 |
|---|---|---|
| **联网检索** | `dsh-deepseek-llm-api-extensions`、`read_image`、`deepseek_web_search` / `read_url`（DeepSeek 侧能力） | 查实时天气/新闻/价格、读网页、看图 |
| **Shell / 进程** | `dsh-tool-bash`、`dsh-tool-pwsh`、`dsh-tool-jobs`、`dsh-subprocess-local`、`dsh-shell-env` | 跑命令、查系统状态（例如清回收站这类请求） |
| **文件系统** | `dsh-tool-fs`、`dsh-tool-fs-search`、`dsh-client-file-upload`、`dsh-workspace` | 读/搜/生成文件（例如帮用户生成 txt） |
| **计划 / 待办 / 目标** | `dsh-tool-todo`(`todo_write`)、`dsh-tool-goal`、`dsh-goal-round-driver`、`dsh-plan-mode` | 拆解多步任务、跟踪进度 |
| **定时 / 主动** | `dsh-schedule`、`dsh-tool-schedule`、`dsh-jobs-local`、`dsh-time-context` | 设定时任务、按时间主动发消息（主动消息事件协议已归一化为 `ProactiveMessageEvent`） |
| **子代理 / 团队** | `dsh-subagent`、`dsh-agent-team`、`dsh-tool-subagent` | 派生子 agent 协作完成复杂任务 |
| **技能 / MCP** | `dsh-skill`、`dsh-skill-filesystem`、`dsh-upstream-skills`、`dsh-mcp-manager`、`dsh-tool-cordis` | 加载扩展技能、接 MCP 工具 |
| **上下文管理** | `dsh-compaction-basic`、`dsh-compaction-tool-result-pruner`、`dsh-compaction-image-offload`、`dsh-session-checkpoint-policy` | 长会话自动压缩、防止上下文爆炸 |
| **会话 / 存储** | `dsh-session-store`、`dsh-session-persistence-jsonl`、`dsh-session-log-deepseek`、`dsh-storage-json`、`dsh-session-query-sqlite` | 会话落盘、可查询、可续接 |
| **DeepSeek 账号 / 鉴权** | `dsh-deepseek-auth`、`dsh-deepseek-account`、`dsh-credentials-local`、`dsh-agent-default-model` | 用 `DEEPSEEK_API_KEY` 走官方账号体系 |

> 这些插件是 DeepSeek 官方 runtime 的能力清单，桌宠**并没有逐项开关**；能否用、怎么用由 agent 自己决定。
> 桌宠侧的保证是：无论 agent 调了什么，用户都能在过程卡片里看到，且最终正文/表情/动作/TTS 正常呈现。

### 5.3 桌宠「消费」到的归一化事件（`HarnessEvent`）

DSH 把所有细节翻译成统一事件，`ChatController.HandleHarnessEvent` 只认这套，不认识 DSH 专有概念：

- `TextDeltaEvent`（本地直连流式用）/ `TurnDoneEvent`（DSH 整段回复）
- `StatusChangedEvent`（Thinking/Idle/Error）→ 思考态、动画
- `HarnessTraceEvent`（Reasoning/ToolCall/ToolResult/Status/Error）→ 过程卡片
- `MoodEvent`（function calling 工具触发的情绪）→ `OnMood` → `PetEmotionRouter`
- `ActionRequestedEvent`（`play_motion`）→ 动作
- `BackendUnavailableEvent` / `BackendErrorEvent` → 降级与错误提示
- `ProactiveMessageEvent` → 主动消息

---

## 5.4 通用工具注册（Function Calling / MCP）

桌宠现在有一个**后端无关的工具注册框架**，`ToolRegistry` 是唯一元数据源。一个工具只定义一次
（名字、说明、参数 JSON Schema、效果类型），被投影到所有需要的传输层：

```mermaid
flowchart TD
    TR[ToolRegistry<br/>set_emotion / play_motion / 已安装工具] -->|OpenAI tools 数组| LB[LocalBackend<br/>chat/completions function calling]
    TR -->|tools.json| MS[pet_mcp_server.py<br/>stdio MCP server]
    MS -->|--patch 挂载| DS[DSH runtime<br/>mcp__starry__* 工具]
    LB -->|MoodEvent / ActionRequestedEvent| CE[ChatController]
    DS -->|tool/call 事件 → ParseToolCall| CE
    CE --> EM[PetEmotionRouter → 表情 + 动作]
```

**本地直连（LocalBackend）**：`LLMClient` 把注册表工具以标准 OpenAI `tools` 数组放进
`/chat/completions`，模型返回 `tool_calls` 后执行、把结果作为 `tool` 消息回填，多轮循环直到
产出正文（最多 3 轮）。情绪工具发 `MoodEvent`，动作工具发 `ActionRequestedEvent`。
按 provider 门控：任何支持标准 `tool_calls` 的厂商（DeepSeek / OpenAI / 豆包 / 千问 / 多数自定义端点）都能用。

**DSH AI模式配置**：SDK 的 JSON-RPC 是封闭白名单（`tools/*`、`mcp/*` 全部 `-32603 unknown method`），
无法直接注册工具。正规途径是 MCP：`PetDshRuntime` 启动时生成一个 `--patch` 覆盖，
把随包的 `StreamingAssets/pet-tools/pet_mcp_server.py`（纯 stdlib、NDJSON 帧）挂成
`mcp-manager.servers.starry`。实测 DSH 的握手顺序是 `server/discover` → `initialize`
(协议 `2025-11-25`) → `tools/list`，随后模型以 `mcp__starry__set_emotion` 调用工具；
`PetDshSessionBridge.ParseToolCall` 会剥掉 `mcp__<server>__` 前缀再分发。
MCP server 只回执 ack，真正的表情/动作由桌宠侧从 DSH 的 `tool/call` 事件流应用。

**情绪判定**：采用「模型输出即情绪」——主对话模型在回复时按 schema 调用 `set_emotion`
（一次请求），不做二次模型调用。persona 末尾会追加一句工具使用引导（不改用户保存的「性格设定」）。

**管理与降级**：
- 「AI模式配置（DSH / DeepSeek）」弹窗里新增工具管理区：总开关、Python 路径（留空自动检测：
  `py` → PATH `python`）、每个工具的启用/停用。设置保存在 `pet-config.json` 的
  `harness.toolsEnabled` / `harness.pythonPath` 和 `tools.states`。
- 找不到 Python 时 DSH 侧 MCP 工具**不挂载**（静默降级），但本地直连的 function calling 不受影响。
- 内置工具：`set_emotion`、`play_motion`；额外工具可在 `tools.extra` 里以 MCP 风格定义，
  面板会一并列出，调用时作为 `ActionRequestedEvent` 分发。

---

## 6. 降级与保底（"关掉不残废"）

- **DSH 不可用**（exe 缺失、启动失败、握手失败、连续 3 次失败、进程退出）会发 `BackendUnavailableEvent`，
  `HarnessRegistry` 把它禁用并在下一个回合边界切到 `LocalBackend`。
- `LocalBackend` 用同一份 `LLMConfig` 直接打 OpenAI 兼容 `/chat/completions`，永远兜底；
  它也有图片输入（`image_url` data URI），但没有 agent 循环、工具、长期记忆。
- 切换时通过 `HarnessContext.Notify` / 过程卡片提示用户「AI模式配置已切换」，基础对话不中断。

```mermaid
flowchart LR
    A[brain=dsh] --> B{DSH 可用?}
    B -->|是| C[DSH 智能体<br/>agent + 工具 + 记忆 + 视觉]
    B -->|否| D[自动降级]
    E[brain=none] --> D
    D --> F[LocalBackend 本地直连<br/>普通对话 + 图片]
```

---

## 7. 与「大模型 API / 厂商预设」的关系（重要边界）

这是用户最容易误解的地方，务必分清：

- 设置里那组**对话 API**（服务商 / Key / 地址 / 模型）走的是 `LLMConfig`，**只喂给 LocalBackend**。
- **DSH AI模式配置**有自己的一套服务商下拉（DeepSeek / OpenAI / 豆包 / 千问 / 自定义），配置存在
  `dshProvider` + `dshProviders` 里，与对话 API 的 `providers` **完全解耦**——两边的 Key 互不覆盖。
  - `deepseek`：沿用 `dshApiKey` / `dshModel`（留空回退主 Key），走 runtime 内置官方适配器。
  - 其他厂商：选中后启动时生成 `starry-llm.patch.yml`，把所选厂商注册为 `llm-pi-ai` 路由；
    Key 经环境变量 `STARRY_DSH_API_KEY` 传入，`baseURL` / `model` 走该厂商自己的配置。
    因此换服务商后 agent 工具、技能、长期记忆、主动搭话等 DSH 能力都保持可用。
- 特殊点：`reasoningEffort` 仅 DeepSeek 官方适配器支持；第三方模型按厂商默认（不传思考档位）。
  切换服务商会清空 `harness.sessionId`，让下次对话新建 DSH 会话（桌宠自己的聊天记录不受影响）。
- 微信远程聊天（`PetWeChatHost` 的 sidecar）仍固定使用 `dshApiKey` 与 `wechat.model`，不跟随
  DSH 主会话的服务商选择。

---

## 8. 配置项速查

| 配置（`pet-config.json`） | 作用 |
|---|---|
| `brain` = `dsh` / `none` | 是否启用 DSH AI模式配置；`none` 时 DSH 进程不启动 |
| `dshProvider` | DSH 大脑服务商：`deepseek`（官方适配器）/ `openai` / `doubao` / `qwen` / `custom` |
| `dshProviders` | 各服务商独立的 { `apiKey`, `baseUrl`, `model` }，与对话 API 的 `providers` 分开 |
| `dshApiKey` | DeepSeek 官方 Key（留空回退主 Key）；切到其他服务商时保留不动 |
| `dshModel` | DeepSeek 官方模型，默认 `deepseek-flash`（支持看图）；`deepseek-v4-flash` 纯文本会让图片失效 |
| `deepThinking` | 映射 `reasoningEffort=high/off`（仅 DeepSeek 官方；改后重建后端） |
| `interaction.mode` = `agent` / `chat` | 完整 agent 循环 / 单步对话 |
| `harness.permissionMode` | 默认 `danger-full-access` |
| `harness.approvalRequests` | 工具审批开关（默认关） |
| `harness.sessionId` | 上次 DSH 会话 id，用于 `session/resume`（即桌宠的记忆锚点） |
| `harness.dshRuntimeDir` / `dshHomeDir` | runtime 与 DSH_HOME 路径覆盖（空用：下载目录 `persistentDataPath/dsh-runtime` / `persistentDataPath/dsh-home`） |

---

## 9. 已知边界与限制

1. **第三方厂商只走 OpenAI 兼容 Chat Completions**：`llm-pi-ai` 的 `starry-*` 路由固定 `api: openai-completions`；
   Anthropic Messages / Gemini 原生协议、以及需要特殊 SDK 的厂商未接入。自定义地址请填到 `/v1` 一级。
   `deepseek-v4-flash` 等纯文本模型看图仍会被丢弃。
2. **模型必须支持视觉才能看图**：DeepSeek 默认 `deepseek-flash` 可以；第三方路由声明了
   `defaultInput: [text, image]`，模型本身不支持图片时由厂商端点返回错误。
   上下文按 128000 / 输出按 4096 声明，实际更小的模型可能被端点拒绝或提前触发压缩。
3. **DSH 无流式 delta**：整段回复一次性给，`OnAssistantDelta` 对 DSH 是一次性填充，打字机效果来自文本逐段写入而非 SSE。
4. **工具审批默认全放行**：`danger-full-access` 下 agent 可自由跑 shell / 改文件；这是桌宠场景的取舍。
5. **TTS 由桌宠侧负责**：DSH 只声明能力、产出正文；真正发声与嘴型走桌宠自己的语音链路。
6. **runtime 是第三方二进制**：约 150MB、PyInstaller 打包，协议细节以按需下载的 0.2.3a3 版本为准；下载源固定为 PyPI `deepseek-harness-runtime-bin==0.2.3a3` 的 win_amd64 wheel 并做 SHA-256 校验。

---

## 10. DSH 配置面板里的「插件」：来源与禁用影响

DSH 设置页里看到的「插件」有两层，容易混在一起：

1. **bundle（插件包）**：写在各 profile 的 `package.json` 的 `dsh.profile.bundles` 里。桌面客户端的全局 profile 在 `%USERPROFILE%\.dsh\profiles\desktop\package.json`，当前启用 5 个：`@deepseek-ai/dsh-base`、`@deepseek-ai/dsh-web-app`、`@deepseek-ai/dsh-desktop-host`、`@local/process-monitor`、`dsh-speak-up`。桌宠内置 SDK 的 profile 在 `<persistentDataPath>/dsh-home/profiles/sdk/package.json`，只有官方的 `dsh-base` + `dsh-sdk-app` 两个 bundle。
2. **service 条目**：`plugin_manager.list_plugins` 列出的具体服务（桌面 profile 实测 206 条，SDK runtime 约 125 条）。它们大多来自 `dsh-base`，按模块名就能看出作用：`dsh-llm` / `dsh-agent-loop` / `dsh-session-*` / `dsh-tool-*` / `dsh-sandbox-*` / `dsh-permission-*` / `dsh-subagent*` / `dsh-web-*` 等。

**来源**：`dsh-base` / `dsh-web-app` / `dsh-desktop-host` / `dsh-sdk-app` 都是官方 runtime 自带的 bundle，随 DSH 安装，不是用户从插件市场装的；`dsh-speak-up@0.3.5` 是 Yuuyuko-uu 的 npm 插件，之前装在全局 DSH 客户端里；`@local/process-monitor` 是从本地工作区 link 进来的自写插件；`@xmanrui/dsh-im@5.14.1` 则只存在于桌宠的微信 sidecar profile（`dsh-im-home/profiles/web`，由 `Build/prepare_wechat_profile.py` 预装进 `web.zip`）。

**禁用影响**（按层看）：

| 禁用对象 | 影响 |
|---|---|
| `dsh-base` 里的核心服务（LLM / session / agent-loop / tools / sandbox 等） | 聊天、历史、工具调用、沙箱能力依次失效；标了 `management-required` / `unaddressable` 的条目在面板里本身就是只读，不能关 |
| `dsh-tool-*`（bash / pwsh / fs / web / subagent / todo / goal 等） | 模型工具列表里少对应工具，agent 不再能执行那类操作；其他对话能力保留 |
| `dsh-sandbox-*` / `dsh-permission-presets` / `dsh-user-approval` | 命令执行的安全边界被削弱或失效，**不建议关闭** |
| `dsh-web-app` / `dsh-desktop-host` | 桌面客户端的界面与 Web 服务起不来，但桌宠内置的 SDK runtime 不受影响 |
| `dsh-speak-up`（全局 DSH 客户端） | 只影响全局 DSH 客户端自己的主动搭话；**桌宠不受影响**，桌宠的主动搭话已由 `PetSpeakUpAgent` 在自己进程内实现 |
| `@local/process-monitor` | 只少一个进程 CPU / 内存 / 磁盘 / 网络趋势面板 |
| `@xmanrui/dsh-im`（微信 sidecar） | 微信远程聊天失效（扫码绑定、收发、主动推送都没了），桌宠本地对话不受影响 |

**为什么主动搭话和 IM 聊天不在桌宠这一侧的列表里**：这两个能力曾经依赖全局 DSH 客户端的插件，但现在是两条独立通路——主动搭话完全内化在桌宠进程里（掷骰、命中线、安静时段、冷却、生成回复都走桌宠自己的 DSH 会话），不需要任何 DSH 插件；IM 聊天则跑在单独的 sidecar 进程和独立的 `dsh-im-home` profile 里，与桌宠主会话的 SDK profile 隔离。所以桌宠主 DSH 的插件列表里看不到它们，这是预期行为，不是插件丢失。

---

## 11. 关键文件索引

```
Assets/Pet/Scripts/
├── Harness/
│   ├── IHarnessBackend.cs          # 契约 + 归一化事件
│   ├── HarnessRegistry.cs          # 后端选择与降级
│   ├── LocalBackend.cs             # 本地直连保底
│   ├── ImageAttachment.cs          # 图片 base64 + MIME 嗅探
│   ├── PetEmotionRouter.cs         # 情绪→表情/动作
│   └── DshBackend/
│       ├── DshBackend.cs           # 生命周期、握手、保活
│       ├── PetDshRuntime.cs        # 子进程管理 + 运行时路径解析
│       ├── PetDshRuntimeInstaller.cs # 首次启用时下载/校验/解压 runtime
│       ├── PetDshJsonRpc.cs        # stdio JSON-RPC 传输
│       └── PetDshSessionBridge.cs  # 会话事件→统一事件
├── LLM/
│   ├── ChatController.cs           # 对话状态机与事件消费
│   ├── PetConfig.cs                # brain / dshApiKey / dshModel 等配置
│   └── LLMClient.cs                # LocalBackend 的 HTTP 传输
<persistentDataPath>/dsh-runtime/     # 按需下载的 DSH runtime 可执行文件 + installed.json
<persistentDataPath>/dsh-home/        # 会话、附件、缓存、persona patch
```
