# <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/icon.png" width="32" alt="Starry Desk Pet 图标"> Starry Desk Pet

> **一只住在 Windows 桌面上的 AI 少女：会聊天、会看脸色、会自己找话说，也能在微信里找到你。**

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?logo=windows&amp;logoColor=white" alt="Platform">
  <img src="https://img.shields.io/badge/Status-Active%20Development-orange" alt="Status"><br>
  <img src="https://img.shields.io/badge/License-MIT-green" alt="License">
  <a href="https://github.com/Origami-hui/starry-deskpet/releases/tag/beta1.0"><img src="https://img.shields.io/badge/Download-beta1.0-4B32C3?logo=github" alt="Download"></a>
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/chat-panel.png" width="420" alt="Starry 的对话面板：流式回复、思考与工具过程卡片、历史会话">
  <br>
  <sub>对话面板：流式回复、思考与过程卡片</sub>
</p>

---

## 关于桌宠

白天她在桌面上陪你工作。你路过时，她会转头看你；摸摸头，她会害羞；把她拖到任务栏边，她就乖乖坐下，还会换着姿势坐。你忙起来忘了说话，她会在合适的时间自己冒个泡；你出门在外，还能在微信里继续和她聊。

她不是只会循环播放待机动画的「桌面挂件」——背后有完整的 AI 对话、智能体工具链、长期记忆、语音输入输出和主动搭话系统。外形、动作、声音、人格和「AI模式配置」，都可以按你的喜好更换。

---

## 快速上手

1. 下载 Windows 发布包，解压到任意目录。
2. 双击 `StarryDeskPet.exe` 启动；
3. **右键点击桌宠** → 选择「对话」或「设置」；托盘图标右键可以显示 / 隐藏或退出。
4. 第一次聊天前，到「设置 → Agent设置 → AI模式配置 → 配置」挑一个AI配置：
   - **DSH 智能体**（推荐）：选服务商（DeepSeek / OpenAI / 豆包 / 千问 / 自定义兼容端点），填 Key、地址和模型。**首次启用时会自动下载官方运行时**（约 85 MB，校验后解压，只需一次）；下载期间先用普通对话保底，装好自动切回。
   - **本地直连**：在「对话 API」里选服务商（DeepSeek / OpenAI / 豆包 / 千问 / 自定义兼容端点），填 Key、地址和模型，简单直接。
5. 想在微信里聊：先把AI模式配置设为 DSH 智能体，再到「远程聊天（微信）」点「扫码绑定」即可。

