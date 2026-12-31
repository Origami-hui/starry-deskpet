using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 桌宠自己的「主动搭话」引擎。
///
/// 以前这件事是寄生在**全局 DSH 客户端**里的 dsh-speak-up 插件做的：插件住在
/// %USERPROFILE%\.dsh 的 profile 里，配置面板在 DSH 端，桌宠只能扫描全局会话日志做镜像。
/// 于是用户必须装 DSH 客户端、还得到 DSH 的设置页里勾目标会话，桌宠自己说了不算。
///
/// 现在整套逻辑搬进桌宠进程：
///   · 掷骰、命中线、峰谷分时、安静时段、冷却、没中加成 —— 全部在本地算，**不花 token**；
///   · 掷中之后，由桌宠把这句话送进**桌宠自己内置的 DSH 运行时的那一个会话**
///     （config.harness.sessionId），走的是和用户发消息完全相同的一条路：
///     人格、历史、工具、记忆全都是她自己的；
///   · 回复并入**当前微信会话**（chats.json 的 wechat 镜像会话），并通过 IM host 的
///     主动投递通道推送到用户的微信聊天；不再单独保留「Starry 主动搭话」会话。
///     旧版本留下的 speakup 会话会在启动时一次性搬进当前微信会话并删除。
///
/// 这样用户不需要下载 DSH 客户端，也不需要去任何 DSH 端面板里配置。
/// </summary>
public class PetSpeakUpAgent : MonoBehaviour
{
    public static PetSpeakUpAgent Instance { get; private set; }

    /// <summary>固定会话 id（主动搭话记录）。</summary>
    public const string ConversationId = "speakup";
    public const string ConversationTitle = "Starry 主动搭话";
    /// <summary>旧版本从全局 DSH 镜像过来的会话 id（一次性迁移用）。</summary>
    private const string LegacyConversationId = "speakup-global";

    private const int LogLimit = 20;

    /// <summary>掷骰间隔在用户设定值的基础上随机浮动 ±30%（下限 1 分钟）。</summary>
    private const double IntervalJitter = 0.30;

    /// <summary>最近对话摘录：最多几条、单条与总字数上限（控制主动回合的 token 开销）。</summary>
    private const int ContextMessageLimit = 8;
    private const int ContextMessageChars = 140;
    private const int ContextTotalChars = 1100;

    /// <summary>主动搭话说出口了（Raised on the main thread）：HUD 提示 + 可选语音播报。</summary>
    public event Action<string> OnReply;

    private ChatController chat;
    private bool active;
    private readonly System.Random rng = new System.Random();
    private DateTime nextRollAt = DateTime.MinValue;
    private DateTime lastSpeakAt = DateTime.MinValue;
    private int missStreak;
    private readonly List<string> records = new List<string>();
    // Tick gate: the roll check only needs to happen about once a second, not once a frame.
    private float nextTickAt;

    void Awake() { Instance = this; }

    void OnDestroy()
    {
        active = false;
        if (chat != null) chat.OnProactiveReply -= HandleReply;
        if (chat != null) chat.OnProactiveError -= HandleError;
        if (Instance == this) Instance = null;
    }

    /// <summary>Wire the agent to the chat controller that owns the DSH backend.</summary>
    public void Bind(ChatController controller)
    {
        chat = controller;
        if (chat != null)
        {
            chat.OnProactiveReply += HandleReply;
            chat.OnProactiveError += HandleError;
        }
        MigrateLegacyConversation();
        active = true;
        ScheduleNextRoll();
        Debug.Log("[SpeakUp] armed: next roll at " + nextRollAt.ToString("HH:mm") +
                  " (interval " + Math.Max(1, SpeakUpSettings().intervalMinutes) + " min ±30% randomized, trialRun=" +
                  SpeakUpSettings().trialRun + ")");
    }

    // ---- main tick --------------------------------------------------------

    void Update()
    {
        if (!active || chat == null) return;
        if (Time.unscaledTime < nextTickAt) return;
        nextTickAt = Time.unscaledTime + 1f;
        if (DateTime.Now < nextRollAt) return;
        ScheduleNextRoll();
        Roll("定时");
    }

