# Starry Desk Pet — 技能 / DSH 插件管理 + 运行内存优化 技术方案

> 状态：**待 review（本文只做调研与设计，尚未改动代码）**  
> 日期：2026-12-26  
> 工程：`E:/projects/Starry Desk Pet`（Unity 2022.3.62f3c1，当前 HEAD `a8d15af`）  
> 适用对象：桌宠本体（`Assets/Pet/Scripts/`）+ 内置 DSH SDK runtime（0.2.3a3，`persistentDataPath/dsh-runtime`）

---

## 0. 结论速览

| 议题 | 结论 |
|---|---|
| 内存为什么高 | 空闲态 ≈ **421 MB**（桌宠 225 MB + 微信 sidecar 196 MB）；发过一轮对话后主 DSH runtime 起来再 **+约 195 MB**，且不再退出。最大头是两个独立的 DSH 进程，其次是桌宠进程里的 Unity / 动画 bundle / VRM 贴图。 |
| 内存怎么降 | ① **主 DSH 空闲自动退出**（省 ~195 MB 常驻，首聊再懒拉起）；② **微信 sidecar 按需启动**（未绑定时不拉起，省 ~200 MB；已绑定用户保留常驻）；③ 动画 bundle 取完 clip 后释放、LRU 淘汰；④ VRM 贴图降采样分支丢弃 CPU 副本、上限 2048→1024；⑤ 托盘隐藏/全屏隐藏时回收未用资源并裁剪工作集；⑥ 先加 `-memdiag` 让收益可测量。 |
| 技能（通用） | **完全兼容 DSH 的 `SKILL.md` 规范**，本地目录（默认 `persistentDataPath/skills`，可改）。新增 `PetSkillStore` 统一扫描/增删/导入/启停/注入；主菜单加第三个按钮「技能」开面板；对话输入框 `/` 弹技能候选；DSH 侧通过 `--patch` 把技能目录挂进 `skill-filesystem`，通用/DSH 两种大脑都可用；新增 `save_skill` 工具让对话创建的技能落盘到同一目录。 |
| DSH 插件管理 | **可行，但要分两期**。Phase 1（不依赖外部工具）：在 `PetDshConfigEditor` 里加「插件管理」入口，列出 `profiles/sdk` 的 bundle 与插件行，写 `cordis.patch.yml` 做启停（重启运行时生效）。Phase 2（装/卸 npm 插件）：`dsh plugin --profile sdk add/remove` 实测**依赖系统 pnpm**，本机没有 pnpm 会直接失败 → 需要「检测 pnpm / 一键下载便携 pnpm」的前置能力，建议作为可选项二期再做。 |

---

## 1. 现状调研

### 1.1 内存实测（2026-12-26 21:05，用户正在运行的实例）

| 进程 | PID | 工作集 (WS) | 私有提交 | 身份 |
|---|---:|---:|---:|---|
| `StarryDeskPet.exe` | 12332 | **225.2 MB** | 743.4 MB | 桌宠（Unity） |
| `deepseek-harness-sdk-runtime-win-x64.exe` | 20404 | **195.7 MB** | 316.9 MB | 桌宠子进程，命令行 `--profile web --patch dsh-im-home/...` = **微信 sidecar** |
| 4 × `node.exe` | — | 41.9~56.5 MB | — | 属于 WorkBuddy 自身，与桌宠无关 |

日志佐证（`persistentDataPath/Player.log`）：

- `[DshBackend] lazy mode: runtime deferred until first chat turn (~190 MB saved while idle)` → **主 DSH runtime 未启动**（懒启动生效）。
- `[WeChat] sidecar started pid=20404` → 这 196 MB 是**微信 sidecar**，不是主 DSH。
- `[Perf] memory snapshot: allocated=273MB reserved=349MB unused=75MB mono=21MB`（启动 8 秒时 Unity 内部统计）。
- `pet-config.json`：`brain=dsh`、`wechat.enabled=true` 且已绑定微信账号。

**推论**

1. 当前"高内存"的两个大头：桌宠 225 MB + 微信 sidecar 196 MB ≈ **421 MB**；一旦用户在本次会话里聊过天，主 DSH runtime 会用同样的 190~200 MB 再叠一层，总常驻 ≈ **615 MB** 且之后不再释放。
2. 桌宠进程 225 MB 由 Unity 运行时基线（含 35 MB 托管 DLL、37 MB `sharedassets0.assets`、7.7 MB `Resources`）+ VRM 模型/贴图 + 动态加载的动画 bundle + 动态字体/图标纹理构成；托管堆只有 21 MB，GC 不是主要矛盾。

### 1.2 现有架构的关键触点（做新功能必须接的地方）

