# KAWAII ANIMATIONS 100 动画素材导入清单与情绪映射

> 导入时间：2026-12-17
> 来源：`E:/baidupan/Ani_0047_卡哇伊少女动画包KAWAII ANIMATIONS 100/KAWAII ANIMATIONS 100 v1.10.3.unitypackage`
> 导入目标：`Assets/Pet/Animations/IMPORT_ANIM/KAWAII_ANIMATIONS_100/`

## 一、导入结果（Unity 实测）

| 指标 | 数值 |
|---|---|
| FBX 文件 | 446 |
| 动画 clip | 445（唯一无 clip 的是包自带的 `DummyDoll.FBX` 空模型，不影响） |
| 骨架类型 | 446/446 全部 Humanoid（`animationType: 3`） |
| 导入错误 | 0 |
| 占用体积 | 约 403 MB |

两个版本（v1.10.1 / v1.10.3）的 446 个 FBX 文件名完全一致，v1.10.3 只是多了子目录分类，故采用 v1.10.3。每个 FBX 都保留了作者配置的 `.meta`（Humanoid rig + clip 定义），可直接用项目的 `Pet tools / Convert FBX to Animation Bundle` 转成 `.anim` / `.bundle`。

## 二、素材分类清单（按子目录）

| 分类 | 数量 | 说明 |
|---|---|---|
| `Idle`（待机/情绪） | 54 | 核心情绪动作：Shy、Angry、Laugh、Surprised、Cry、Cheer、WavePose 等 |
| `Sit`（坐姿） | 41 | 坐、坐切换、坐姿变体 |
| `Locomotion/Walk` | 40 | 走（前/后/左/右、起停、转向） |
| `Locomotion/Run` | 37 | 跑（含起停、转向） |
| `Combat`（战斗） | 31 | 徒手/重剑/单手剑连击、魔法、受击 |
| `Speak`（说话） | 30 | **10 种说话风格 × Start/Loop/End 三段** |
| `Action`（动作） | 30 | 冲刺、跳跃、游泳、急停、死亡、飞行 |
| `Sleep`（睡眠） | 24 | 睡姿、入睡/醒来 |
| `Locomotion/Crawling` | 19 | 爬行 |
| `Idle/Idle_Sit` | 19 | 坐待机 |
| `Locomotion/Lantern` | 19 | 提灯移动 |
| `StickToTheWall` | 17 | 贴墙 |
| `StickToTheWall/Lantern_StickToTheWall` | 17 | 贴墙提灯 |
| `Idle/Idle_Dance` | 16 | 舞蹈 |
| `Idle/Idle_Pair` | 14 | 双人动作 |
| `Locomotion/Turn` | 12 | 转身 |
| `Idle/Idle_Sing` | 12 | 唱歌 |
| `Locomotion/Skipping` | 8 | 蹦跳 |
| `Sit/TransitionFromStandingPose` | 3 | 站↔坐过渡 |
| `Sleep/TransitionFromStandingPose` | 2 | 站↔睡过渡 |
| 根目录 | 1 | `DummyDoll.FBX`（无 clip，空模型） |

## 三、说话时的情绪表达——可用动作

桌宠在**回复说话**时，情绪链路是：大模型通过 `set_emotion` 工具输出情绪 → `PetEmotionRouter` 驱动 blendshape 表情 + Animator 触发器动作。项目原生支持 6 种情绪：`happy / sad / surprised / thinking / angry / neutral`。

这批素材里有两类可直接用于"说话时情绪表达"：

### A. 说话动作（Speak）——按情绪选说话风格

每种说话风格都是 `Start → Loop → End` 三段式，Loop 段约 5 秒，可与流式回复的持续时间对齐，非常适合边说边做口型/手势：

| 说话风格 | 适用情绪/语境 |
|---|---|
| `Speak01_Normal` | 中性 neutral，普通回答 |
| `Speak02_Explaining` | thinking，解释/说明 |
| `Speak03_Excited` | happy，兴奋/开心 |
| 其余 Speak04~10 | 见目录（含更多语气变体，可按需扩充映射） |

### B. 情绪动作（Idle）——直接对应 6 种情绪