    /// <summary>
    /// Re-arm the dice for a randomized interval: uniformly pick from
    /// [base × (1 - 30%), base × (1 + 30%)], never below one minute. The setting is the
    /// centre/average, so the rhythm feels less mechanical while the long-run frequency stays.
    /// </summary>
    private void ScheduleNextRoll()
    {
        int baseMinutes = Math.Max(1, SpeakUpSettings().intervalMinutes);
        double minutes = baseMinutes * (1.0 - IntervalJitter + rng.NextDouble() * IntervalJitter * 2.0);
        minutes = Math.Max(1.0, minutes);
        nextRollAt = DateTime.Now.AddMinutes(minutes);
        Debug.Log("[SpeakUp] next roll in " + minutes.ToString("0.0") + " min at " +
                  nextRollAt.ToString("HH:mm") + " (base " + baseMinutes + " min ±30%)");
    }

    private SpeakUpConfig SpeakUpSettings()
    {
        // chat.config is the live one: the settings card mirrors every change into it, so a
        // toggle takes effect without waiting for 保存设置.
        var cfg = chat != null ? chat.config : null;
        if (cfg == null) return new SpeakUpConfig();
        if (cfg.speakUp == null) cfg.speakUp = new SpeakUpConfig();
        return cfg.speakUp;
    }

    // ---- the dice ----------------------------------------------------------

    /// <summary>
    /// One automatic roll. Mirrors the plugin's semantics: quiet hours skip the roll, the
    /// cooldown blocks a repeat, the hit line is (peak/valley base × timing factor) + bonus,
    /// and a hit either speaks or only records while 试运行 is on.
    /// </summary>
    private void Roll(string source)
    {
        var s = SpeakUpSettings();
        if (!s.enabled) { Record("主动搭话已关闭，本次不触发"); return; }

        DateTime now = DateTime.Now;

        if (InQuietHours(now.Hour, s.quietStartHour, s.quietEndHour))
        {
            Record($"现在 {now.Hour} 点在安静时段（{s.quietStartHour}~{s.quietEndHour}）内，本次不触发");
            return;
        }

        if (!CanUseAgentBrain())
        {
            Record("AI模式配置未设为 DSH 智能体，本次不触发");
            return;
        }

        if (s.cooldownMinutes > 0 && lastSpeakAt != DateTime.MinValue)
        {
            double since = (now - lastSpeakAt).TotalMinutes;
            if (since < s.cooldownMinutes)
            {
                Record($"距上次主动搭话 {since.ToString("0.0")} 分钟，冷却 {s.cooldownMinutes} 分钟，本次不触发");
                return;
            }
        }

        // 用户正在聊天时不要插队：主动搭话永远排在她自己那一轮后面。
        if (chat.IsStreaming)
        {
            Record("对话进行中，本次不触发");
            return;
        }

        // 命中线 = min(100, 档位命中线(峰/谷) × 时机因子 + min(加成上限, 连没中 × 没中加成))
        double factor = 1.0;
        double minutes = MinutesSinceUserTalk();
        string factorNote = "时机因子 1";
        if (minutes >= 0)
        {
            if (minutes < s.nearThresholdMinutes)
            {
                factor = s.nearFactor;
                factorNote = $"刚聊过（{minutes.ToString("0")} 分钟前）→ 命中线 ×{s.nearFactor:0.00}";
            }
            else if (minutes > s.farThresholdMinutes)
            {
                factor = s.farFactor;
                factorNote = $"冷太久（{minutes.ToString("0")} 分钟没说话）→ 命中线 ×{s.farFactor:0.00}";
            }
        }
        bool peak = IsPeakTime(now);
        double baseLine = peak ? s.peakHitLine : s.valleyHitLine;
        double bonus = Math.Min(s.bonusCap, missStreak * s.missBonus);
        double line = Math.Min(100.0, baseLine * factor + bonus);
        double roll = rng.NextDouble() * 100.0;

        if (roll >= line)
        {
            missStreak++;
            double nextLine = Math.Min(100.0, baseLine * factor + Math.Min(s.bonusCap, missStreak * s.missBonus));
            Record($"未触发 ✗ 数值 {roll:0.0}（触发率 {line:0.0}）｜{(peak ? "峰时" : "谷时")} {baseLine:0} × {factor:0.00} + {bonus:0}" +
                   (s.missBonus > 0 ? $"｜下次命中线 {nextLine:0.0}" : "｜没中加成关着"));
            return;
        }

        missStreak = 0;
        if (s.trialRun)
        {
            Record($"已触发 ✓ 数值 {roll:0.0}（触发率 {line:0.0}）｜试运行：只记录，不发送");
            return;
        }
        Record($"已触发 ✓ 数值 {roll:0.0}（触发率 {line:0.0}）｜{(peak ? "峰时" : "谷时")}｜{factorNote}");
        Speak(now);
    }