| 模块 | 文件 | 与本次需求相关的现状 |
|---|---|---|
| 主菜单 | `UI/PetHUD.cs` `BuildTopBar` | 右键宠物弹出竖向菜单，目前只有「对话」「设置」两个按钮；`topBar.sizeDelta` 写死 `MenuBtnH * 2f + MenuGap`，加按钮要一起改。 |
| 面板统一外壳 | `UI/PetPanelChrome.cs` | `CreateRoot / AddDrag / AddTitle / Show`；`Show(true)` 内部调 `PetWindowLayout.SetExpanded(true, onShow)` 自动扩宿主窗口，新面板复用它即可。 |
| HUD 的面板触点 | `UI/PetHUD.cs` | `IsAnyPanelVisible()`、`IsScreenPointOverPanel()`、`CloseOpenPanels()`、`FollowPanelsWhileDragging()`（`ShiftByScreen`）、`UpdateMenu(panelOpen)`、`BuildTopBar` 各按钮点击（隐藏其它面板用 `HideWithoutLayout` 再 `Show(true)`）。新增面板要在这些地方都登记。 |
| 对话面板 | `UI/PetChatPanel.cs` | `input`（InputField）+ `onEndEdit` 回车 `Submit()`；`chat.Send(text)` / `chat.SendWithImage`；`Show(true)` 打开当前会话。 |
| 对话状态机 | `LLM/ChatController.cs` | `BuildContext()` 组装 persona 并构造 `HarnessContext`；`ApplyConfig()` 重建前后端；`SendCore()` 统一发送；`PetMemoryStore.Revision` → 下次新会话重建后端的先例（技能可复用同一模式）。 |
| 工具注册 | `Harness/ToolRegistry.cs` + `StreamingAssets/pet-tools/pet_mcp_server.py` | 一个工具定义同时投影到本地 function calling（OpenAI `tools`）与 DSH MCP（`mcp__starry__*`）。记忆工具是两端各写一遍文件（C# 直写 / py 直写）的先例。 |
| DSH 进程管理 | `Harness/DshBackend/DshBackend.cs`、`PetDshRuntime.cs` | `lazyStart` 首次 `Send` 才 `StartNow()`；`Start()` 每次写 `starry-persona.patch.yml`、`starry-permission.patch.yml`、`starry-mcp.patch.yml` 并以 `--patch` 传入；`Shutdown()` 会置 `lazyStart=false` 且 `Fail()` 后不可复用 → 做"空闲退出"需要单独方法。 |
| DSH 配置面板 | `UI/PetDshConfigEditor.cs` | 360×512 弹窗：DSH Key、模型、运行时下载行、工具总开关、Python 路径、内置工具列表。已比较拥挤，插件管理建议做成二级面板。 |
| 微信 sidecar | `WeChat/PetWeChatHost.cs` | `ApplyConfig` 只判断 `wechat.enabled && BrainEnabled` 就启动，**不判断是否已绑定**；绑定入口 `StartProvisioning()` 要求 `Phase == Ready`（即 sidecar 已起）。 |
| 技能相关 | （无） | 目前工程里没有任何技能代码；`PetMemoryStore` / `PetMotionLibraryEditor` / `PetSpeakUpEditor` 是面板写作范本。 |

### 1.3 DSH 技能 / 插件机制调研结论（已在本机验证）

**技能（skills）**

- sdk profile（`dsh-home/profiles/sdk`）默认已加载 `skill`、`skill-filesystem`、`tool-skill`、`upstream-skills`、`skill-office` 等插件（`--profile sdk --dump-config` 实测，共约 125 行）。
- `dsh-skill-filesystem` 扫描以下根，按 rank 合并（rank 小者优先）：
  - 100 `<projectRoot>/.dsh/skills`；200 `<projectRoot>/.agents/skills`（projectRoot = 最近含 `.git` 的祖先，否则 `cwd`；桌宠的 DSH `cwd = DSH_HOME = dsh-home`）
  - 300 `config.customSkillDirs`
  - 400 `<dshHome>/skills`；500 `<agentsHome>/skills`
  - 600 `bundledSkillDir`；sdk 默认还把 `@deepseek-ai/dsh-agent-preset/skills` 放进 `customSkillDirs`（内置 `dsh-doc` 等技能）。
- 技能格式：`<root>/<name>/SKILL.md` 或平铺 `<root>/<name>.md`，**只扫一层**。YAML frontmatter 必填 `name`（kebab-case）与 `description`；可选 `whenToUse`、`metadata`、`disable-model-invocation`、`user-invocable`。不合法的条目会被跳过（只剩警告）。
- 模型侧行为（`dsh-tool-skill`）：模型可见 `skill` 工具（`skill(name)` 加载正文），系统在每个 pre-step 注入 `<available_skills>` 目录（只有名字 + 截断 description）；**用户在消息里写 `/name`（空白分隔的 token）时，DSH 原生会把该技能正文 `<skill_content>` 注入这一步**——这正好对应我们要做的"输入框 `/` 唤起"。
- 热更新：`watch: true`，目录内新增/删除/改 frontmatter 会在下一步生效（正文修改每次加载时重读）。
- 配置覆盖语义（实测）：`--patch` 里按 `id` 覆盖 `skill-filesystem` 的 `config.customSkillDirs` 是**整项替换**，不会保留原表达式的 `dsh-agent-preset/skills`，所以自写 patch 时要把它原样带上（见 §3.4）。

**插件（plugins / bundles）**

- 结构：`dsh-home/profiles/sdk/package.json` 的 `dsh.profile.bundles` 是有序启用列表（现为 `@deepseek-ai/dsh-base`、`@deepseek-ai/dsh-sdk-app`）；第三方插件是 npm 包（声明 `dsh.bundle.patch` 指向自己的 `cordis.patch.yml`），依赖记录在同文件 `dependencies`。用户层 `profiles/sdk/cordis.patch.yml` 可按条目 `id` 覆盖 `disabled`/`config`。
- runtime CLI 自带管理命令：`deepseek-harness-sdk-runtime-win-x64.exe plugin --profile <name> <pnpm 参数...>`（如 `add` / `remove` / `list`），本质是 `pnpm` 的薄封装并在成功后对账 `dsh.profile.bundles`。
- **本机实测**：`plugin --profile sdk list` 直接失败 —— `'pnpm' 不是内部或外部命令`（系统 PATH 无 pnpm；只有 WorkBuddy 自带的 node/npm，不属于桌宠运行环境）。所以"在桌宠里装/卸 npm 插件"不是零依赖功能。
- runtime 内置 `@deepseek-ai/dsh-plugin-manager` 与 `tool-plugin-manager`（sdk profile 中 `tool-plugin-manager.disabled: false`），即 DSH agent 自己有 `plugin_manager` 工具，但它安装时同样调 pnpm；SDK JSON-RPC 是封闭白名单，不暴露插件管理 RPC。
- 管理对象只应是桌宠自己的 sdk profile（`dsh-home/profiles/sdk`），**不碰**全局桌面 DSH（`~/.dsh/profiles/desktop`）和微信 sidecar（`dsh-im-home`）。

---

## 2. 内存优化方案

### 2.1 优化清单（按"收益/成本"排序）