| 项目情绪 | 推荐动作（Idle 目录） | 说明 |
|---|---|---|
| happy | `@KA_Idle28_Laugh`、`@KA_Idle36_Yay`、`@KA_Idle66_JumpForJoy`、`@KA_Idle25_Cheers`、`@KA_Idle74_Cheer` | 大笑/欢呼/开心跳 |
| sad | `@KA_Idle38_Cry`、`@KA_Idle67_FeelDown` | 哭/沮丧 |
| angry | `@KA_Idle27_Angry`、`@KA_Idle42_Taunt` | 生气/挑衅 |
| surprised | `@KA_Idle29_Surprised`、`@KA_Idle68_Surprise`、`@KA_Idle69_Surprise2` | 惊讶 |
| thinking | `@KA_Idle08_ComeUpWithAnIdea`、`@KA_Idle04_LookAtFeet` | 想到主意/低头思索 |
| neutral | `@KA_Idle01_breathing`、`@KA_Idle16_WaveHands`、`@KA_Idle44_GreetingBow`、`@KA_Idle45_WaveHandSlightly` | 呼吸/挥手/鞠躬 |

### C. 额外可玩的高表现力动作（可用 `play_motion` 指定触发）

- 害羞/傲娇：`@KA_Idle18_Shy`、`@KA_Idle19_ShyRefusal`、`@KA_Idle37_Tsundere`、`@KA_Idle41_CuteShyPose`
- 可爱姿势：`@KA_Idle39_CuteArmUp`、`@KA_Idle71_CatPose`、`@KA_Idle73_IdolPose`、`@KA_Idle76_MotivatedPose`
- 舞蹈：`Idle/Idle_Dance` 下 16 个，以及 `@KA_Idle13_Dance01`、`@KA_Idle14_Dance02`、`@KA_Idle23_Dance03`、`@KA_Idle24_Dance04`
- 特技：`@KA_Idle54_CartwheelAndBackHandspring`、`@KA_Idle55_Backflip`、`@KA_Idle56_Handstand`
- 夸赞/肯定：`@KA_Idle65_ThumbsUp`

## 四、.anim / .bundle 转换结果（2026-12-17 完成）

已用批量工具链把整批 FBX 全部转换，Unity 实测：

| 产物 | 位置 | 数量 | 体积 |
|---|---|---|---|
| `.anim` | `Assets/Pet/Animations/Dev/KAWAII_ANIMATIONS_100/` | 445 | 约 2.1 GB |
| `.bundle` | `<项目根>/DevAnimBundles/KAWAII_ANIMATIONS_100/` | 445 | 约 144 MB |

- 445 个 clip 全部 Humanoid（`rig=Human`），无覆盖、无缺失、无构建失败；唯一跳过的是无动画的 `DummyDoll.FBX`。
- 运行时校验：抽查 5 个 bundle（Laugh/Angry/Cry/ComeUpWithAnIdea/Speak03_Excited_Loop），全部用 `AssetBundle.LoadFromFile` 成功加载出 clip，`humanoid=True`、`legacy=False`——可以直接在桌宠 VRM 骨架上重定向播放。
- bundle 文件名格式为 `<fbx名>_<clip名>.bundle`（如 `@ka_idle28_laugh_ka_idle28_laugh.bundle`），因为 clip 名与 FBX 名一致时工具未折叠成单段；名字略长但功能正常。
- bundle 放在项目磁盘目录（非 StreamingAssets），供设置面板「开发者选项 → 动作调试」从磁盘选择加载；不随游戏包发布。

批量命令（可复现）：

```
Unity.exe -batchmode -quit -nographics -projectPath <root> \
  -executeMethod FbxAnimExtractor.BatchConvert \
  -fbxDir "Assets/Pet/Animations/IMPORT_ANIM/KAWAII_ANIMATIONS_100" \
  -animOut "Assets/Pet/Animations/Dev/KAWAII_ANIMATIONS_100" \
  -bundleOut "DevAnimBundles/KAWAII_ANIMATIONS_100"
```

## 五、情绪路由接入（2026-12-17 完成）

已把 bundle 接入情绪路由，桌宠回复时会**按情绪自动播放对应身体动作**（与面部表情同时发生）。改动如下：

