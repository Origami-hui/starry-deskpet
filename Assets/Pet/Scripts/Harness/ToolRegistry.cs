using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Declarative, backend-agnostic registry of tools the pet exposes to its current brain.
///
/// ONE definition is projected into every transport that needs it:
///   - LocalBackend  -> OpenAI-compatible `tools` array in /chat/completions
///   - DSH MCP server -> MCP `tools/list` result (the server is spawned by PetDshRuntime)
///   - execution     -> a single <see cref="Execute"/> path emitting normalized HarnessEvents
///
/// Built-in tools are always present. Extra tools (future: installed MCP tools) are persisted in
/// PetConfig.tools and can be toggled from the DSH settings panel. Disabled built-ins are skipped
/// everywhere at once, which is what makes the whole thing manageable from one place.
/// </summary>
public static class ToolRegistry
{
    /// <summary>How a tool's result reaches the presentation layer.</summary>
    public enum Effect
    {
        Emotion,   // set_emotion -> TurnDoneEvent(mood) -> OnMood -> VRM blendshape + trigger
        Motion,    // play_motion -> ActionRequestedEvent("play_motion")
        Memory,    // remember_memory / recall_memory -> PetMemoryStore (no presentation effect)
        Skill,     // save_skill / use_skill -> PetSkillStore (persistentDataPath/skills)
        Calendar   // create_calendar_event -> PetCalendarTodo (.ics + default calendar app)
    }

    public class Definition
    {
        public string Name;
        public string Description;
        public JObject Parameters;   // JSON Schema (object)
        public Effect Effect;
        public bool Builtin = true;

        public Definition(string name, string description, string parametersJson, Effect effect, bool builtin = true)
        {
            Name = name;
            Description = description;
            Parameters = JObject.Parse(parametersJson);
            Effect = effect;
            Builtin = builtin;
        }
    }