| # | 项目 | 预期收益 | 成本/风险 | 说明 |
|---|---|---|---|---|
| M1 | **主 DSH runtime 空闲自动退出** | 空闲常驻 **−195 MB** | 中 / 低 | 聊天结束后 N 分钟（默认 10）无活动即优雅 `shutdown`；下次发消息懒启动并 `session/resume`（现有握手逻辑已支持），首条回复多 ~2–4 秒冷启动。 |
| M2 | **微信 sidecar 按需启动** | 未绑定用户 **−196 MB**；本机已绑定不省 | 低 / 低 | `wechat.enabled=true` 但 `!HasStoredBinding()` 时不再随进程启动；点「绑定微信」或进入绑定流程时再拉起 sidecar，完成后走原有 provisioning。 |
| M3 | **动画 AssetBundle 用完释放 + clip LRU** | 估计 **10–40 MB**（先用 `-memdiag` 量准） | 低 / 中 | `EmotionMotionPlayer` 现把所有播放过的 bundle 永久缓存（`bundleByStem` + `clipCache`）；思考循环、情绪动作、坐姿轮播、趴下会累计十几个 bundle。改成加载后 `LoadAllAssets` 取 clip → 保留最近 N=6 个 → 淘汰时 `Unload(true)` 并让 Animator 切走后释放。 |
| M4 | **VRM 贴图：丢弃 CPU 副本 + 默认上限 1024** | **5–20 MB**（取决于模型的贴图数；8K 模型收益更大） | 低 / 低 | `PetVrmTextureDeserializer` 降采样分支里 `small` 没有 `Apply(false, true)`，会同时留一份 RGBA 可读内存；默认 `MaxTextureSize=2048`，但角色屏幕尺寸只有 ~259×368（宿主 696×636），1024 足够，保留 `-vrmtex=` 覆盖与设置项。 |
| M5 | **空闲/隐藏时回收 + 裁剪工作集** | WS 观测值 **20–50 MB** | 低 / 低 | 托盘隐藏、全屏游戏隐藏、长时间无交互时：`Resources.UnloadUnusedAssets()` → `GC.Collect()` → `SetProcessWorkingSetSize(-1,-1)`（EmptyWorkingSet）。只在不可见时做，避免可见时卡顿；回到前台自然缺页恢复。 |
| M6 | **`-memdiag` 内存诊断** | 不省内存，让上面每项可验证 | 极低 | 启动参数开启：打印 Top 20 纹理/网格/AudioClip/已加载 AssetBundle 大小、托管堆、Unity allocated/reserved；配合 `[Perf] memory snapshot` 对比优化前后。 |

**不做 / 暂缓**

- 不把 Unity 转 IL2CPP 或裁剪引擎模块（收益在磁盘与启动，不在常驻内存，风险大）。
- 不改微信 sidecar 的内部实现（第三方 runtime）。对已绑定用户它是刚需，暂不提供"定时睡眠"（会漏消息）；如确有需求，后续可加「暂停微信远程接收」手动开关。
- 不为了省几 MB 关 MSAA / 改透明方案（会牺牲观感/引入边缘问题）。

### 2.2 具体改动点

**M1 主 DSH 空闲退出（`DshBackend.cs` / `PetConfig.HarnessConfig`）**

- 新增字段 `int idleStopMinutes = 10;`（0 = 关闭；放 `harness` 段，默认开启）。
- `DshBackend` 记录 `lastActiveAt`：`Send`、`SendProactive`、收到任何 `session.*` 通知/回复事件时刷新。
- `Update()` 中：若 `runtime.IsRunning` 且 `idleStopMinutes > 0` 且 `!handshakeBusy` 且 `!pendingSend` 且距 `lastActiveAt` 超过阈值且当前无流式回合 → 调用新方法 `StopIdle()`：
  1. `bridge.Unbind()`、`rpc.Notify("shutdown")`、`runtime.Shutdown(null)`、`rpc.Dispose()`，清空 `rpc/bridge/pending*`；
  2. **保持 `initialized = true`、`lazyStart = true`、`handshakeSent = false`、`handshakeReady = false`**，不动 `ctx.DshSessionId` 与 `ctx.SaveSessionId`；
  3. `Update()` 开头把 `if (!runtime.IsRunning) Fail()` 改为仅在 `runtimeStarted && !idleStopped` 时判失败，避免把正常空闲退出当故障降级；
  4. 下次 `Send` → `EnsureStarted()` → `StartNow()` → 握手 → `session/resume(ctx.DshSessionId)` → `FlushPendingSend()`（路径已存在）。
- 与 `Shutdown()`（配置重建 / 切大脑 / 退出时调用）区分：`Shutdown()` 维持现状并把 `idleStopped=false`。
- 注意：主动搭话（`SendProactive`）触发时同样会懒启动，如果刚好在冷却窗口内可能多一次冷启动，可接受；内存日志打一行 `[DshBackend] idle stop after Xs`。
- 配置 UI：`PetDshConfigEditor` 或设置里加一个小选择（「闲置后自动关闭运行时：10 分钟 / 30 分钟 / 不关闭」），不新增弹窗。

**M2 微信 sidecar 按需启动（`PetWeChatHost.cs`）**

- `ApplyConfig` 的启动条件加上：`!accountBound` 时**不** `StartRoutine()`，把 `Phase` 置为 `Disabled` 并让状态文案显示「未绑定」。
- 绑定入口：`PetWeChatBindPanel` / 设置里点「绑定微信 / 重新绑定」时，若 sidecar 未运行先 `EnsureStartedForBinding()`（临时启动，启动完自动进入 `StartProvisioning`）；用户取消绑定且从未绑定过，可停止 sidecar 释放内存（已绑定用户保持常驻）。
- 已绑定用户行为不变（保后台收消息）。设置里可加一句 hover 提示"已绑定账号需保持后台服务在线（约 200 MB）"。

**M3 动画 bundle 内存（`EmotionMotionPlayer.cs`，兼顾 `AvatarAnimatorController` sit-loop）**

- `GetClip`：`LoadAllAssets<AnimationClip>()` 取到 clip 后立即 `ab.Unload(false)`（释放 bundle 的压缩数据与文件句柄，已加载的 clip 仍有效），只缓存 clip；这样连"bundle 占用文件"问题也顺带没了。若要更彻底：clip LRU（按最近使用保留 6 个），淘汰时检查 `playingStem` 与当前 override，不淘汰正在播的，随后在 `LateUpdate`/`Resources.UnloadUnusedAssets` 释放。
- 需要实验验证 `Unload(false)` 后 `AnimatorOverrideController` 在多个 controller 间切换是否仍安全（unity 语义：已加载 asset 引用计数归对象持有，unload(false) 不销毁已加载 asset）；`-memdiag` + 实际播放验证，若异常则退回"整 bundle 缓存 + LRU 整包卸载"。