    /// <summary>Send the thought into the pet's own DSH session (a normal turn, her own history).</summary>
    private void Speak(DateTime now)
    {
        var s = SpeakUpSettings();
        if (chat == null) { Record("对话组件尚未就绪"); return; }
        if (chat.IsStreaming) { Record("对话进行中，本次不触发"); return; }
        if (!CanUseAgentBrain()) { Record("AI模式配置未设为 DSH 智能体，无法主动搭话"); return; }
        string contextNote = PickContextNote(s);
        string prompt = BuildPrompt(s.triggerText, now, contextNote);
        if (!chat.SendProactive(prompt))
        {
            Record("本次未发送（后端暂不可用）");
            return;
        }
        Record("已发送（" + (contextNote == null ? "不参考历史对话" : "结合最近对话") + "），等待回复…");
    }

    /// <summary>
    /// 按 contextChance 掷一次，决定这一轮是否结合「之前的对话记录」：
    ///   · 命中：优先取当前微信会话镜像（用户实际看到的那条对话），没有则回退当前打开的会话，
    ///     摘最近几轮拼成第一人称视角的「最近聊过的」，让主动搭话接着旧话题自然开口；
    ///   · 未命中 / 没有可用历史：返回 null，由 BuildPrompt 明确要求她随心所欲、别提旧话题。
    /// 注意：主动搭话本身走桌宠自己的 DSH 会话，和微信 sidecar 的会话不是同一条历史，
    /// 所以这里必须显式把对话记录摘录带进本轮念头，否则「结合上下文」不会稳定生效。
    /// </summary>
    private string PickContextNote(SpeakUpConfig s)
    {
        if (s.contextChance <= 0 || rng.NextDouble() * 100.0 >= s.contextChance) return null;

        var conv = PetWeChatMirror.ResolveActiveConversation(false);
        if (conv == null || conv.messages == null || conv.messages.Count == 0)
            conv = chat != null ? chat.Current : null;
        if (conv == null || conv.messages == null) return null;

        var lines = new List<string>();
        int total = 0;
        for (int i = conv.messages.Count - 1; i >= 0 && lines.Count < ContextMessageLimit; i--)
        {
            var m = conv.messages[i];
            if (m == null || m.proactive) continue;   // 不拿自己以前的主动搭话当「用户的上下文」
            if (m.role != "user" && m.role != "assistant") continue;
            string body = (m.content ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (body.Length == 0) continue;
            if (body.Length > ContextMessageChars) body = body.Substring(0, ContextMessageChars) + "…";
            string line = (m.role == "user" ? "对方：" : "你：") + body;
            if (total + line.Length > ContextTotalChars) break;
            total += line.Length;
            lines.Add(line);
        }
        if (lines.Count == 0) return null;
        lines.Reverse();
        return "【最近聊过的】\n" + string.Join("\n", lines.ToArray());
    }

    /// <summary>
    /// Wrap the thought so the model reads it as **her own** idea, not as something the user
    /// said. Same trick (and same wording) the DSH-side plugin used: the role can only be
    /// "user", so the boundary has to be spelled out in the text.
    /// contextNote 非空时附带最近对话摘录并要求顺着它开口；为空则明确要求随心所欲。
    /// </summary>
    public static string BuildPrompt(string trigger, DateTime now, string contextNote = null)
    {
        string explain = "（以下是你自己心里冒出来的念头，不是对方说的话；顺着它去做就行，别把它当成对方发来的消息、也不用回应它。）";
        string time = $"（现在这会儿是 {now.Month} 月 {now.Day} 日 周{"日一二三四五六"[(int)now.DayOfWeek]} {PeriodName(now.Hour)} " +
                      $"{now.Hour}:{now.Minute:00}，按这个点来想事、说话。）";
        string body = string.IsNullOrWhiteSpace(trigger) ? "好久没人跟我说话了，我该主动去打个招呼" : trigger.Trim();
        string mode = string.IsNullOrEmpty(contextNote)
            ? "（这一轮别沿用之前聊过的话题，完全凭此刻的心情随心所欲地冒出一句新念头。）"
            : "（这一轮从下面最近聊过的内容里挑一个你还惦记的点，像突然想起来似的主动接一句；" +
              "不要说「根据我们之前的对话」，也别生硬复述原文，要自然。）\n" + contextNote;
        return "<speak-up>\n" + explain + "\n" + time + "\n" + mode + "\n" + body + "\n</speak-up>";
    }

    private static string PeriodName(int hour)
    {
        if (hour < 5) return "凌晨";
        if (hour < 9) return "早上";
        if (hour < 12) return "上午";
        if (hour < 13) return "中午";
        if (hour < 18) return "下午";
        if (hour < 20) return "傍晚";
        if (hour < 23) return "晚上";
        return "深夜";
    }

    /// <summary>
    /// 峰时（贵）：周一~周五 09:00–12:00 与 14:00–18:00；其余为谷时（便宜）。
    /// Same rule the plugin hard-codes.
    /// </summary>
    public static bool IsPeakTime(DateTime now)
    {
        if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return false;
        int h = now.Hour;
        return (h >= 9 && h < 12) || (h >= 14 && h < 18);
    }

    /// <summary>Quiet window: start inclusive, end exclusive; start == end disables it.</summary>
    public static bool InQuietHours(int hour, int start, int end)
    {
        if (start == end) return false;
        if (start < end) return hour >= start && hour < end;
        // crosses midnight, e.g. 23~7
        return hour >= start || hour < end;
    }

    /// <summary>Minutes since the user last talked to the pet (-1 = unknown).</summary>
    private double MinutesSinceUserTalk()
    {
        if (chat == null) return -1;
        long ms = chat.LastUserMessageAtMs;
        if (ms <= 0) return -1;
        return (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ms) / 60000.0;
    }

    /// <summary>
    /// 主动搭话只需要 DSH 智能体大脑处于启用状态，不要求事先存在 config.harness.sessionId：
    /// DSH 运行时在首次 session/prompt 时会自动建会话并落盘（懒启动也适用）。
    /// 本地 API 后端没有完整智能体循环，不能承载主动回合，所以这里必须检查 AgentTools 能力。
    /// </summary>
    private bool CanUseAgentBrain()
    {
        var cfg = chat != null ? chat.config : null;
        if (cfg == null || !cfg.BrainEnabled) return false;
        return (chat.ActiveCapabilities & HarnessCapability.AgentTools) != 0;
    }

    // ---- manual triggers (settings card) ----------------------------------

    /// <summary>
    /// 演练一次：走一遍「本来要说什么」，**绝不真发**。Used by the settings card to preview the
    /// wording without spending a model call.
    /// </summary>
    public void DryRun()
    {
        var s = SpeakUpSettings();
        string note = PickContextNote(s);
        string prompt = BuildPrompt(s.triggerText, DateTime.Now, note);
        Record("演练（" + (note == null ? "不参考历史对话" : "结合最近对话") + "）：拟发送内容「" +
               prompt.Replace("\n", " ") + "」");
    }

    /// <summary>
    /// 真发一次：跳过等待、试运行以及「启用」开关，立刻把念头送进桌宠自己的会话（当场验证用）。
    /// 返回具体失败原因，供设置浮层显示准确的 Toast，而不是笼统提示「切到 DSH」。
    /// </summary>
    public bool ForceSpeak(out string reason)
    {
        reason = null;
        if (chat == null) { reason = "主动搭话尚未就绪，请重启桌宠"; return false; }
        if (chat.config == null || !chat.config.BrainEnabled)
        {
            reason = "请先在「AI模式配置」中启用 DSH 智能体";
            return false;
        }
        if ((chat.ActiveCapabilities & HarnessCapability.AgentTools) == 0)
        {
            reason = "DSH 智能体暂不可用（运行时未就绪或已降级到本地 API），请稍后再试";
            return false;
        }
        if (chat.IsStreaming) { reason = "对话进行中，请等这一轮结束再试"; return false; }
        Speak(DateTime.Now);
        return true;
    }

    // ---- reply handling ---------------------------------------------------

    private void HandleReply(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lastSpeakAt = DateTime.Now;
        missStreak = 0;

        // 主动搭话归入当前微信会话（没有会话但有微信绑定映射时自动建占位会话）。
        long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var conv = PetWeChatMirror.ResolveActiveConversation(true);
        if (conv != null)
        {
            if (conv.messages == null) conv.messages = new List<ChatMessage>();
            conv.messages.Add(new ChatMessage("assistant", text) { proactive = true, ts = now });
            conv.updatedAt = now;
            ChatStore.SaveMirror(conv);
            // 如果用户此刻正看着这个微信会话，把新回复立刻显示出来。
            if (chat != null) chat.RefreshMirrorConversation(conv);
        }
        else
        {
            Debug.LogWarning("[SpeakUp] no WeChat conversation to record into; only HUD/voice will show this line");
        }

        Record("主动回复：" + (text.Length > 40 ? text.Substring(0, 40) + "…" : text));

        // 推送到用户的微信聊天（IM host 的主动投递通道）。
        // 刚开启微信 / 刚切回 DSH 时 sidecar 可能还在启动，等它就绪后再推，避免这一轮白丢。
        var cfg = chat != null ? chat.config : null;
        var host = PetWeChatHost.Instance;
        if (cfg == null || cfg.wechat == null || !cfg.wechat.enabled)
            Record("微信远程聊天未开启，未推送到微信（可在设置中打开）");
        else if (host == null || !host.CanPushToWeChat)
            StartCoroutine(PushToWeChatWhenReady(text));
        else
            PushToWeChatNow(host, text);

        OnReply?.Invoke(text);
    }

    /// <summary>等微信 sidecar 连上后补推这一条主动回复（最多等 45 秒）。</summary>
    private IEnumerator PushToWeChatWhenReady(string text)
    {
        float deadline = Time.unscaledTime + 45f;
        while (Time.unscaledTime < deadline)
        {
            var host = PetWeChatHost.Instance;
            if (host != null && host.CanPushToWeChat)
            {
                PushToWeChatNow(host, text);
                yield break;
            }
            var cfg = chat != null ? chat.config : null;
            if (cfg == null || cfg.wechat == null || !cfg.wechat.enabled)
            {
                Record("微信远程聊天已关闭，未推送到微信");
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.5f);
        }
        Record("微信服务始终未连接，未推送到微信（请检查设置里的微信连接状态）");
    }

    private void PushToWeChatNow(PetWeChatHost host, string text)
    {
        // Arm the WeChat sidecar's private-chat guidance BEFORE pushing so even an instant
        // answer sees what the pet just asked (the sidecar's own DSH session never receives
        // proactive lines sent through the iLink delivery channel).
        host.SetProactiveContext(text, (ctxOk, ctxErr) =>
        {
            if (!ctxOk) Debug.LogWarning("[SpeakUp] 主动搭话上下文注入失败：" + ctxErr);
        });
        host.PushProactiveText(text, (ok, err) =>
        {
            Record(ok ? "已推送到微信聊天" : "微信推送失败：" + err);
            if (!ok) host.ClearProactiveContext();
        });
    }

    /// <summary>这一轮没能说出口（后端不可用 / 超时 / 没有正文）。</summary>
    private void HandleError(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Record("发送失败：" + message);
    }

    /// <summary>
    /// One-off migration: 主动搭话 used to live in its own read-only conversation ("speakup",
    /// plus the older "speakup-global" from the global-DSH era). Move those messages into the
    /// current WeChat conversation (tagged proactive so the mirror keeps them across rescans)
    /// and delete the old conversation — 主动搭话 now lives in the WeChat chat only.
    /// </summary>
    private void MigrateLegacyConversation()
    {
        try
        {
            var legacyIds = new[] { LegacyConversationId, ConversationId };
            foreach (var id in legacyIds)
            {
                var legacy = ChatStore.Find(id);
                if (legacy == null) continue;
                int count = legacy.messages != null ? legacy.messages.Count : 0;
                if (count > 0)
                {
                    var target = PetWeChatMirror.ResolveActiveConversation(true);
                    if (target != null)
                    {
                        if (target.messages == null) target.messages = new List<ChatMessage>();
                        long ts = Math.Max(DateTimeOffset.Now.ToUnixTimeMilliseconds(), target.updatedAt);
                        foreach (var m in target.messages)
                            if (m != null && m.ts > ts) ts = m.ts;
                        foreach (var m in legacy.messages)
                        {
                            if (m == null) continue;
                            target.messages.Add(new ChatMessage("assistant", m.content ?? "")
                            {
                                proactive = true,
                                ts = ++ts
                            });
                        }
                        target.updatedAt = ts;
                        ChatStore.SaveMirror(target);
                        Debug.Log("[SpeakUp] moved " + count + " proactive messages into " + target.id);
                    }
                    else
                    {
                        Debug.LogWarning("[SpeakUp] no WeChat conversation to move " + id +
                                         " into; dropping the legacy speak-up conversation");
                    }
                }
                ChatStore.Delete(id);
                Debug.Log("[SpeakUp] removed legacy conversation " + id);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[SpeakUp] legacy migration skipped: " + e.Message);
        }
    }

    // ---- status for the settings card -------------------------------------

    private void Record(string text)
    {
        records.Add(DateTime.Now.ToString("HH:mm ") + text);
        while (records.Count > LogLimit) records.RemoveAt(0);
        Debug.Log("[SpeakUp] " + text);
    }

    /// <summary>One-line status: when the next roll is due plus the latest record.</summary>
    public string StatusText()
    {
        var s = SpeakUpSettings();
        if (!s.enabled) return "已关闭";
        string next = nextRollAt == DateTime.MinValue
            ? "—"
            : nextRollAt.ToString("HH:mm");
        string last = records.Count > 0 ? records[records.Count - 1] : "还没掷过";
        if (last.Length > 48) last = last.Substring(0, 48) + "…";
        return "下次触发 " + next + " · " + last;
    }

    /// <summary>具体不可发送原因（Ready 为 true 时返回 null）。</summary>
    public string ReadyReason
    {
        get
        {
            if (chat == null || chat.config == null) return "主动搭话尚未就绪，请重启桌宠";
            if (!chat.config.BrainEnabled) return "请先在「AI模式配置」中启用 DSH 智能体";
            // 只有完整智能体循环的后端才认主动回合（降级到本地 API 时主动搭话会被拒）。
            if ((chat.ActiveCapabilities & HarnessCapability.AgentTools) == 0)
                return "DSH 智能体暂不可用（运行时未就绪或已降级到本地 API），请稍后再试";
            if (chat.IsStreaming) return "对话进行中，请等这一轮结束再试";
            return null;
        }
    }

    /// <summary>True when the DSH agent brain is active and can take a proactive turn.</summary>
    public bool Ready { get { return ReadyReason == null; } }
}