    // Built-ins. Schemas are deliberately small and enum-constrained: a tiny tool catalog makes
    // function calling reliable on cheap/fast models, which is what the pet uses by default.
    private static readonly Definition[] Builtins =
    {
        new Definition(
            "set_emotion",
            "设置桌宠当前的表情和情绪。在你有明确情绪、想让表情配合语气时使用。emotion 取值：happy(开心), sad(难过), surprised(惊讶), angry(生气), thinking(思考), neutral(平静)。intensity 为 0~1 的强度，不填默认 0.7。不要在每次回复都调用，只在情绪明显时调用。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""emotion"": {
                  ""type"": ""string"",
                  ""enum"": [""happy"", ""sad"", ""surprised"", ""angry"", ""thinking"", ""neutral""],
                  ""description"": ""要表达的情绪""
                },
                ""intensity"": {
                  ""type"": ""number"",
                  ""minimum"": 0,
                  ""maximum"": 1,
                  ""description"": ""情绪强度 0~1""
                }
              },
              ""required"": [""emotion""]
            }",
            Effect.Emotion),
        new Definition(
            "play_motion",
            "让桌宠播放一个指定的身体动作。name 取值：dance(跳舞), happy(开心), shy(害羞), wave(挥手)。仅在用户明确要求做动作或场景非常契合时调用。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""name"": {
                  ""type"": ""string"",
                  ""enum"": [""dance"", ""happy"", ""shy"", ""wave""],
                  ""description"": ""动作名称""
                }
              },
              ""required"": [""name""]
            }",
            Effect.Motion),
        new Definition(
            "remember_memory",
            "把值得长期记住的信息写入长期记忆（跨会话永久保留）。只在用户明确说「记住」「以后都…」，或透露了稳定的个人信息、偏好、忌口、重要日期、长期目标、约定时调用；content 写成一句独立完整的中文事实（例如「用户喜欢吃辣，但不喜欢香菜」）。kind 可选 profile/preference/episodic/procedure/pet_self/rule；importance 1~5；pinned=true 表示常驻核心；tags 是主题词；valid_until 是 ISO 日期，表示到期的临时事实。寒暄、一次性任务、密码/证件等敏感信息不要记录。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""content"": { ""type"": ""string"", ""description"": ""要长期记住的一句完整事实"" },
                ""kind"": { ""type"": ""string"", ""enum"": [""profile"", ""preference"", ""episodic"", ""procedure"", ""pet_self"", ""rule""], ""description"": ""记忆类型，默认 preference"" },
                ""importance"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 5, ""description"": ""重要程度 1~5，默认 3"" },
                ""pinned"": { ""type"": ""boolean"", ""description"": ""是否作为常驻核心记忆，默认 false"" },
                ""tags"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""主题标签，最多 8 个"" },
                ""valid_until"": { ""type"": ""string"", ""description"": ""过期时间 ISO 8601，长期有效可留空"" }
              },
              ""required"": [""content""]
            }",
            Effect.Memory),
        new Definition(
            "recall_memory",
            "在长期记忆里按需检索。系统提示只列出常驻核心，较早或不太重要的记忆要用这个工具找；query 留空返回全部 active 条目（按重要性/时间排序）。可用 kind / from / to 过滤、limit 控制条数，返回条目 id 供 update_memory / forget_memory / pin_memory 使用。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""query"": { ""type"": ""string"", ""description"": ""关键词或问题；留空返回全部"" },
                ""kind"": { ""type"": ""string"", ""description"": ""只看某个类型"" },
                ""from"": { ""type"": ""string"", ""description"": ""更新时间下限 ISO 8601"" },
                ""to"": { ""type"": ""string"", ""description"": ""更新时间上限 ISO 8601"" },
                ""limit"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 30, ""description"": ""最多返回几条，默认 8"" }
              }
            }",
            Effect.Memory),
        new Definition(
            "update_memory",
            "修正一条已有记忆（而不是重复追加）。用户纠正以前的说法、事实过期、要补充标签或调整常驻状态时调用；把旧条目 id 放进 supersedes 可标记它被本轮新事实替代。只改你确定要改的字段。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""id"": { ""type"": ""string"", ""description"": ""recall_memory 返回的记忆 id"" },
                ""text"": { ""type"": ""string"", ""description"": ""新的事实文本"" },
                ""kind"": { ""type"": ""string"", ""description"": ""新的记忆类型"" },
                ""importance"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 5 },
                ""pinned"": { ""type"": ""boolean"" },
                ""tags"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
                ""status"": { ""type"": ""string"", ""enum"": [""active"", ""superseded"", ""archived""] },
                ""supersedes"": { ""type"": ""string"", ""description"": ""被本条替代的旧记忆 id"" },
                ""valid_until"": { ""type"": ""string"" }
              },
              ""required"": [""id""]
            }",
            Effect.Memory),
        new Definition(
            "forget_memory",
            "用户明确说忘掉、不再成立或不再需要时，删除一条记忆（不再注入，也不再保留在 memories.jsonl）。",
            @"{
              ""type"": ""object"",
              ""properties"": { ""id"": { ""type"": ""string"", ""description"": ""要删除的记忆 id"" } },
              ""required"": [""id""]
            }",
            Effect.Memory),
        new Definition(
            "pin_memory",
            "把一条记忆加入或移出常驻核心。只有用户明确说「这个一定要记住 / 以后都这样」时才 pin=true。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""id"": { ""type"": ""string"", ""description"": ""记忆 id"" },
                ""pinned"": { ""type"": ""boolean"", ""description"": ""true 常驻，false 取消常驻"" }
              },
              ""required"": [""id"", ""pinned""]
            }",
            Effect.Memory),
        new Definition(
            "save_skill",
            "把一套可复用的做法保存成桌宠的技能（SKILL.md，保存到桌宠的技能目录，之后用户可以用 /技能名 调用，也可以在技能面板里查看和编辑）。只在用户明确同意「把这个记成技能/以后都这么做」或你们一起总结出一套流程时调用。name 必须是小写字母/数字/连字符（kebab-case，如 weekly-report）；description 是一句话说明何时用；instructions 是完整的步骤正文（markdown）；同名技能已存在时需要 overwrite=true。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""name"": { ""type"": ""string"", ""description"": ""技能名（kebab-case，如 weekly-report）"" },
                ""description"": { ""type"": ""string"", ""description"": ""一句话描述这个技能做什么、什么时候用"" },
                ""instructions"": { ""type"": ""string"", ""description"": ""技能正文：完整可执行的步骤（markdown）"" },
                ""when_to_use"": { ""type"": ""string"", ""description"": ""什么情况下该用这个技能（可选）"" },
                ""overwrite"": { ""type"": ""boolean"", ""description"": ""同名技能已存在时是否覆盖，默认 false"" }
              },
              ""required"": [""name"", ""description"", ""instructions""]
            }",
            Effect.Skill),
        new Definition(
            "use_skill",
            "读取一个已保存技能的完整正文并照着执行。本地模型在用户用 /技能名 调用但系统没有附带正文时使用；DSH 模式下一般不需要（DSH 自带 skill 工具）。",
            @"{
              ""type"": ""object"",
              ""properties"": { ""name"": { ""type"": ""string"", ""description"": ""技能名"" } },
              ""required"": [""name""]
            }",
            Effect.Skill),
        new Definition(
            "create_calendar_event",
            "在用户的日历里新建一条待办/日程：生成 .ics 文件并打开系统默认日历应用（Windows 日历 / Outlook）让用户保存。title 必填；start 是开始时间（格式 YYYY-MM-DD HH:mm，只写日期表示全天）；end 可省略（默认 1 小时）；description/location 可选；remind_minutes 默认 15（0 不提醒）。",
            @"{
              ""type"": ""object"",
              ""properties"": {
                ""title"": { ""type"": ""string"", ""description"": ""日程标题"" },
                ""start"": { ""type"": ""string"", ""description"": ""开始时间 YYYY-MM-DD HH:mm（只写日期=全天）"" },
                ""end"": { ""type"": ""string"", ""description"": ""结束时间，可省略"" },
                ""description"": { ""type"": ""string"", ""description"": ""备注"" },
                ""location"": { ""type"": ""string"", ""description"": ""地点"" },
                ""remind_minutes"": { ""type"": ""integer"", ""minimum"": 0, ""maximum"": 10080, ""description"": ""提前多少分钟提醒，默认 15"" }
              },
              ""required"": [""title"", ""start""]
            }",
            Effect.Calendar),
    };

    /// <summary>Persisted toggle/install state. Keyed by tool name.</summary>
    [Serializable]
    public class ToolState
    {
        public string name = "";
        public bool enabled = true;
        public ToolState() { }
        public ToolState(string n, bool e) { name = n; enabled = e; }
    }

    private static List<ToolState> states = new List<ToolState>();

    /// <summary>Load enabled/disabled flags from config. Called on backend (re)initialize.</summary>
    public static void Configure(List<ToolState> saved)
    {
        states = saved != null ? new List<ToolState>(saved) : new List<ToolState>();
    }

    public static List<ToolState> ExportStates()
    {
        return new List<ToolState>(states);
    }

    private static bool IsEnabled(string name)
    {
        var s = states.FirstOrDefault(t => t != null && string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase));
        return s == null || s.enabled; // default enabled when never toggled
    }

    /// <summary>True when the named built-in is currently enabled (default on until toggled off).</summary>
    public static bool IsActive(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return ActiveDefinitions().Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<Definition> ActiveDefinitions()
    {
        foreach (var d in Builtins)
            if (IsEnabled(d.Name)) yield return d;
        // Extra (installed) tools are represented as data-only definitions with no built-in
        // effect; their execution is routed through ActionRequestedEvent by name.
        foreach (var s in states)
        {
            if (s == null || !s.enabled || string.IsNullOrEmpty(s.name)) continue;
            if (Builtins.Any(b => string.Equals(b.Name, s.name, StringComparison.OrdinalIgnoreCase))) continue;
            var extra = PetConfig.Load().tools.extra.FirstOrDefault(e => e != null && e.name == s.name);
            if (extra == null) continue;
            JObject schema;
            try { schema = JObject.Parse(extra.parameters); }
            catch { schema = new JObject { ["type"] = "object", ["properties"] = new JObject() }; }
            yield return new Definition(extra.name, extra.description, schema.ToString(), Effect.Motion, false);
        }
    }

    public static List<Definition> All()
    {
        return ActiveDefinitions().ToList();
    }

    /// <summary>One row per known tool with its current enabled state - for the settings panel.
    /// Includes built-ins and installed extras so a disabled tool can be turned back on.</summary>
    public class CatalogEntry
    {
        public string Name;
        public string Description;
        public bool Enabled;
        public bool Builtin;
    }

    public static List<CatalogEntry> Catalog()
    {
        var list = new List<CatalogEntry>();
        foreach (var d in Builtins)
            list.Add(new CatalogEntry { Name = d.Name, Description = d.Description,
                                        Enabled = IsEnabled(d.Name), Builtin = true });
        var cfg = PetConfig.Load();
        foreach (var s in states)
        {
            if (s == null || string.IsNullOrEmpty(s.name)) continue;
            if (Builtins.Any(b => string.Equals(b.Name, s.name, StringComparison.OrdinalIgnoreCase))) continue;
            var extra = cfg.tools != null
                ? cfg.tools.extra.FirstOrDefault(e => e != null && e.name == s.name) : null;
            if (extra == null) continue;
            list.Add(new CatalogEntry { Name = extra.name, Description = extra.description,
                                        Enabled = s.enabled, Builtin = false });
        }
        return list;
    }

    /// <summary>Persist a tool's enabled flag (adds a state row if absent).</summary>
    public static void SetEnabled(string name, bool enabled)
    {
        var s = states.FirstOrDefault(t => t != null && t.name == name);
        if (s == null) { s = new ToolState(name, enabled); states.Add(s); }
        else s.enabled = enabled;
    }

    /// <summary>OpenAI-compatible `tools` array for LocalBackend /chat/completions.</summary>
    public static JArray ToOpenAITools()
    {
        var arr = new JArray();
        foreach (var d in All())
        {
            arr.Add(new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = d.Name,
                    ["description"] = d.Description,
                    ["parameters"] = d.Parameters
                }
            });
        }
        return arr;
    }

    /// <summary>The `tools` array as a JSON string (for the generated MCP server manifest).</summary>
    public static string ToMcpToolsJson()
    {
        var arr = new JArray();
        foreach (var d in All())
        {
            arr.Add(new JObject
            {
                ["name"] = d.Name,
                ["description"] = d.Description,
                ["inputSchema"] = d.Parameters
            });
        }
        return arr.ToString(Formatting.None);
    }

    /// <summary>
    /// Execute a tool call. Emits normalized events through the given sink. Returns the textual
    /// result to feed back to a function-calling loop (OpenAI tool message / MCP content).
    /// </summary>
    public static string Execute(string name, JObject args, Action<HarnessEvent> emit)
    {
        args = args ?? new JObject();
        string n = (name ?? "").ToLowerInvariant();
        if (n == "set_emotion")
        {
            string mood = PetJson.StrStrict(args["emotion"]) ?? PetJson.StrStrict(args["mood"]) ?? "neutral";
            float intensity = 0.7f;
            var tok = args["intensity"];
            if (tok != null) float.TryParse(tok.ToString(), out intensity);
            if (intensity <= 0f) intensity = 0.7f;
            emit?.Invoke(new MoodEvent(mood, intensity));
            return "{\"ok\":true,\"emotion\":\"" + mood + "\"}";
        }
        if (n == "play_motion")
        {
            string motion = PetJson.StrStrict(args["name"]) ?? PetJson.StrStrict(args["motion"]) ?? "dance";
            emit?.Invoke(new ActionRequestedEvent("play_motion",
                new Dictionary<string, string> { ["name"] = motion }));
            return "{\"ok\":true,\"motion\":\"" + motion + "\"}";
        }
        if (n == "remember_memory")
        {
            string content = PetJson.StrStrict(args["content"]) ?? PetJson.StrStrict(args["memory"]) ?? PetJson.StrStrict(args["text"]) ?? "";
            var entry = new MemoryEntry
            {
                text = content,
                kind = PetJson.StrStrict(args["kind"]) ?? "preference",
                importance = Int(args["importance"], 3),
                pinned = Bool(args["pinned"], false),
                tags = StrList(args["tags"]),
                valid_until = PetJson.StrStrict(args["valid_until"]) ?? "",
                source = "tool"
            };
            string error;
            bool saved = PetMemoryStore.AddEntry(entry, out error);
            var res = new JObject
            {
                ["ok"] = saved,
                ["saved"] = saved,
                ["id"] = entry.id,
                ["note"] = saved ? "已写入长期记忆，下次新对话也会记得" : (error ?? "内容为空或已在长期记忆中")
            };
            return res.ToString(Formatting.None);
        }
        if (n == "recall_memory")
        {
            string query = PetJson.StrStrict(args["query"]) ?? PetJson.StrStrict(args["q"]) ?? "";
            return RecallMemories(query, PetJson.StrStrict(args["kind"]), PetJson.StrStrict(args["from"]), PetJson.StrStrict(args["to"]),
                                  Int(args["limit"], 8));
        }
        if (n == "update_memory")
        {
            string id = PetJson.StrStrict(args["id"]) ?? "";
            string error;
            bool ok = PetMemoryStore.Update(id, args, out error);
            return new JObject { ["ok"] = ok, ["note"] = ok ? "记忆已更新" : (error ?? "更新失败") }
                .ToString(Formatting.None);
        }
        if (n == "forget_memory")
        {
            string error;
            bool ok = PetMemoryStore.Forget(PetJson.StrStrict(args["id"]) ?? "", out error);
            return new JObject { ["ok"] = ok, ["note"] = ok ? "记忆已删除" : (error ?? "删除失败") }
                .ToString(Formatting.None);
        }
        if (n == "pin_memory")
        {
            string error;
            bool ok = PetMemoryStore.Pin(PetJson.StrStrict(args["id"]) ?? "", Bool(args["pinned"], false), out error);
            return new JObject { ["ok"] = ok, ["note"] = ok ? "常驻状态已更新" : (error ?? "操作失败") }
                .ToString(Formatting.None);
        }
        if (n == "save_skill")
        {
            string skName = PetJson.StrStrict(args["name"]) ?? "";
            string skDesc = PetJson.StrStrict(args["description"]) ?? "";
            string skBody = PetJson.StrStrict(args["instructions"]) ?? PetJson.StrStrict(args["body"]) ?? "";
            string skWhen = PetJson.StrStrict(args["when_to_use"]) ?? PetJson.StrStrict(args["whenToUse"]) ?? "";
            bool skOverwrite = Bool(args["overwrite"], false);
            PetSkill skill; string error;
            bool ok = PetSkillStore.SaveFromTool(skName, skDesc, skBody, skWhen, skOverwrite, out skill, out error);
            var res = new JObject
            {
                ["ok"] = ok,
                ["saved"] = ok,
                ["name"] = skill != null ? skill.Name : skName,
                ["path"] = skill != null ? (skill.BodyPath ?? "") : "",
                ["note"] = ok
                    ? "技能已保存，可在「技能」面板查看，也能用 /" + (skill != null ? skill.Name : skName) + " 调用"
                    : (error ?? "保存技能失败")
            };
            return res.ToString(Formatting.None);
        }
        if (n == "use_skill")
        {
            string skName2 = PetJson.StrStrict(args["name"]) ?? "";
            var skill = PetSkillStore.Get(skName2);
            if (skill == null || !skill.IsActive)
            {
                return new JObject
                {
                    ["ok"] = false,
                    ["note"] = skill == null ? "找不到技能「" + skName2 + "」" : "技能「" + skName2 + "」已停用或格式有误：" + skill.ParseError
                }.ToString(Formatting.None);
            }
            string body = PetSkillStore.ReadBody(skill, PetSkillStore.MaxBody);
            return PetSkillPrompt.WrapSkillContent(skill, body);
        }
        if (n == "create_calendar_event")
        {
            string path, error;
            int remind = Int(args["remind_minutes"], 15);
            bool ok = PetCalendarTodo.CreateEvent(
                PetJson.StrStrict(args["title"]) ?? "",
                PetJson.StrStrict(args["start"]) ?? PetJson.StrStrict(args["date"]) ?? "",
                PetJson.StrStrict(args["end"]) ?? "",
                PetJson.StrStrict(args["description"]) ?? "",
                PetJson.StrStrict(args["location"]) ?? "",
                remind, out path, out error);
            var res = new JObject
            {
                ["ok"] = ok,
                ["saved"] = ok,
                ["path"] = path ?? "",
                ["note"] = ok
                    ? ("已生成待办日历文件并尝试用默认日历应用打开" + (string.IsNullOrEmpty(error) ? "，请在日历窗口里点保存/添加" : "；" + error))
                    : (error ?? "创建待办失败")
            };
            return res.ToString(Formatting.None);
        }
        // Extra installed tool: surface as an action; the panel/handler layer decides what to do.
        emit?.Invoke(new ActionRequestedEvent(n, ToStringDict(args)));
        return "{\"ok\":true,\"tool\":\"" + n + "\"}";
    }

    /// <summary>Structured recall: filters + local ranking; empty query returns all active entries.</summary>
    public static string RecallMemories(string query, string kind = null, string from = null,
                                        string to = null, int limit = 8)
    {
        var hits = PetMemoryStore.Recall(query, kind, from, to, limit);
        var arr = new JArray();
        foreach (var e in hits) arr.Add(JObject.Parse(PetMemoryStore.Describe(e)));
        return new JObject
        {
            ["ok"] = true,
            ["count"] = arr.Count,
            ["memories"] = arr,
            ["hint"] = "用 id 调 update_memory / forget_memory / pin_memory 可修正或淘汰这些记忆"
        }.ToString(Formatting.None);
    }

    private static int Int(JToken t, int fallback)
    {
        if (t == null) return fallback;
        int v;
        return int.TryParse(t.ToString(), out v) ? v : fallback;
    }

    private static bool Bool(JToken t, bool fallback)
    {
        if (t == null) return fallback;
        if (t.Type == JTokenType.Boolean) return (bool)t;
        bool v;
        return bool.TryParse(t.ToString(), out v) ? v : fallback;
    }

    private static List<string> StrList(JToken t)
    {
        var list = new List<string>();
        if (t is JArray arr)
            foreach (var x in arr) if (x.Type == JTokenType.String) list.Add((string)x);
        return list;
    }

    private static Dictionary<string, string> ToStringDict(JObject obj)
    {
        var d = new Dictionary<string, string>();
        foreach (var p in obj.Properties()) d[p.Name] = p.Value != null ? p.Value.ToString() : "";
        return d;
    }

    /// <summary>Normalize a mood string to the canonical set the router understands.</summary>
    public static bool IsValidMood(string mood)
    {
        if (string.IsNullOrEmpty(mood)) return false;
        switch (mood.ToLowerInvariant())
        {
            case "happy": case "joy": case "开心":
            case "sad": case "sorrow": case "难过":
            case "surprised": case "fun": case "惊讶":
            case "angry": case "生气":
            case "thinking": case "思考":
            case "neutral": case "平静":
                return true;
            default: return false;
        }
    }
}