**M4 VRM 贴图（`PetVrmTextureDeserializer.cs`）**

- 降采样分支最后 `small.Apply(false, true)`（与未降采样分支一致，丢掉 CPU 可读副本）。
- `MaxTextureSize` 默认 2048 → **1024**；`-vrmtex=N` 仍可覆盖；可选设置项（高级/开发者里）不用暴露给普通用户。
- `.opt.vrm` 缓存文件本身只存压缩后的字节，不持内存；无需动。

**M5 空闲回收与工作集裁剪（新 `Core/PetMemoryTrim.cs` 或并入 `PetPerformance`）**

- 触发时机：`PetVisibility.IsVisible == false`（托盘隐藏）或 `PetPerformance.GameModeActive && hidden`，持续 ≥ 30 秒 → 执行一次；期间只执行一次，重新可见 60 秒后再允许。
- 顺序：`yield return Resources.UnloadUnusedAssets();` → `GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();` → Win32 `SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1)`。
- 避免在 UI 可见或动画播放中执行；也不放进每帧逻辑。

**M6 `-memdiag`**

- 启动后 ~10 秒输出一次（可选每 60 秒）：`[MemDiag] unity allocated/reserved/unused, mono, ws(GetProcessMemoryInfo), TextureTopN(Resources.FindObjectsOfTypeAll<Texture> 按 width*height*4), MeshTopN, AudioClipTopN, AssetBundle 数`。只用于开发验证，不默认开。

### 2.3 预期效果

| 场景 | 现在 | 优化后（估） |
|---|---|---|
| 启动空闲（已绑微信，没聊过天） | 225 + 196 ≈ **421 MB** | 225 + 196 − (M3/M4/M5 ≈ 30~60) ≈ **360~390 MB** |
| 聊过天后闲置 > 10 分钟 | ≈ 615 MB | 回落到 M1 之前水平（**≈ 360~390 MB**） |
| 启动空闲（未绑微信） | 421 MB（若开了微信开关） | **≈ 190~230 MB** |

---

## 3. Skill（通用技能）方案

### 3.1 设计目标与原则

1. **通用**：不依赖 DSH。本地直连（无大脑 / 模型 API）也能用；DSH 模式下自动享受 DSH 原生技能能力。
2. **一套文件两种执行**：磁盘上就是 DSH 规范的 `SKILL.md`，桌宠与 DSH 读同一个目录，不做二次转换。
3. **用户可控**：目录可改、可打开；单技能可启停（两边一致）；非法文件有明确诊断而不是静默消失。
4. **可被对话创建**：模型通过工具把一套做法写成新技能，立即出现在面板与 `/` 列表里。

### 3.2 存储格式与目录

- 用户技能根：`config.skills.rootDir`，默认 `<persistentDataPath>/skills`（可在面板里「更改路径」，也支持「打开目录」）。首次运行自动创建。
- 可选内置示例根：`StreamingAssets/skills/`（只读，随包 2~3 个示例，如「桌面整理」「每日简报」），面板里标"内置"，不可删除，可禁用。是否要随包附带待拍板（见 §7）。
- 结构：一个技能一个目录，`SKILL.md` 是唯一必需文件，可带 `references/`、`scripts/`、`assets/` 子目录（相对路径引用）。

```markdown
---
name: weekly-report        # 必填，kebab-case，全局唯一（同名按根优先级覆盖）
description: 把本周的对话与文件整理成周报草稿   # 必填，给模型/列表看，≤ 500 字
whenToUse: 用户要写周报或回顾本周工作时      # 可选
metadata:
  version: "1.0"
  author: starry
  source: chat             # chat | imported | manual | builtin
  createdAt: "2026-12-26"
  disabled: false          # 桌宠侧禁用开关（也同步 DSH excludedSkills，见 3.4）
---

# 步骤
1. ……
```

- **解析容错**：frontmatter 缺 `name` / `description`、name 非 kebab-case、YAML 非法 → 该条目在面板里显示为「无法识别（原因）+ 路径」，提供「打开」「修复」「删除」，不参与模型注入。
- **禁用**：`metadata.disabled: true`（写回 frontmatter）。桌宠侧扫描直接跳过；DSH 侧用 `tool-skill.config.excludedSkills` 同步（见 §3.4）。
- **状态文件**：不另设数据库；以文件为准。`PetSkillStore.Revision`（每次增删改/换路径 +1）供后端重建判定，与 `PetMemoryStore.Revision` 同模式。

### 3.3 模块划分（新增 `Assets/Pet/Scripts/Skills/`）

| 文件 | 职责 |
|---|---|
| `PetSkill.cs` | 模型：`Name / Description / WhenToUse / Version / Author / Source / Tags / Disabled / BodyPath / Dir / ParseError / IsBuiltin`。 |
| `PetSkillStore.cs` | 静态服务：`RootDir`、`Init(PetConfig)`、`List()`（用户根 + 内置根去重合并）、`Get(name)`、`ReadBody(name, maxChars)`、`Create(name, description, body)`、`Update(name, …)`、`SetDisabled(name, bool)`、`Delete(name)`、`ImportFolder(path)`、`ImportZip(path)`、`Export(name, dest)`、`EnsureRoot()`、`Revision`、`OnChanged` 事件。轻量 YAML frontmatter 解析器（只支持 `key: value`、两级缩进、布尔、引号字符串），不引入新依赖。 |
| `PetSkillPrompt.cs` | 生成给模型的文本：`CatalogBlock()`（`<available_skills>` 精简列表，限 ~1500 字）、`WrapSkillContent(skill, body)`（包成 `<skill_content name="…">…</skill_content>`，与 DSH 同构）、`SaveSkillHint`。 |
| `PetSkillImport.cs` | 目录/zip 导入导出（zip 走 `System.IO.Compression`，解压做 zip-slip 防护，校验后落到 `<root>/<name>/`，重名先提示覆盖/跳过）。 |
| 面板 | `UI/PetSkillsPanel.cs`（见 §3.5）。 |

`ToolRegistry` 新增（内置工具，可被 `tools.states` 开关，两套传输都投影）：