| 文件 | 改动 |
|---|---|
| `Assets/StreamingAssets/pet-animations/`（新） | 放入 16 个情绪 bundle（约 8.7MB），随包发布，运行时从这里加载 |
| `Assets/Pet/Scripts/Harness/EmotionMotionPlayer.cs`（新） | 从配置读取情绪→bundle 映射（首次启动seed出厂表）、加载缓存、`AnimatorOverrideController` 替换 `CUSTOM_DANCE` + `isCustomDancing`、**循环播放至 TTS 语音结束再恢复**、与跳舞/手动调试互斥；新增 `PlayBundle` 供调试面板按 bundle 名试播 |
| `Assets/Pet/Scripts/UI/PetHUD.cs` | 创建播放器并订阅 `chat.OnMood`，情绪事件同时驱动表情与动作；把 `PetVoicePlayer` 绑定给动作播放器，TTS 开启时动作跟随说话时长 |
| `Assets/Pet/Scripts/TTS/PetVoicePlayer.cs` | 新增语音生命周期状态 `HasSpeechInFlight`（合成/播放期间为真，播完/失败/取消变假），供动作播放器判断说话是否结束 |
| `Assets/Pet/Scripts/LLM/PetConfig.cs` | `InteractionConfig` 新增 `emotionMotion` 开关与 `emotionMotionMaxSeconds` 时长上限；新增 `motionLibrary`（`MotionLibraryConfig` → `MoodMotionEntry`），首次启动从出厂映射 seed，之后由调试面板维护 |
| `Assets/Pet/Scripts/UI/PetSettingsPanel.cs` | 对话设置区新增「情绪动作」开关；开发者选项新增「情绪动作库 → 打开…」入口 |
| `Assets/Pet/Scripts/UI/PetMotionLibraryEditor.cs`（新） | 情绪动作库调试弹窗：切换情绪、查看绑定列表、播放/停止、上传 bundle 到 StreamingAssets 并入库、删除列表项、复用已有未绑定 bundle |

### 情绪 → 动作映射

| 情绪 | 随机候选动作 |
|---|---|
| happy / joy | Laugh、Yay、JumpForJoy |
| sad / sorrow | Cry、FeelDown |
| angry | Angry、Taunt |
| surprised / fun | Surprised |
| thinking | ComeUpWithAnIdea、LookAtFeet |
| neutral | Breathing、WaveHands、GreetingBow |

每次回复按情绪随机选一个候选，避免重复单调。**动作会循环播放，直到本次 TTS 语音说完才恢复 idle**（含合成等待时间，靠 `PetVoicePlayer.HasSpeechInFlight` 判断）。TTS 关闭、合成失败或本轮无文本时会兜底为固定时长（clip 长度，可用 `emotionMotionMaxSeconds` 设上限）；用户手动调试动作或正式跳舞时不抢占。

**验证**：batchmode 实测 16/16 情绪 bundle 均能从 `Application.streamingAssetsPath/pet-animations/` 加载出 Humanoid clip（`humanoid=True`）；编译无 CS 错误，构建成功。

## 六、后续可选项

- ~~Speak 说话三段式（Start/Loop/End）接到 TTS 起止事件~~ — 已实现：情绪动作在说话期间循环播放，说完即停（见上文）。
- 需要管理情绪动作时，打开设置 → 开发者选项 →「情绪动作库 → 打开…」：
  - 顶部下拉切换 happy / joy / sad / sorrow / angry / surprised / fun / thinking / neutral，列表即时显示该情绪当前绑定的 bundle；
  - 每行「播放」按 clip 长度试播（不依赖 TTS 开关），「停止」恢复 idle；
  - 「添加 bundle…」可多选 `.bundle`，校验其含 AnimationClip 后复制到 `StreamingAssets/pet-animations/` 并加入当前情绪；底部还可把已随包但未绑定的 bundle「加入」当前情绪；
  - 「删除」只从配置列表移除，不删除磁盘上的 `.bundle` 文件，可随时重新加入或绑定到别的情绪；
  - 所有改动立即写入 `pet-config.json` 的 `motionLibrary` 并同步给运行中的 `EmotionMotionPlayer`，无需重启。

> 注意：`.anim` 目录是编辑器侧中间产物与二次导出源；玩家程序只读取 StreamingAssets 下的 bundle（无需 FBX importer）。