> 你的设置、会话、记忆都保存在系统用户目录 `%LOCALAPPDATA%\Low\DefaultCompany\Starry Desk Pet\`，更新或重装程序不会丢。API Key 也只存在这里，不会进安装包。

---

## 能干什么

### 聊天：文字、图片、语音都行

点开对话面板，打字、发图、按住热键说话都可以。她会流式地把回复写进气泡，思考过程和工具调用会摊开成一张张「过程卡片」——你能看到她为了回答你，偷偷做了哪些事。回复支持 Markdown，历史会话独立保存，也能导出成文件；聊长了会自动压缩上下文，不会因为记太多而卡住。声音可选 DeepSeek / 火山 / 本地合成，也可以关掉，说话时嘴型会跟着动。

比如发一句「帮我清空回收站」，她会把思考、调用工具和结果都摊在面板里；按下语音热键，桌边的气泡会先显示「识别中…」，转成文字后再接着答。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/tool-call.gif" width="330" alt="调用工具：发送清空回收站的请求后，面板展示思考、工具调用与结果卡片">
  <br>
  <sub>调用工具：一句话发起任务，思考、调用和结果都摊开给你看</sub>
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/voice-thinking.gif" width="290" alt="语音输入：气泡先显示识别中，随后展示思考过程和回复">
  <br>
  <sub>语音思考：按下热键说话，转成文字后接着思考作答</sub>
</p>

### 互动：她真的会「看」你

她会跟着光标转头、眼神跟随；鼠标落到身上时会有摸头、伸手等反应，Q 版比例可以一键切换。透明窗口只有落在角色和 UI 上才接收点击，其余地方完全穿透，不挡你干活。滚轮缩放、拖拽跨屏、全屏游戏自动隐藏、空闲时自动降帧省电，都是默认安排好的。拖到屏幕边缘，她会贴着边探出半个身子，不挡屏也不会跑丢；拖到任务栏边她会坐下，坐姿还会轮换。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/edge-cling.gif" width="400" alt="贴边：拖到屏幕边缘后贴着边缘探头">
  <br>
  <sub>贴边：拖到屏幕边缘，贴着边探出半个身子</sub>
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/sit-on-taskbar.gif" width="400" alt="坐姿：拖到任务栏边坐下并轮换坐姿">
  <br>
  <sub>坐姿：拖到任务栏边坐下，坐姿还会轮换</sub>
</p>

### 主动搭话：你不开口，她也会开口

集成 DSH 插件 dsh-speak-up，她会在合适的时候自己找话说：掷骰本地计算、不花 token，配合峰谷命中线、安静时段（默认凌晨 1~8 点不打扰）、冷却和连败加成，尽量不烦你。想调参数，到「AI能力设置 → 主动搭话 → 设置」：启用开关、掷骰间隔、命中线、安静时段、触发文案、结合历史概率、语音回复都能改，还能「演练一次」或「真发一次」看看效果。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/settings-ai.png" width="400" alt="主动搭话设置：触发间隔、峰谷命中率、冷却时间、安静时段、触发文案、结合历史概率与语音回复">
  <br>
  <sub>主动搭话设置：间隔、峰谷命中率、安静时段与历史概率</sub>
</p>

### 微信：换个地方继续聊

把AI模式配置设为 DSH 智能体后扫码绑定微信，就能在微信里和她聊天；聊天记录会镜像回本地历史，消息可以提醒。你在微信里发消息，桌面的她会弹出「微信消息：…」的气泡并作出反应；微信里的 Starry 也有自己的头像卡片。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/wechat-avatar-card.png" width="330" alt="微信里的 Starry 头像卡片">
  <br>
  <sub>微信头像卡片：微信里的 Starry</sub>
</p>

主动搭话同样会推送到微信——你在外面，她照样找得到你。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/wechat-chat.jpg" width="300" alt="微信聊天记录：Starry 在微信里聊天气、查余额并主动问候">
  <br>
  <sub>微信聊天：聊天气、查余额，冷的时候还会主动问候</sub>
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/wechat-pet-reaction.png" width="360" alt="微信消息到达时桌宠弹出消息提示并作出反应">
  <br>
  <sub>桌宠反应：收到微信消息时弹出提示并作出回应</sub>
</p>

### 记忆：她会记住你

她会记住你的偏好、重要的事和你们聊过的规则，下次对话自动带上。想看看她记了什么，到「设置 → Agent设置 → 长期记忆 → 管理」：每条都做成独立卡片，可以逐条删除或新增，改完立刻生效，新建会话也会带上最新记忆。

### 技能：教她一套新本事

右键桌宠打开主菜单 →「技能」，就能管理她会用的技能。面板里每个技能一张卡片，可以「新建」、导入 `.zip` 技能包、「打开目录」直接放文件，也可以「更改路径」换一个技能目录；每张卡片支持「使用」「编辑」「停用」和删除（内置技能只读，可停用）。点「使用」会跳到最近的对话并把 `/技能名 ` 预填进输入框；平时在输入框里打 `/` 也能随时挑技能，技能引用会像胶囊一样嵌在文字中间、可以放在任意位置。也可以直接在对话里让她把一个流程记成技能（卡片会标「对话创建」）。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/skill-manager.png" width="380" alt="技能管理面板：新建、导入、打开目录、更改路径，以及技能卡片上的使用、编辑、停用与删除">
  <br>
  <sub>技能管理：新建 / 导入技能包、启停、编辑与删除</sub>
</p>

### DSH 插件管理：按需开关智能体能力

在「设置 → Agent设置 → AI模式配置 → 配置」弹窗里切到「插件管理」页签，可以查看桌宠内置 DSH 运行时当前启用的配置包（bundles）和插件，并按需点击开关；默认只显示额外安装 / 新建的插件，点「显示内置」可以展开全部。改动只写入桌宠自己的 DSH profile（`dsh-home/profiles/sdk` 下的 `cordis.patch.yml` / `package.json`），不会碰全局 DSH 和微信配置；点「重启运行时生效」后按新配置重启。换成 OpenAI / 豆包 / 千问等第三方厂商后，工具、技能、长期记忆等插件能力照常可用。

---

## 选择一个合适的AI配置

| | DSH 智能体 | 本地直连 |
|---|---|---|
| 适合谁 | 想让她真正「动手做事」 | 只想好好聊天，配置越简单越好 |
| 能做什么 | 多步工具协作、联网查资料、读网页、看图、读写文件、跑命令、定时提醒、叫子代理帮忙、长会话自动压缩 | 普通对话、看图、情绪动作、长期记忆 |
| 怎么配 | 选服务商（DeepSeek / OpenAI / 豆包 / 千问 / 自定义），填 Key / 地址 / 模型；首次启用自动下载运行时 | 在「对话 API」里选服务商，填 Key / 地址 / 模型 |
| 模型 | DeepSeek / OpenAI / 豆包 / 千问 / 自定义兼容端点 | DeepSeek / OpenAI / 豆包 / 千问 / 自定义兼容端点 |
| 挂了怎么办 | 自动退回本地直连，聊天不中断 | 本身保底 |

几个小提醒：

- **DSH 的 Key 和「对话 API」的 Key 是两回事**：DSH 有自己独立的服务商下拉和 Key（DeepSeek / OpenAI / 豆包 / 千问 / 自定义兼容端点），与本地直连的「对话 API」互不覆盖，两边可以各用各的厂商与模型。第三方厂商走 OpenAI 兼容协议，自定义地址填到 `/v1` 一级；深度思考档位目前只对 DeepSeek 官方适配器生效。
- **DSH 设置面板 → 插件管理里大多是官方运行时自带的插件**，不是你漏装了什么；额外安装的插件默认单独列出，内置插件点「显示内置」才展开。安全边界类插件（沙箱 / 权限）不建议关闭；主动搭话和微信不在那份列表里是正常的——它们走的是各自独立的通路。
- **微信远程聊天依赖 DSH 智能体（AI模式配置）**；关掉DSH后，微信远处聊天的功能就不会启动，可以根据自己的需求灵活配置。
- 智能体默认拥有较宽的工具权限，执行命令、读写文件前会展示在过程卡片里；想收紧可以自己改配置。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/settings-other.png" width="330" alt="设置面板：远程聊天（微信）、桌宠模型、产出文件路径、对话存档路径、音效、全屏游戏时隐藏、开机自启动">
  <br>
  <sub>设置面板：桌宠模型、文件路径、音效与开机自启</sub>
</p>

---

## 动作、外观与声音

外形、动作和声音都可以换成你喜欢的：

- **自定义 VRM 模型**：在「设置 → 其他 → 桌宠模型」点「导入…」，选自己的 VRM 模型（支持 VRM 0.x / 1.0）即可换装，也能随时「恢复内置模型」；Q 版比例、弹簧骨骼、表情 blendshape 和口型同步都会继续生效。
- **情绪动作**：在「AI能力设置 → 对话行为 → 情绪动作」开启后，回复带着情绪时，她会按开心、难过、生气、惊讶、思考等情绪自动换上对应的身体动作；关掉后只保留面部表情。
- **动作库**：在「开发者选项 → 动作库」里，9 种情绪各自用什么动作、闲置时轮播哪些姿势、贴栏坐姿怎么轮换都能自己安排；支持查看、试播、导入新的动作包和删除不喜欢的动作。
- **语音与音效**：语音识别支持火山流式识别，本地 whisper 可自动回退；合成音色可选 DeepSeek / 火山 / 本地，也可以完全静音。

不需要的时候，设置面板底部可以最小化到托盘或直接退出。

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/custom-motion.gif" width="340" alt="自定义动作：在动作调试里试播动作，桌宠做出对应姿态">
  <br>
  <sub>自定义动作：在动作调试里试播和更换动作</sub>
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/Origami-hui/starry-deskpet/main/docs/images/exit-to-tray.gif" width="360" alt="退出：在设置面板点击退出后桌宠收起">
  <br>
  <sub>退出：从设置面板最小化到托盘或退出程序</sub>
</p>

---

## 你可能想知道

- **支持哪些系统？** 目前只有 Windows 10 / 11 x64。透明窗口、点击穿透、托盘、全局热键、贴栏坐姿都依赖 Windows 特性。
- **第一次启动为什么要下载？** 智能体运行时约 85 MB（解压约 150 MB），从官方源下载并校验，只下一次，之后离线可用；不用智能体就不会下载。
- **微信为什么扫不了码？** 先确认「AI模式配置」是 DSH 智能体，再进「远程聊天（微信）」绑定；关闭时微信功能不可用。
- **她会把我的 Key 传出去吗？** 不会。凭据只存在本机用户目录的配置里，仓库和安装包都不含任何 Key。
- **想让她少花钱？** 主动搭话的掷骰在本地完成，不消耗 token；语音识别也可以在本地跑。
- **更新会丢设置吗？** 不会。设置、会话、记忆都在用户目录，程序目录只放程序本身。

---

## 参考项目

本项目是在多个开源项目的基础上改造而来，其中 **[Mate Engine](https://github.com/shinyflvre/Mate-Engine)** 是最主要的起点：动作资产、动画状态机与桌宠底层架构都参考自它。

| 项目 | 许可 | 在本项目中的角色 |
|---|---|---|
| [Mate Engine](https://github.com/shinyflvre/Mate-Engine) | GNU AGPL v3 & MatePro v2（混合）；默认角色归 Yorshka Shop 所有 | **核心基础参考**：主要动作资产、动画状态机与桌宠底层架构（透明置顶、点击穿透、窗口 / 任务栏坐姿、头部与视线跟随、摸头互动、贴栏等桌面交互机制） |
| [SurfCore](https://github.com/Mieksido/surfcore) | MIT | **核心设计参考**：人格 / 会遗忘的记忆 / 作息 / 主动搭话 / 桌宠 API 的机制；代码未直接搬入 |
| [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) | MIT | **AI模式配置**：SDK runtime 作为默认后端，按需下载，不随包分发 |
| [dsh-speak-up](https://github.com/Yuuyuko-uu/dsh-speak-up) | Yuuyuko-uu 插件许可 1.2 | **主动搭话设计参考**：掷骰 / 峰谷命中线 / 安静时段 / 冷却；现已由桌宠自己实现 |
| [dsh-im](https://github.com/xmanrui/dsh-im) | MIT | **微信远程聊天**：作为 web profile 模板随包提供，首次使用时解压 |
| [UniVRM / UniGLTF](https://github.com/vrm-c/UniVRM) | MIT | VRM 0.x / 1.0 加载、表情、弹簧骨骼与 glTF 解析 |
| [MToon](https://github.com/vrm-c/UniVRM/tree/master/Assets/VRM/Shaders/MToon) | MIT | VRM 卡通材质 |
| [UniWindowController](https://github.com/kirurobo/UniWindowController) | MIT | 透明窗口与鼠标交互的 Win32 基础 |
| [StandaloneFileBrowser](https://github.com/gkngkc/UnityStandaloneFileBrowser) | MIT | 原生文件选择对话框 |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) | MIT | 配置、会话与 JSON-RPC 序列化 |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) | MIT | 离线语音识别 |
| [zstd](https://github.com/facebook/zstd) | BSD-3-Clause / GPLv2 双许可 | DSH 会话日志解压 |
| TextMeshPro | Unity 官方包 | UI 文本排版与 Markdown 渲染 |
| KAWAII ANIMATIONS 100 / Starry VRM 模型 | 归各自权利人所有 | 动作与角色素材，授权请自行确认 |

> 本项目以 MIT 许可证发布，详见 [LICENSE](LICENSE)。第三方代码、动作与角色素材仍归各自作者所有、按各自许可使用，对外分发前请确认相关素材的授权。感谢上述开源项目的作者与社区，以及所有为桌宠提供灵感与素材的创作者。

---

<p align="center"><i>「今天也要好好陪你。」—— Starry</i></p>