- `save_skill(name, description, instructions, when_to_use?)`：把内容写成 `<root>/<name>/SKILL.md`（存在同名则先返回"已存在，需 overwrite=true"再由模型带 `overwrite=true` 重试）。本地直连在 C# 里执行；DSH 走 `pet_mcp_server.py`（与 memory 工具相同的"py 直接写文件"模式，给 MCP server 多传一个 skills root 参数）。写后 `Revision++` 并 `OnChanged` → DSH 文件 watcher 下一步自动刷新。
- `use_skill(name)`（仅本地直连需要；DSH 有原生 `skill` 工具，桥接层可忽略或转发）：返回技能正文给模型作为工具结果，使本地直连也具备"按需加载"能力。
- persona 追加一小段提示（仅当 `skills.enabled`）："用户要求你把一套流程记住/做成技能时，调用 `save_skill`；用户说 `/名字` 时优先遵循该技能。"（与情绪标记、记忆提示一样拼在 `BuildContext()`，不改用户保存的性格设定）。

### 3.4 两种大脑模式的执行路径

| | DSH 模式（`brain=dsh`） | 本地直连（`brain=none` 或 DSH 不可用降级） |
|---|---|---|
| 目录给模型 | DSH 原生 `available_skills`（catalog）+ 我们的 `skill-filesystem` 挂载 | `BuildContext()` 里把 `PetSkillPrompt.CatalogBlock()` 拼进 persona |
| 模型自选加载 | DSH 原生 `skill` 工具 | `use_skill` 工具（本地 function calling） |
| 用户 `/名字 请求` | **原生支持**：DSH 的 `dsh-tool-skill` 在 pre-step 扫描用户消息里的 `/name` token，自动把 `<skill_content>` 注入本步，文本照原样发给 DSH 即可 | `ChatController.SendCore` 识别**消息开头**的 `/name`：查 Store，启用且 `user-invocable` 则把正文包成 `<skill_content>` 注入本轮 messages（作为 user 前导或 system 追加，`LocalBackend` 增加 `TurnOptions.SkillContent` 字段），并把气泡里显示的文本保留原始 `/name 请求`；找不到技能 → 普通文本照发并在对话里标一条提示 |
| 模型创建技能 | `save_skill` 经 MCP（py 直接写盘）；DSH watcher 发现 | `save_skill` 在 C# 写盘；下一轮前刷新 Store |

**DSH 挂载（`PetDshRuntime` 新写 `dsh-home/starry-skills.patch.yml`）**

```yaml
# Generated by Starry Desk Pet on every launch - manual edits are overwritten.
- id: skill-filesystem
  config:
    customSkillDirs:
      - !!js process.getBuiltinModule('node:path').join(process.getBuiltinModule('node:path').dirname(process.getBuiltinModule('node:module').createRequire(baseUrl).resolve('@deepseek-ai/dsh-agent-preset/package.json')), 'skills')
      - "C:/Users/.../skills"            # 用户技能根（正斜杠）
      - "E:/projects/Starry Desk Pet/Assets/StreamingAssets/skills"   # 可选内置示例根
- id: tool-skill
  config:
    excludedSkills:
      - some-disabled-skill
```

- 第一行 `!!js` 必须原样保留（实测：patch 的 `config` 是整行替换，丢掉它内置 `dsh-doc` 等技能就消失）。
- 该 patch 仅在 `skills.enabled` 时传；`--patch` 列表与 persona/permission/mcp 一起传。
- 新增/编辑/删除技能**不需要重建后端**（watcher）；禁用/启用（`excludedSkills` 变化）以及技能根路径变化 → 复用现有"memory revision"模式：保存设置时若 `PetSkillStore.Revision != builtSkillsRevision` 且空闲，`chat.ApplyConfig(config)` 重建（DSH 懒启动所以无进程开销）；有流式回合时延迟到 `NewConversation()`/下一轮。
- 兜底方案：如果未来 runtime 升级导致 `!!js` 表达式失效，可改为默认技能根直接放 `<dshHome>/skills`（DSH 默认扫描，零 patch）；文档标注升级时需回归验证。
- 微信 sidecar（`dsh-im-home`）不挂载桌宠技能目录（scoped out；如需再议）。

### 3.5 技能面板（主菜单第三个按钮）

- `PetHUD.BuildTopBar`：三个按钮 **对话 / 技能 / 设置**；`topBar.sizeDelta` 改 `MenuBtnH * 3f + MenuGap * 2f`。点「技能」：`chatPanel.HideWithoutLayout(); settingsPanel.HideWithoutLayout(); skillsPanel.Show(true);`
- `PetSkillsPanel`（MonoBehaviour，`AddComponent` 到 HUD，仿 `PetSettingsPanel` 的 Build/Show/Hide/IsVisible/ContainsScreenPoint/HideWithoutLayout/ShiftByScreen）：
  - 外壳：`PetPanelChrome.CreateRoot(canvas, "SkillsPanel") + AddDrag + AddTitle("技能", …)`，大小沿用 `PetUIFactory.PanelWidth × PanelMaxHeight`。
  - 顶部工具条（一行）：`新建`（弹简易编辑框：name / description / 正文）、`导入`（选文件夹或 .zip；用 `SFB`，工程已引用）、`打开目录`（`Process.Start("explorer.exe", root)`）、`更改路径`（`SFB` 选文件夹；存 `config.skills.rootDir`，弹「保留现有文件 / 迁移到新目录」二选一，默认保留；保存设置并触发刷新 + Distpatch DSH 重启）。
  - 路径行：底部小字显示当前根路径（中间省略 + hover 全路径 `PetTooltip/PetHintHover` 同款）。
  - 滚动列表（`PetUIFactory.Scroll`，分页不需要，技能量小）：每个技能一张卡：
    - 名称（粗）、来源标签（内置/自建/导入/对话创建）、描述（最多 2 行）、`ParseError` 时红色提示行；
    - 右侧：**「使用」**（主按钮）+ 图标按钮「启用/停用」（✓/○ 与工具列表一致的语义）+「编辑」（打开详情弹层）+「删除」（两步确认，仿 `PetMemoryPanel` 垃圾桶）。
  - 详情/编辑弹层：复用 `PetPopupChrome`（360×`~480`）：name（只读/可改，改名即改目录名）、description、whenToUse、正文多行输入（`PetUIFactory.InputArea`）、保存/删除/关闭。保存后 `PetSkillStore.Update` → `Revision++` → 面板刷新；DSH 侧因 watcher 下一步自动生效。
  - 「使用」的行为：`OnUseSkill(skill)` 回调到 HUD → 技能面板 `HideWithoutLayout`（先 `layout.SetExpanded(false)` 由面板 transition 收宿主）→ `chatPanel.Show(true)` → `chat.OpenLatestConversation()`（新方法：若当前会话是可写会话且就是最近一条，直接保留；若当前是微信镜像/只读或历史旧会话，切到 `ChatStore` 中最近的一条可写会话；**不新建空对话**）→ `chatPanel.BeginSkill(skill.Name)`：输入框前插入 `/skill-name ` 并在输入行上方显示技能 chip（可 × 移除），聚焦输入框；用户接着输入请求 → 回车发送。
