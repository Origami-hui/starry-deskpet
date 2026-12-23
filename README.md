# Starry Desk Pet

> **一只住在 Windows 桌面上的 AI 少女桌宠：会聊天、会看脸色、会自己找话说，也能在微信里找到你。**

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?logo=windows&logoColor=white)
![Unity](https://img.shields.io/badge/Unity-2022.3.62f3c1-000000?logo=unity&logoColor=white)
![C#](https://img.shields.io/badge/C%23-.NET-512BD4?logo=csharp&logoColor=white)
![Brain](https://img.shields.io/badge/Brain-DSH%20Agent%20%2B%20OpenAI--compatible-4B32C3)
![Status](https://img.shields.io/badge/Status-Active%20Development-orange)

<!-- 界面截图待补：对话过程卡片 / 设置面板 / 动作库 -->

**Starry Desk Pet** 是一个基于 Unity + VRM 的 Windows 桌面宠物。它不是只会循环播放待机动画的“桌面挂件”：背后接入了完整的 AI 对话、智能体工具链、长期记忆、语音输入输出、微信远程聊天与主动搭话系统；外形、动作、声音、人格和“大脑”都可以按你的喜好更换。

白天她在桌面上陪你工作，你路过时会转头看你，摸头会害羞，拖到任务栏边会乖乖坐下；你忙起来忘了说话，她会在合适的时间自己冒个泡；你出门在外，还能在微信里继续和她聊。

---

## ✨ 核心亮点

| 能力 | 说明 |
|---|---|
| 🧠 **双 AI 大脑** | **DSH 智能体运行时**（多步工具、联网、文件、定时、子代理、记忆；**首次启用时按需下载**，约 85 MB，不随安装包分发）；也可切换为 **本地直连**（DeepSeek / OpenAI / 豆包 / 千问 / 自定义 OpenAI 兼容端点），DSH 故障时自动降级，聊天不中断 |
| 🧩 **插件化工具（MCP）** | `ToolRegistry` 一处定义，同时投影为 OpenAI `tools` 与标准 **MCP Server**；内置情绪、动作、长期记忆工具，可在设置面板逐项开关、配置 Python、添加自定义工具 |
| 🎭 **动作可自定义** | 开发者「动作库」支持把 `.bundle` 绑定到 9 种情绪、闲置轮播和贴栏坐姿；可试播、导入、删除，FBX 可一键转成动作包 |
| 👧 **VRM 3D 角色** | 支持 VRM 0.x / 1.0 模型导入与切换；Q 版比例切换、鼠标视线跟随、摸头互动、伸手 IK、弹簧骨骼物理 |
| 💬 **完整对话体验** | 流式气泡 + 思考/工具过程卡片、Markdown 渲染、图片发送与预览、历史会话独立管理、Markdown 导出、长上下文自动压缩 |
| 🎤 **语音输入输出** | 按住热键说话（火山流式识别 2.0 / 本地 whisper 自动回退）；多种 TTS（DeepSeek / 火山 / 本地 voxd / 关闭）并带口型同步 |
| 📱 **IM 远程聊天** | 内置 `dsh-im` 侧车进程，**扫码绑定微信**即可在微信里和桌宠聊天；记录自动镜像到本地历史，消息可提醒 |
| 💭 **长期记忆** | 单文件 `memories.jsonl`，支持画像 / 偏好 / 事件 / 规则 / 重要度 / 固定 / 时间线；模型可通过工具自动记住、修正、遗忘与检索 |
| 🎲 **主动搭话** | 本地掷骰不花 token：峰谷命中线、安静时段、冷却、连败加成、±30% 随机间隔、试运行；到点后由 DSH 会话自然开口，并可推送到微信 |
| 🖥️ **桌面级体验** | 透明置顶、点击穿透、滚轮缩放、拖拽跨屏、任务栏坐姿、托盘图标、开机自启、全屏游戏自动隐藏、空闲 30 FPS 省电、退出告别动画 |

---

## 🏗️ 它是怎么运转的

```mermaid
flowchart TD
    U[你：文字 / 图片 / 语音 / 微信] --> CP[对话面板 / 微信镜像]
    CP --> CC[ChatController 对话状态机]
    CC --> REG{HarnessRegistry<br/>选择大脑 + 故障降级}
    REG -->|brain=dsh| DSH[DSH 智能体<br/>dsh-runtime 独立进程]
    REG -->|brain=none / DSH 不可用| LOCAL[LocalBackend<br/>OpenAI 兼容直连]
    DSH -->|JSON-RPC / stdio| DSH
    DSH -->|MCP 工具| TOOLS[ToolRegistry<br/>情绪 / 动作 / 记忆 / 自定义]
    LOCAL -->|tools 数组| TOOLS
    CC --> EM[表情 blendshape + 动作状态机]
    CC --> TTS[TTS + 口型同步]
    CC --> MEM[长期记忆 memories.jsonl]
    WX[微信 dsh-im 侧车] --> CC
```

- **统一事件层**：DSH 的思考、工具调用、正文、情绪、主动消息都被归一化为 `HarnessEvent`，UI / 表情 / 语音只消费这一套接口。
- **状态机驱动角色**：5 层 Animator（Base / Face / Speak / Eat / Locomotion）、32 个参数、46 个状态、72 条转换，由 C# 写参数而不是硬切动画。
- **整桌透明宿主**：一个覆盖所有显示器并集的透明置顶窗口，角色与面板都在同一坐标系内移动，跨屏拖拽不重建窗口、不闪白。
- **点击穿透**：只有光标落在角色骨架或 UI 上时才接收点击，其余桌面区域完全穿透。

---

## 🚀 快速开始

### 直接使用

1. 解压 Windows 发布包到任意目录（路径尽量不要含中文）。
2. 运行 `SplashLauncher.exe`（推荐，把 Unity 启动画面限制在角色所在屏幕）或直接运行 `StarryDeskPet.exe`。
3. **右键点击桌宠** → 选择「对话」或「设置」；托盘图标右键可显示/隐藏或退出。
4. 首次使用到「设置 → Agent设置 → 大脑 → 配置」选择大脑：
   - **DSH 智能体**：填写 DeepSeek API Key（或环境变量 `DEEPSEEK_API_KEY`）。**首次启用会自动下载官方 runtime**（约 85 MB，SHA-256 校验后解压到本地用户目录，只需一次）；完成后工具、联网、记忆开箱即用。下载期间先用本地大模型 API 保底，完成后自动切换。
   - **无（本地直连）**：在「对话 API」里选服务商、填 Key、地址和模型。
5. 想用微信远程聊天：先在「大脑」里启用 DSH，再到「远程聊天（微信）」点「扫码绑定」。

> 运行数据统一保存在 `%LOCALAPPDATA%Low\DefaultCompany\Starry Desk Pet\`：  
> `pet-config.json`（设置）、`chats.json`（会话）、`memory\memories.jsonl`（记忆）、`dsh-home\`（DSH 会话）、`dsh-runtime\`（按需下载的 DSH 运行时）、`output\`（生成文件）、`exports\`（导出）、`pet-diag.log` / `pet-hang.txt`（诊断）。

### 从源码构建

**环境**：Windows 10/11 x64、Unity **2022.3.62f3c1**（含 Windows Build Support）、Python 3（仅打包/增量同步脚本需要）。

```bash
# 1) 编译 Windows Player（图标在构建过程中写入）
"C:/Program Files/2022.3.62f3c1/Editor/Unity.exe" \
  -batchmode -quit -nographics \
  -projectPath "E:/projects/Starry Desk Pet" \
  -executeMethod PetIconSetup.BuildWithIcon \
  -logFile "E:/projects/Starry Desk Pet/Build/build_export.log"

# 2) 校准 exe 图标
python Build/apply_exe_icon.py Build/StarryDeskPet.exe

# 3) 增量同步到已解压目录（不打 zip，仅更新变化的文件）
python Build/sync_delta.py

# 或：完整打包 Release + zip
bash Build/build_and_export.sh
```

Build/ 输出与 Release/ 测试目录也不含 DSH runtime：它由 `PetDshRuntimeInstaller` 在首次启用 DSH 时从 PyPI 官方包 `deepseek-harness-runtime-bin==0.2.3a3`（win_amd64 wheel，SHA-256 锁定）下载并解压到 `persistentDataPath/dsh-runtime/`。`dshHomeDir` / `dshRuntimeDir` 仍可通过配置覆盖。

> ⚠️ **重要**：不要把 `Library/ScriptAssemblies/Assembly-CSharp.dll`（编辑器编译版，含 `UNITY_EDITOR` 分支）直接复制到播放器目录。  
> 它会让 `#if !UNITY_EDITOR` 代码全部消失，导致退出失效、窗口几何未初始化（拖拽/缩放全失灵）。  
> 正确做法始终是从 `Build/StarryDeskPet_Data/Managed/` 同步，并确认导出目录的 `Assembly-CSharp.dll` 内不含 `UnityEditor` 字符串。

**分模块开发入口**：场景 `Assets/Pet/Scenes/PetMain.unity`；编辑器工具在 `Pet tools` / `Assets → Convert FBX to Animation Bundle`；动作包放 `Assets/StreamingAssets/pet-animations/`；MCP 桥是 `Assets/StreamingAssets/pet-tools/pet_mcp_server.py`；启动器源码 `Build/splash_launch.py`（PyInstaller：`python -m PyInstaller Build/SplashLauncher.spec --distpath Build --workpath Build/build_tmp --noconfirm`）。

---

## 📁 项目结构

```text
Starry Desk Pet/
├── Assets/
│   ├── Pet/
│   │   ├── Scripts/
│   │   │   ├── Harness/        # 大脑抽象：DSH 后端、LocalBackend、工具注册、情绪路由
│   │   │   ├── LLM/            # 对话状态机、配置、主动搭话、语音热键与识别
│   │   │   ├── UI/             # HUD、对话/历史/设置/记忆/动作库面板、窗口布局与穿透
│   │   │   ├── Core/           # 动画、物理、摸头、伸手 IK、镜头跟随、诊断日志
│   │   │   ├── Face/           # 表情映射与口型同步
│   │   │   ├── TTS/            # DeepSeek / 火山 / 本地 TTS
│   │   │   ├── Memory/         # 长期记忆存储与注入
│   │   │   ├── WeChat/         # dsh-im 侧车托管 + 微信记录镜像
│   │   │   ├── Platform/       # Win32 平台适配、托盘、单实例、退出、屏幕
│   │   │   ├── Settings/       # 菜单、音效、主题、存档
│   │   │   ├── Interaction/    # 贴栏、摸头等交互
│   │   │   └── Dance/          # 舞蹈播放
│   │   ├── Animations/         # 123 段动画、5 层 Animator；Dev/IMPORT_ANIM 为原始素材
│   │   ├── Models/             # 内置 VRM 模型
│   │   ├── Editor/             # 构建、FBX→Bundle、表情/材质诊断工具
│   │   └── Scenes/PetMain.unity
│   ├── StreamingAssets/
│   │   ├── pet-tools/          # MCP stdio 服务（Python 标准库）
│   │   ├── pet-animations/     # 情绪动作 .bundle（33 个）
│   │   ├── wechat-profile/     # 微信 dsh-im Web profile 模板
│   │   ├── voice/              # whisper 模型与本地识别运行时
│   │   └── zstd/               # 会话日志解压
│   └── ThirdParty/             # UniWindowController、UniVRM、StandaloneFileBrowser
├── Build/                      # 构建与导出脚本（构建产物与日志已忽略）
├── docs/                       # 专题文档（DSH、动画、调研等）
├── Packages/  ProjectSettings/
├── README.md
└── .gitignore
```

---

## ⚙️ 配置速查（`pet-config.json`）

| 配置块 | 作用 |
|---|---|
| `brain` / `dshApiKey` / `dshModel` / `deepThinking` | 大脑选择（`dsh` 或 `none`）、DSH 凭据与模型、深度思考 |
| `llmProvider` / `providers` | 本地直连的厂商预设，每家独立保存 Key / 地址 / 模型 |
| `harness` | DSH 权限模式、是否审批、工具总开关、Python 路径、懒启动、会话 ID |
| `tools` | 各工具启用状态与自定义 MCP 风格工具定义 |
| `interaction` | 闲聊 / 智能体模式、情绪动作、主动搭话语音播报 |
| `speakUp` | 主动搭话：间隔、峰谷命中线、安静时段、冷却、连败加成、试运行、触发文案 |
| `motionLibrary` | 情绪 → 动作包映射、闲置轮播、贴栏坐姿轮播 |
| `tts` / `asr` / `enableVoice` / `voiceHotkey` | 语音合成与识别、热键、麦克风 |
| `wechat` | 微信远程聊天、模型、人格共享、记录镜像、消息提醒 |
| `windowWidth/Height/X/Y` / `outputDir` / `autoStart` | 窗口几何、输出目录、开机自启等 |

大部分项都可以在桌宠的「设置」面板里可视化修改；配置文件支持手工编辑（建议先退出桌宠，避免被运行中的实例覆盖）。

### 提交前检查（避免误传凭据）

- 仓库只保存代码与素材；API Key、访问令牌等用户凭据保存在运行目录的 `pet-config.json`（`%LOCALAPPDATA%Low\DefaultCompany\Starry Desk Pet\`），**不在仓库内**。
- `.gitignore` 已忽略 `.env*`、`*.pem` / `*.key` / `*.pfx`、`secrets.json`、`credentials.json` 以及 Python 缓存。
- 提交前可运行 `python Build/check_secrets.py`（加 `--staged` 只查暂存区）；仓库本机的 Git `pre-commit` 钩子已接入同一脚本，命中敏感内容会阻止提交。若历史中曾误提交密钥，请先清理历史再推送远端。

---

## 📚 文档

- [DSH 在桌宠中的使用说明](docs/DSH%20在桌宠中的使用说明.md) —— 大脑架构、握手协议、MCP 工具、降级策略与能力边界
- [角色动画系统与状态机调研](docs/角色动画系统与状态机调研.md) —— 5 层 Animator、参数、状态与融合树
- [KAWAII 动画素材导入清单与情绪映射](docs/KAWAII动画素材导入清单与情绪映射.md) —— 100 套动作素材与情绪路由
- [大肥鱼桌宠调研与移植技术方案](docs/大肥鱼桌宠调研与移植技术方案.md) —— 同类产品能力对比与演进路线
- [安卓桌宠技术方案调研](docs/安卓桌宠技术方案调研.md) —— 移动端可行性预研

---

## ⚠️ 已知边界与限制

- **仅支持 Windows 10/11 x64**：窗口透明、点击穿透、托盘、全局热键、贴栏等大量能力依赖 Win32。
- **DSH 只连 DeepSeek 官方模型**：内置 runtime（`0.2.3a3`）是精简版，只注册 `deepseek-official`；要接 GPT / 豆包 / 千问请选择「本地直连」（具备工具调用、图片与记忆，但没有 DSH 的多步 agent 循环与内置插件）。
- **微信远程聊天依赖 DSH 大脑**：关闭 DSH 时微信侧车不会启动。
- **工具权限默认较宽**：DSH 默认 `danger-full-access`，agent 可执行 shell/文件操作；可自行在配置中收紧。工具调用过程会在对话的过程卡片中展示。
- **资源占用**：DSH runtime 首次启用时从官方 PyPI 下载（约 85 MB 压缩包，解压约 150 MB）到本地用户目录，之后离线可用；运行期默认懒启动（首条消息才拉起）；空闲时可开启省电模式降到 30 FPS。
- **启动内存与 VRM 贴图**：启动时的 Unity Personal 遮罩只占一个小窗口（不再是整屏黑幕）；模型贴图在导入时自动限制到 2048px（可用 `-vrmtex=4096` 调整），不再让 8K 贴图把进程提交内存顶到 1 GB+。若自带模型仍很大，可运行 `python Build/optimize_vrm_textures.py "模型.vrm"` 生成同名 `.opt.vrm` 缓存，桌宠会优先加载它（原图不变）。
- **素材与许可**：VRM 模型、KAWAII 动画素材、DSH runtime 等归各自权利人所有；项目当前未附项目级开源许可证，对外分发前请先补齐 `LICENSE` 并确认素材授权。

---

## 🧬 开源项目参考与改造说明

本项目是在多个开源项目的基础上改造而来：架构设计、运行机制和部分第三方库都得益于下面的开源项目。这里按「直接集成」与「设计参考」两类列出，方便追溯来源与许可。

| 项目 | 许可 | 在本项目中的角色 | 来源 |
|---|---|---|---|
| [SurfCore](https://github.com/Mieksido/surfcore) | MIT | **核心设计参考**：人格 / 会遗忘的记忆 / 作息 / 主动搭话 / 桌宠 API 的「结构化状态 + 工具协议 + 硬校验」机制；其 JS 代码未直接搬入本工程 | GitHub |
| [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) | MIT | **AI 大脑**：DSH SDK runtime 作为默认后端；运行时按需从官方 PyPI 下载，不随包分发 | GitHub |
| [dsh-speak-up](https://github.com/Yuuyuko-uu/dsh-speak-up) | Yuuyuko-uu 插件许可 1.2 | **主动搭话设计参考**：掷骰 / 峰谷命中线 / 安静时段 / 冷却等机制；现在已由桌宠自己的 C# 引擎实现，不再依赖该插件 | GitHub |
| [dsh-im](https://github.com/xmanrui/dsh-im) | MIT | **微信远程聊天**：作为 web profile 插件随 `web.zip` 打包，首次启用时解压到 `dsh-im-home` | GitHub / npm |
| [UniVRM / UniGLTF](https://github.com/vrm-c/UniVRM) | MIT | VRM 0.x / 1.0 加载、表情、弹簧骨骼与 glTF 解析 | 源码集成于 `Assets/ThirdParty` |
| [MToon](https://github.com/vrm-c/UniVRM/tree/master/Assets/VRM/Shaders/MToon) | MIT | VRM 卡通材质 | 源码集成于 `Assets/ThirdParty` |
| [UniWindowController](https://github.com/kirurobo/UniWindowController) | MIT | 透明窗口与鼠标交互的 Win32 基础 | 源码集成于 `Assets/ThirdParty` |
| [StandaloneFileBrowser](https://github.com/gkngkc/UnityStandaloneFileBrowser) | MIT | 原生文件选择对话框 | 源码集成于 `Assets/ThirdParty` |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) | MIT | 配置、会话与 JSON-RPC 序列化 | `Assets/Plugins/Newtonsoft.Json.dll` |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) | MIT | 离线语音识别 | `voice/` 下的本地识别程序 |
| [zstd](https://github.com/facebook/zstd) | BSD-3-Clause / GPLv2 双许可 | DSH 会话日志解压 | 随 DSH runtime 使用 |
| TextMeshPro | Unity 官方包 | UI 文本排版与 Markdown 渲染 | Unity Package Manager |
| KAWAII ANIMATIONS 100 / Starry VRM 模型 | 归各自权利人所有 | 动作与角色素材 | 第三方素材，授权请自行确认 |

> 本项目当前未附项目级开源许可证；第三方代码与素材按各自许可使用，对外分发前请补齐 `LICENSE` 并确认素材授权。

## 🙏 致谢

感谢上述开源项目作者与社区，以及所有为桌宠提供灵感与素材的创作者。

---

<p align="center"><i>「今天也要在桌面上好好陪你。」—— Starry</i></p>