- HUD 需要登记的新触点（列表见 §1.2）：`IsAnyPanelVisible`、`IsScreenPointOverPanel`、`CloseOpenPanels`、`FollowPanelsWhileDragging`、`UpdateMenu`（`panelOpen` 判定与 `wasExpanded`）——不改会分别导致：右键关不掉、点面板被当点外面、拖动宠物时面板不跟着滑、宿主窗口不扩。
- 设置里不再重复放技能列表（技能是独立一级入口）。

### 3.6 对话输入框 `/` 唤起技能列表

- 触发：`PetChatPanel` 给 `input.onValueChanged` 加监听（现有 `onEndEdit` 不动）。当光标前文本是 `/前缀`（`/` 位于输入框开头或前面是空白，且 `/` 后到光标之间没有空白/中文标点）时打开候选浮层；继续输入按前缀过滤（匹配 name 与 description，忽略大小写）；删除 `/` 或出现空格即关闭。
- 浮层 UI：挂在 `content` 上（输入行正上方，宽随输入框），最多显示 6 行（超出用滚动或裁剪，列表很小通常不够 6 行），每行：`/name` + 灰色描述（单行省略）+ 来源小标签；当前高亮行浅底色。空技能时显示一行提示「还没有技能，去技能面板创建或导入」。
- 键盘：`↑/↓` 移动高亮；`Tab` / `Enter` 选中（把输入框内容替换为 `/name `，关闭浮层，**不发送**）；`Esc` 关闭。注意 `InputField.onEndEdit` 在回车时会调 `Submit()`：浮层可见时 `Submit()` 第一行直接 return（并标记 `suppressSubmitUntilNextFrame`），或者 `OnInputEndEdit` 里先判 `skillPopupOpen` 再处理回车，避免"选技能把消息发出去"或反过来。
- 选中以后：输入框保留文本 `/name 你好`；发送走原路径。DSH 原生识别 `/name`，本地直连由 `ChatController` 展开。不额外隐藏 `/name`（保持可编辑、可理解，也与 DSH 行为一致）。若同时点了面板的「使用」，等价于自动帮用户填了 `/name `。
- 图片 + 技能：`SendWithImage` 同样支持 `/name` 展开（携带技能上下文 + 图片）。

### 3.7 对话中创建技能

- persona / 工具描述告诉模型何时用 `save_skill`；工具结果返回保存路径与 `name`。
- 用户端：保存后 `PetSkillStore.Revision++`；若技能面板开着，`OnChanged` 立即刷新；`/` 候选即时出现。
- 防误写：`save_skill` 只写 `<skillsRoot>/<kebab-name>/SKILL.md`，做名字校验与目录逃逸检查；同名需 `overwrite=true`；单文件大小上限（如 32 KB 正文）；不写 `scripts/` 等其它文件（模型要写资源可直接用文件工具写到技能目录，DSH 有 full-access；本地后端没有文件工具，仅支持正文）。
- 用户明确说"记住这个做法/下次这样做"时模型也可能主动提议保存，但只有用户同意后才调用（表述写进工具说明）。

### 3.8 配置项（`PetConfig.skills`）

```csharp
[Serializable]
public class SkillsConfig
{
    public bool enabled = true;          // 总开关
    public string rootDir = "";          // 空 = persistentDataPath/skills
    public bool injectCatalog = true;    // 本地直连时是否把技能目录拼进 persona
    public int maxBodyChars = 8000;      // 注入/展示的技能正文上限（超出截断并提示）
}
```

`PetConfig.Normalize()` 里补：rootDir 去空白，若指向已存在的文件则回退默认；clamp `maxBodyChars` 到 1000..32000。

---

## 4. DSH 插件管理（放在 DSH 配置面板）

### 4.1 调研结论

| 问题 | 结论 |
|---|---|
| 能在桌宠里列出/开关 DSH 插件吗？ | **能**，纯文件操作：profile 的 `package.json`（bundles）→ 各 bundle 的 `cordis.patch.yml`（声明行）→ `profiles/sdk/cordis.patch.yml`（用户覆盖 `disabled`）。无需 runtime RPC。 |
| 能在桌宠里安装/卸载 npm 插件吗？ | **有条件**：runtime 自带 `plugin --profile sdk add/remove`，但它调用 `pnpm`；本机无 pnpm 实测直接失败。需要检测/引导安装/下载便携 pnpm 才能做。 |
| 影响范围 | 只改 `persistentDataPath/dsh-home/profiles/sdk`；改完需**重启 DSH 后端**才生效（重建 `DshBackend` 或下次会话；懒启动使空闲成本为 0）。 |
| 安全边界 | 安装/启用第三方插件 = 在桌宠 DSH 进程内运行任意 JS，且该进程带着 `danger-full-access`；必须二次确认 + 明确风险提示。 |

### 4.2 Phase 1：查看 + 启停（不依赖 pnpm，建议随技能一起做）

- 入口：`PetDshConfigEditor` 加一行「插件管理」+ 按钮（仅当有 DSH 运行时可用/已安装时可用），点击打开二级面板 `PetDshPluginsPanel`（`PetPopupChrome` 弹层，建议 420×560 或复用设置里的大弹层风格）。
- 数据读取（`PetDshPlugins.cs`）：
  1. 读 `profiles/sdk/package.json` → `dsh.profile.bundles` + `dependencies`；
  2. 对每个 bundle：在 `profiles/sdk/node_modules/<pkg>/package.json` 找 `dsh.bundle.patch`（内置 bundle 在 runtime 安装目录/运行时包内，读不到时按「内置」展示、只允许在其条目层面禁用）；解析其 `cordis.patch.yml` 的 `- id:` 列表（轻量文本解析，不求完整 YAML）；包名 `@deepseek-ai/*` 视为官方内置。
  3. 读 `profiles/sdk/cordis.patch.yml` 的 `id + disabled` 覆盖。
- 展示：分组「内置（只读/可停用单项）」「已装第三方」；每行：插件 id / 包名 / 一句话（取包 description）/ 状态（启用 / 已停用 / 内置核心不可关）。顶部显示当前 profile 目录与「打开目录」按钮；底部「重启运行时生效」提示 + 「立即重启」按钮（`chat.ApplyConfig(config)`，空闲才允许）。
- 写操作：`SetPluginDisabled(entryId, disabled)` → 在 `profiles/sdk/cordis.patch.yml` 末尾追加或替换 `- id: <entryId>\n  disabled: true/false`（保留注释/其它内容，写前备份 `.bak`），标脏；重启后端生效。对于 bundle 级启停：从 `dsh.profile.bundles` 增删该包名（保留 `dependencies`），重启生效。
- 明确不做：不允许关闭核心条目（`dsh-base` 中的核心：`llm*`、`session*`、`agent-loop`、`tool-fs`/`tool-bash` 等；维护一个最小禁改名单或只允许操作第三方 bundle 行 + 若干安全的内置工具类 `dsh-tool-*`）。

### 4.3 Phase 2：安装 / 卸载（需 pnpm，建议二期）

- 流程：输入源（npm 包名 / `github:owner/repo#ref` / 本地目录）→ 校验（`pnpm view` 或直接尝试）→ 二次确认风险 → 后台运行：
  `deepseek-harness-sdk-runtime-win-x64.exe plugin --profile sdk add <spec>`（环境 `DSH_HOME=<dsh-home>`，`PATH` 前置我们的 pnpm 目录，`TEMP/TMP` 用 `EnsureTempDir()`），流式读取 stdout/stderr 显示在面板日志区，可取消（杀进程树）；结束后按 `package.json` 是否变化刷新列表，并提示「重启 DSH 运行时生效」。
- pnpm 获得方式（按优先级）：
  1. 用户在设置里指定或 PATH 中已有 `pnpm`（检测 `pnpm --version`）；
  2. 一键下载便携 pnpm 到 `persistentDataPath/tools/pnpm`（独立可执行文件，无需 Node；下载源与哈希固定，失败可重试；体积待确认，量级 30–70 MB）；
  3. 都没有时按钮显示「安装前需要 pnpm」并给出两条路径的引导。
- 卸载：`plugin --profile sdk remove <pkg>`（dsh plugin 会自动从 bundles 移除；如果该插件在 `cordis.patch.yml` 有手工挂载行，按官方文档要清理残留 insert 行，我们同步清理 `id` 匹配的 override 行）。
- 若不想引入 pnpm 依赖，Phase 2 可暂缓，仅保留 Phase 1 + "在终端里运行命令"的提示文本（用户可复制）。

### 4.4 风险与边界

- runtime 升级（当前钉 0.2.3a3）可能改 bundle 文件名/格式；解析失败时面板显示"无法解析，请打开目录查看"，不能崩。
- 启停写 YAML 必须文本级最小修改、写前备份、失败回滚，避免破坏用户 profile 导致 DSH 起不来；写后可用 `--profile sdk --dump-config`（约 1 秒）自检一次再提示成功。
- 安装第三方插件是任意代码执行：确认弹窗必须写明"该插件将在桌宠的 DSH 进程中运行，拥有完全访问权限"。

---

## 5. 代码改动清单

**新增**

- `Assets/Pet/Scripts/Skills/PetSkill.cs`、`PetSkillStore.cs`、`PetSkillPrompt.cs`、`PetSkillImport.cs`
- `Assets/Pet/Scripts/UI/PetSkillsPanel.cs`（技能面板）、`Assets/Pet/Scripts/UI/PetSkillEditor.cs`（新建/编辑弹层，可并入面板）
- `Assets/Pet/Scripts/Harness/DshBackend/PetDshPlugins.cs`（插件清单/启停写文件）+ `Assets/Pet/Scripts/UI/PetDshPluginsPanel.cs`
- `Assets/Pet/Scripts/Core/PetMemoryTrim.cs`（或并入 `PetPerformance`）
- （可选）`Assets/StreamingAssets/skills/*/SKILL.md` 内置示例

**修改**

| 文件 | 改动 |
|---|---|
| `LLM/PetConfig.cs` | `SkillsConfig skills`、`HarnessConfig.idleStopMinutes`；`Normalize` 补默认。 |
| `LLM/ChatController.cs` | `BuildContext()` 注入技能目录与 `save_skill` 提示；`SendCore/SendWithImage` 本地模式展开开头 `/name`；`TurnOptions` 增加技能上下文；技能 revision 变化时按记忆同款逻辑重建后端；`OpenLatestConversation()`（或放 `ChatStore`）。 |
| `Harness/ToolRegistry.cs` | 内置 `save_skill`、`use_skill`（本地执行），`ToMcpToolsJson` 带上它们。 |
| `Harness/LocalBackend.cs` | 支持本轮附加的技能正文（system/user 注入）。 |
| `Harness/DshBackend/DshBackend.cs` | 空闲退出 `StopIdle()`、`lastActiveAt`、`idleStopped` 与 `Update` 守卫；`Shutdown` 不误置状态。 |
| `Harness/DshBackend/PetDshRuntime.cs` | `WriteSkillsPatch()` + 启动参数带上 `starry-skills.patch.yml`；（可选）配置 pnpm PATH 给插件安装。 |
| `Harness/DshBackend/PetDshSessionBridge.cs` | （可选增强）识别 `skill` 工具调用与 `skill-catalog` 事件在过程卡片显示「加载技能 xxx」。 |
| `StreamingAssets/pet-tools/pet_mcp_server.py` | `save_skill` 直接写 SKILL.md（argv 增加 skills root）。 |
| `UI/PetHUD.cs` | 主菜单第三按钮「技能」；新面板接入全部触点；`OnUseSkill` 跳转对话并 `BeginSkill`；`OnConfigApplied` 刷新技能/触发重建。 |
| `UI/PetChatPanel.cs` | `/` 候选浮层、`BeginSkill(name)` chip/前缀、Submit 与候选的键盘协同、`OpenLatestConversation` 调用。 |
| `UI/PetDshConfigEditor.cs` | 「插件管理」入口行 + 打开二级面板；（可选）空闲退出时长选择。 |
| `UI/PetWeChatBindPanel.cs` / `WeChat/PetWeChatHost.cs` | 未绑定不自动启动；绑定入口触发按需启动。 |
| `Harness/EmotionMotionPlayer.cs`、`Loader/PetVrmTextureDeserializer.cs` | M3、M4。 |
| `Core/PetPerformance.cs` | M5 触发条件、M6 `-memdiag`（或独立文件）。 |

**文档**：更新 `docs/DSH 在桌宠中的使用说明.md`（技能挂载、`/name`、插件管理）与工程记忆。

---

## 6. 实施批次与验收

| 批次 | 内容 | 验收 |
|---|---|---|
| **P0 诊断 + 内存**（M6+M1+M2） | `-memdiag`；DSH 空闲退出；微信未绑定不启动 | 空闲实例：聊天后 10 分钟内存从 ~615 回到 ~420 以下；未绑定微信的配置启动不再出现 sidecar；再次发消息能续上原会话（session/resume 成功日志） |
| **P1 内存细节**（M3+M4+M5） | bundle 释放、贴图副本/上限、隐藏时 trim | `-memdiag` 对比：纹理/bundle 数值下降；反复播思考动作、坐姿轮播、趴下无异常；托盘隐藏再恢复无闪烁/卡顿 |
| **P2 技能内核** | Store / 解析 / 工具 / 本地展开 / DSH patch / 配置项 | 手写一个 SKILL.md → 面板可见；`/name` 在 DSH 与本地直连都能触发技能；对话说"把这个流程存成技能"后文件出现在目录且 `/` 可见 |
| **P3 技能 UI** | 第三按钮 + `PetSkillsPanel` + 编辑弹层 + 导入/改路径 + `/` 浮层 | 面板增删改启停、打开目录、改路径迁移；「使用」跳到最新会话并带 `/name`；右键关闭/拖动跟随/宿主扩张正常 |
| **P4 插件管理** | Phase 1（列 + 启停 + 重启）；视拍板做 Phase 2（pnpm） | 停用某第三方/内置工具插件后重启生效，恢复启用后正常；`--dump-config` 自检通过；面板不崩 |

---

## 7. 待你拍板的决策点

1. **技能默认目录**：`persistentDataPath/skills`（隐藏应用数据目录，干净、不怕误删；面板有「打开目录」）还是用户文档目录（如 `文档/StarryDeskPet/skills`，用户容易找到）？我倾向前者 + 可改路径。
2. **是否随包附带内置示例技能**（只读）：带 2~3 个（如桌面整理、每日简报）便于展示格式，还是先空目录？
3. **「使用」跳转语义**：跳到"最近的可写会话"并预填 `/name`（推荐，不打断当前对话上下文）；还是每次都新建空白会话？
4. **`save_skill` 是否默认启用**：默认开（模型可在用户要求时保存，同名需确认覆盖）；还是默认关、在 DSH 配置面板里手动开？
5. **DSH 插件管理范围**：只做 Phase 1（查看 + 启停，零外部依赖），还是同时做 Phase 2（安装/卸载，需要接受引入 pnpm 检测/下载，以及第三方插件的安全确认）？
6. **内存默认值**：DSH 空闲退出 10 分钟（可改/可关）是否接受？VRM 贴图上限默认降到 1024 是否接受（可 `-vrmtex` 覆盖）？微信已绑定用户保持常驻（约 200 MB），是否需要再加一个"暂停后台微信接收"的手动开关？
7. **禁用技能的 DSH 同步**：用 `tool-skill.excludedSkills` patch（需重启后端生效）可以吗？还是禁用只影响桌宠面板/本地模式，DSH 侧仍可见（少一次重启，但两边状态不一致）？

确认以上几点后即可按 P0 → P4 顺序开工。

---

## 8. 拍板结论（2026-12-26 已确认并落地）

| 项 | 结论 |
|---|---|
| 技能默认目录 | `persistentDataPath/skills` = `C:/Users/17005/AppData/LocalLow/DefaultCompany/Starry Desk Pet\skills`（首次保存/面板打开时自动创建；面板仍支持更改路径并按需迁移 + 打开目录） |
| 内置技能 | 随包 1 个 `find-skills`（`Assets/StreamingAssets/skills/find-skills/SKILL.md`，取自 [vercel-labs/skills](https://github.com/vercel-labs/skills) 的官方 SKILL.md，MIT，正文原样、仅补 `whenToUse`/`metadata`）：引导用户用 `npx skills find` / `skills.sh` 发现并确认安装 agent skill。原「记待办」已移除内置；`create_calendar_event` 工具仍保留可用 |
| 「使用」跳转 | 最近的可写会话（`ChatStore.List()` 第一条非镜像会话，无则新建），打开对话面板并预填 `/技能名 ` |
| `save_skill` | 默认开启（工具 + 本地函数调用 + DSH MCP 三路可用） |
| 插件管理 | 只做 Phase 1：读取 `profiles/sdk` 的 bundle/插件行，启停写入 `dsh-home/profiles/sdk/cordis.patch.yml`（与 `package.json` 的 `dsh.profile.bundles`），重启运行时生效；不做 npm 安装/卸载/pnpm |
| DSH 空闲退出 | 默认 **30 分钟**（`harness.idleStopMinutes`，0 = 不退出）；退出后任何新对话（桌宠内聊天、微信/IM、主动搭话）立即重启 runtime 并 `session/resume` 续上原会话 |
| VRM 贴图上限 | 1024（`PetVrmTextureDeserializer.MaxTextureSize`） |
| 微信 sidecar | 已绑定账号保持常驻（~200 MB）；未绑定不启动，点「绑定微信」才按需拉起并自动出二维码 |
