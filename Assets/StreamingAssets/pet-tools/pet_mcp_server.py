"""MCP stdio server for Starry Desk Pet.

Declares ToolRegistry tools to the DSH agent over MCP and answers tools/call with a simple ack.
The actual effect (emotion / motion) is applied by the Unity side from DSH's own tool/call
session events (PetDshSessionBridge.ParseToolCall), so this server stays stateless and tiny.

Tool definitions are read from a JSON file whose path is given as argv[1]; if absent, a built-in
catalog is used. A debug log is written next to this script (pet_mcp_debug.log) - harmless in
production and invaluable for diagnosing the MCP handshake.

Only Python stdlib is used. Both MCP stdio framing styles are supported:
  - Content-Length: N\r\n\r\n{json}   (MCP 2025-03-26, preferred)
  - newline-delimited JSON             (legacy)
"""
import contextlib
import datetime
import json
import os
import re
import sys
import tempfile
import time
import traceback
import uuid

DEBUG = os.environ.get("PET_MCP_DEBUG", "1") == "1"
LOG = os.path.join(os.path.dirname(os.path.abspath(__file__)), "pet_mcp_debug.log")

# argv[2] = the single memory file (memories.jsonl), passed by PetDshRuntime.WriteMcpPatch.
# All memory tools read/write it under a cross-process lock shared with Unity. The lock lives
# in the system temp folder so the memory folder contains exactly one file: memories.jsonl.
MEMORY_PATH = sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] else None
if MEMORY_PATH and os.path.basename(MEMORY_PATH).lower() == "memories.jsonl":
    MEMORIES_FILE = MEMORY_PATH
elif MEMORY_PATH:
    # Legacy patch passed the MEMORY.md mirror; derive its JSONL sibling so old sidecars work.
    MEMORIES_FILE = os.path.join(os.path.dirname(MEMORY_PATH), "memories.jsonl")
else:
    MEMORIES_FILE = None
# argv[3] = the user skill root (persistentDataPath/skills by default); save_skill writes
# <root>/<name>/SKILL.md there, matching PetSkillStore on the Unity side.
SKILLS_ROOT = sys.argv[3] if len(sys.argv) > 3 and sys.argv[3] else None
_SKILL_NAME_RE = re.compile(r"^[a-z0-9]+(?:-[a-z0-9]+)*$")
LEGACY_MD = os.path.join(os.path.dirname(MEMORIES_FILE), "MEMORY.md") if MEMORIES_FILE else None
LOCK_FILE = os.path.join(tempfile.gettempdir(), "starry-pet-memory.lock")
MEMORY_MAX_ENTRIES = 200
MEMORY_MAX_CHARS = 500
_DEDUPE_STRIP = set(" \t\r\n，。！？,.!?;；:：、\"'“”‘’（）()[]【】～~")
_ACTIVE = ("", "active")


def normalize_memory(text):
    if not text:
        return ""
    text = str(text).strip().lstrip("\ufeff")
    text = re.sub(r"[\r\n\t]+", " ", text)
    text = re.sub(r"\s{2,}", " ", text).strip()
    if text.startswith("- "):
        text = text[2:].strip()
    if len(text) > MEMORY_MAX_CHARS:
        text = text[:MEMORY_MAX_CHARS]
    return text


def memory_key(text):
    return "".join(c for c in str(text or "").lower() if c not in _DEDUPE_STRIP)


def now_iso():
    return datetime.datetime.now().astimezone().isoformat(timespec="seconds")


def new_id():
    return "m_" + datetime.datetime.now().strftime("%Y%m%d_%H%M%S") + "_" + uuid.uuid4().hex[:4]


def parse_date(s):
    try:
        if not s:
            return 0.0
        return datetime.datetime.fromisoformat(str(s).replace("Z", "+00:00")).timestamp()
    except Exception:
        return 0.0


def grams(s):
    if not s:
        return set()
    if len(s) == 1:
        return {s}
    return set(s[i:i + 2] for i in range(len(s) - 1))


def similarity(a, b):
    ga, gb = grams(a), grams(b)
    if not ga or not gb:
        return 0.0
    return 2.0 * len(ga & gb) / (len(ga) + len(gb))


def looks_sensitive(text):
    if re.search(r"sk-[A-Za-z0-9_\-]{12,}", text, re.I):
        return True
    if re.search(r"\b\d{17}[\dXx]\b", text):
        return True
    if re.search(r"\b(?:\d[ -]?){13,19}\b", text):
        return True
    if re.search(r"(密码|验证码|口令|token|api[_ -]?key).{0,8}[:：=]", text, re.I):
        return True
    return False


@contextlib.contextmanager
def memory_lock():
    got = False
    if LOCK_FILE:
        for _ in range(24):
            try:
                fd = os.open(LOCK_FILE, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                os.write(fd, str(int(time.time() * 1000)).encode("ascii"))
                os.close(fd)
                got = True
                break
            except FileExistsError:
                try:
                    if time.time() - os.path.getmtime(LOCK_FILE) > 15:
                        os.unlink(LOCK_FILE)
                except Exception:
                    pass
                time.sleep(0.025)
            except Exception:
                break
    try:
        yield
    finally:
        if got:
            try:
                os.unlink(LOCK_FILE)
            except Exception:
                pass


def atomic_write(path, text):
    tmp = path + ".tmp." + uuid.uuid4().hex
    try:
        with open(tmp, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    except Exception as e:
        dbg("atomic write %s failed: %s" % (os.path.basename(path), e))
        try:
            os.unlink(tmp)
        except Exception:
            pass


def new_entry(text, kind="preference", importance=3, tags=None, pinned=False,
              source="tool", valid_until="", supersedes="", confidence=0.9):
    ts = now_iso()
    return {
        "id": new_id(), "text": text, "kind": kind or "preference",
        "tags": list(tags or []), "created_at": ts, "updated_at": ts,
        "last_used_at": "", "source": source or "user",
        "importance": max(1, min(5, int(importance or 3))),
        "pinned": bool(pinned), "status": "active", "supersedes": supersedes or "",
        "valid_from": "", "valid_until": valid_until or "", "confidence": confidence or 0.9,
    }


def active(entries):
    return [e for e in entries if e.get("status", "") in _ACTIVE]


def save_memories(entries):
    if not MEMORIES_FILE:
        return False
    try:
        os.makedirs(os.path.dirname(MEMORIES_FILE) or ".", exist_ok=True)
        with memory_lock():
            atomic_write(MEMORIES_FILE, "".join(
                json.dumps(e, ensure_ascii=False, sort_keys=False) + "\n" for e in entries))
        return True
    except Exception as e:
        dbg("save memories failed: %s" % e)
        return False


def read_jsonl():
    if not MEMORIES_FILE or not os.path.isfile(MEMORIES_FILE):
        return None
    out = []
    try:
        with memory_lock():
            with open(MEMORIES_FILE, encoding="utf-8") as f:
                for line in f:
                    line = line.strip().lstrip("\ufeff")
                    if not line or line.startswith("#"):
                        continue
                    e = json.loads(line)
                    if isinstance(e, dict) and e.get("text"):
                        e.setdefault("tags", [])
                        out.append(e)
    except Exception as e:
        dbg("read jsonl failed: %s" % e)
        return None
    return out


def read_markdown():
    """Read the retired MEMORY.md mirror, used only for one-time migration."""
    if not LEGACY_MD or not os.path.isfile(LEGACY_MD):
        return []
    try:
        with open(LEGACY_MD, encoding="utf-8") as f:
            raw = f.read().splitlines()
    except Exception as e:
        dbg("read markdown failed: %s" % e)
        return []
    out, seen = [], set()
    for line in raw:
        text = normalize_memory(line)
        if not text or text.startswith("#"):
            continue
        key = memory_key(text)
        if not key or key in seen:
            continue
        seen.add(key)
        out.append(text)
    return out[-MEMORY_MAX_ENTRIES:]


def cleanup_legacy():
    """One-time removal of the retired mirror / signature / in-folder lock."""
    if not LEGACY_MD:
        return
    paths = [LEGACY_MD, LEGACY_MD + ".sig",
             os.path.join(os.path.dirname(LEGACY_MD), ".memory.lock")]
    for p in paths:
        try:
            if os.path.isfile(p):
                os.unlink(p)
        except Exception:
            pass


def load_memories():
    """memories.jsonl is the single source of truth; a legacy mirror is folded in once."""
    entries = read_jsonl()
    if entries is None:
        entries = []
    # Old soft-delete left archived lines after the user deleted them; purge once.
    kept = [e for e in entries if e.get("status") != "archived"]
    if len(kept) != len(entries):
        entries = kept
        save_memories(entries)
    extra = read_markdown()
    if extra:
        keys = set(memory_key(e.get("text", "")) for e in entries)
        added = False
        for text in extra:
            k = memory_key(text)
            if k and k not in keys:
                keys.add(k)
                entries.append(new_entry(text, "preference", 3, source="manual"))
                added = True
        if added:
            save_memories(entries)
    cleanup_legacy()
    return entries

BUILTIN_TOOLS = [
    {
        "name": "set_emotion",
        "description": "设置桌宠当前的表情和情绪。emotion: happy/sad/surprised/angry/thinking/neutral；intensity 0~1，默认 0.7。情绪明显时才调用。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "emotion": {"type": "string", "enum": ["happy", "sad", "surprised", "angry", "thinking", "neutral"]},
                "intensity": {"type": "number", "minimum": 0, "maximum": 1},
            },
            "required": ["emotion"],
        },
    },
    {
        "name": "play_motion",
        "description": "让桌宠播放一个身体动作。name: dance/happy/shy/wave。仅在用户明确要求时调用。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "name": {"type": "string", "enum": ["dance", "happy", "shy", "wave"]},
            },
            "required": ["name"],
        },
    },
    {
        "name": "remember_memory",
        "description": "写入一条长期记忆。可选 kind/importance/pinned/tags/valid_until。",
        "inputSchema": {"type": "object", "properties": {
            "content": {"type": "string"}, "kind": {"type": "string"},
            "importance": {"type": "integer"}, "pinned": {"type": "boolean"},
            "tags": {"type": "array", "items": {"type": "string"}},
            "valid_until": {"type": "string"}}, "required": ["content"]},
    },
    {
        "name": "recall_memory",
        "description": "按需检索长期记忆。query 留空返回全部；可用 kind/from/to/limit 过滤。",
        "inputSchema": {"type": "object", "properties": {
            "query": {"type": "string"}, "kind": {"type": "string"},
            "from": {"type": "string"}, "to": {"type": "string"},
            "limit": {"type": "integer"}}},
    },
    {
        "name": "update_memory",
        "description": "按 id 修正一条记忆；supersedes 指向被替代的旧记忆 id。",
        "inputSchema": {"type": "object", "properties": {
            "id": {"type": "string"}, "text": {"type": "string"}, "kind": {"type": "string"},
            "importance": {"type": "integer"}, "pinned": {"type": "boolean"},
            "tags": {"type": "array", "items": {"type": "string"}},
            "status": {"type": "string"}, "supersedes": {"type": "string"},
            "valid_until": {"type": "string"}}, "required": ["id"]},
    },
    {
        "name": "forget_memory",
        "description": "删除一条记忆，不再注入或检索，也不再保留在 memories.jsonl。",
        "inputSchema": {"type": "object", "properties": {"id": {"type": "string"}}, "required": ["id"]},
    },
    {
        "name": "pin_memory",
        "description": "把一条记忆加入/移出常驻核心。",
        "inputSchema": {"type": "object", "properties": {
            "id": {"type": "string"}, "pinned": {"type": "boolean"}}, "required": ["id", "pinned"]},
    },
]


def skill_yaml_quote(v):
    v = re.sub(r"[\r\n]+", " ", str(v or "")).strip()
    if not v:
        return '""'
    need = (v[0] in "-[{*&!|>%@`#" or ": " in v or " #" in v or v.endswith(":") or "\t" in v)
    if not need:
        return v
    return '"' + v.replace("\\", "\\\\").replace('"', '\\"') + '"'


def skill_serialize(name, description, instructions, when_to_use="", source="chat"):
    today = datetime.date.today().isoformat()
    lines = [
        "---",
        "name: " + skill_yaml_quote(name),
        "description: " + skill_yaml_quote(description[:500]),
    ]
    if str(when_to_use or "").strip():
        lines.append("whenToUse: " + skill_yaml_quote(when_to_use))
    lines += [
        "metadata:",
        "  version: " + skill_yaml_quote("1.0"),
        "  author: " + skill_yaml_quote("user"),
        "  source: " + skill_yaml_quote(source),
        "  createdAt: " + skill_yaml_quote(today),
        "  disabled: false",
        "---",
        "",
        str(instructions or "").replace("\r\n", "\n").replace("\r", "\n").strip(),
        "",
    ]
    return "\n".join(lines)


def skill_root():
    if SKILLS_ROOT:
        return SKILLS_ROOT
    return os.path.join(os.environ.get("USERPROFILE", os.path.expanduser("~")), "AppData", "LocalLow",
                        "DefaultCompany", "Starry Desk Pet", "skills")


def save_skill_tool(args):
    name = str(args.get("name") or "").strip().lower().replace("_", "-").replace(" ", "-")
    desc = str(args.get("description") or "").strip()
    body = str(args.get("instructions") or args.get("body") or "").strip()
    when = str(args.get("when_to_use") or args.get("whenToUse") or "").strip()
    overwrite = args.get("overwrite") in (True, "true", "True", 1)
    if not name or len(name) > 48 or not _SKILL_NAME_RE.match(name):
        return {"ok": False, "saved": False, "error": "name 必须是小写字母/数字/连字符（kebab-case），如 weekly-report"}
    if not desc:
        return {"ok": False, "saved": False, "error": "description 不能为空"}
    if not body:
        return {"ok": False, "saved": False, "error": "instructions 不能为空"}
    root = skill_root()
    skill_dir = os.path.join(root, name)
    md_path = os.path.join(skill_dir, "SKILL.md")
    if os.path.isdir(skill_dir) and not overwrite:
        return {"ok": False, "saved": False, "error": "已存在同名技能「%s」，如需覆盖请带 overwrite=true 再试一次" % name}
    if len(body) > 32000:
        body = body[:32000] + "\n\n（已超过长度上限，后续内容被截断）"
    try:
        os.makedirs(skill_dir, exist_ok=True)
        atomic_write(md_path, skill_serialize(name, desc, body, when))
        return {"ok": True, "saved": True, "name": name, "path": md_path,
                "note": "技能已保存，可在「技能」面板查看，也能用 /%s 调用" % name}
    except Exception as e:
        return {"ok": False, "saved": False, "error": "保存技能失败：%s" % e}


def use_skill_tool(args):
    name = str(args.get("name") or "").strip()
    if not name:
        return {"ok": False, "error": "name 不能为空"}
    md_path = os.path.join(skill_root(), name, "SKILL.md")
    if not os.path.isfile(md_path):
        return {"ok": False, "error": "找不到技能「%s」" % name}
    try:
        with open(md_path, encoding="utf-8-sig") as f:
            raw = f.read()
    except Exception as e:
        return {"ok": False, "error": "读取失败：%s" % e}
    body = raw
    if raw.startswith("---"):
        parts = raw.split("---", 2)
        if len(parts) == 3:
            body = parts[2].strip()
    return ("<skill_content name=\"%s\">\n\n%s\n\n</skill_content>" % (name, body))


def create_calendar_event_tool(args):
    title = str(args.get("title") or "").strip()
    start_text = str(args.get("start") or args.get("date") or "").strip()
    end_text = str(args.get("end") or "").strip()
    desc = str(args.get("description") or "").strip()
    loc = str(args.get("location") or "").strip()
    try:
        remind = int(args.get("remind_minutes", 15) or 0)
    except Exception:
        remind = 15
    if not title:
        return {"ok": False, "error": "title 不能为空"}
    m = re.match(r"^\s*(\d{4})[-/年](\d{1,2})[-/月](\d{1,2})日?(?:[ T](\d{1,2})[:：](\d{1,2}))?", start_text)
    if not m:
        return {"ok": False, "error": "start 无法识别（请用「2026-12-27 15:00」格式）"}
    y, mo, d = int(m.group(1)), int(m.group(2)), int(m.group(3))
    hour = int(m.group(4)) if m.group(4) is not None else None
    minute = int(m.group(5)) if m.group(5) is not None else 0
    all_day = hour is None
    try:
        if all_day:
            start_dt = datetime.datetime(y, mo, d, 0, 0)
            end_dt = start_dt + datetime.timedelta(days=1)
        else:
            start_dt = datetime.datetime(y, mo, d, hour, minute)
            end_dt = None
            if end_text:
                em = re.match(r"^\s*(?:(\d{4})[-/年])?(\d{1,2})[-/月](\d{1,2})日?(?:[ T](\d{1,2})[:：](\d{1,2}))?", end_text)
                if em and em.group(4) is not None:
                    ey = int(em.group(1)) if em.group(1) else y
                    end_dt = datetime.datetime(ey, int(em.group(2)), int(em.group(3)), int(em.group(4)), int(em.group(5) or 0))
            if end_dt is None or end_dt <= start_dt:
                end_dt = start_dt + datetime.timedelta(hours=1)
    except Exception:
        return {"ok": False, "error": "日期不合法：%s" % start_text}

    def esc(s):
        return str(s or "").replace("\\", "\\\\").replace(";", "\\;").replace(",", "\\,").replace("\r\n", "\\n").replace("\n", "\\n").replace("\r", "\\n")

    uid = uuid.uuid4().hex + "@starry-desk-pet"
    now_utc = datetime.datetime.utcnow().strftime("%Y%m%dT%H%M%SZ")
    lines = ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Starry Desk Pet//Todo Calendar//ZH",
             "CALSCALE:GREGORIAN", "METHOD:PUBLISH", "BEGIN:VEVENT",
             "UID:" + uid, "DTSTAMP:" + now_utc]
    if all_day:
        lines.append("DTSTART;VALUE=DATE:" + start_dt.strftime("%Y%m%d"))
        lines.append("DTEND;VALUE=DATE:" + end_dt.strftime("%Y%m%d"))
    else:
        lines.append("DTSTART:" + start_dt.strftime("%Y%m%dT%H%M%S"))
        lines.append("DTEND:" + end_dt.strftime("%Y%m%dT%H%M%S"))
    lines.append("SUMMARY:" + esc(title))
    if desc:
        lines.append("DESCRIPTION:" + esc(desc))
    if loc:
        lines.append("LOCATION:" + esc(loc))
    if not all_day and remind > 0:
        lines += ["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:" + esc(title),
                  "TRIGGER:-PT%dM" % min(remind, 10080), "END:VALARM"]
    lines += ["END:VEVENT", "END:VCALENDAR"]
    ics = "\r\n".join(lines) + "\r\n"

    # Application.persistentDataPath on Windows = %USERPROFILE%/AppData/LocalLow/<company>/<product>
    root = os.path.normpath(os.path.join(os.environ.get("USERPROFILE", os.path.expanduser("~")),
                                         "AppData", "LocalLow", "DefaultCompany", "Starry Desk Pet", "calendar-todo"))
    try:
        os.makedirs(root, exist_ok=True)
        safe = re.sub(r'[\\/:*?"<>|]', "_", title).replace(" ", "_")[:24]
        path = os.path.join(root, datetime.datetime.now().strftime("%Y%m%d_%H%M%S") + "_" + safe + ".ics")
        with open(path, "w", encoding="utf-8", newline="") as f:
            f.write(ics)
    except Exception as e:
        return {"ok": False, "error": "写待办文件失败：%s" % e}
    note = "已生成待办日历文件并尝试用默认日历应用打开，请在日历窗口里点保存/添加"
    try:
        os.startfile(path)  # noqa: only exists on Windows
    except Exception as e:
        note = "已保存待办文件，但没能自动打开日历应用：%s" % e
    return {"ok": True, "saved": True, "path": path, "note": note}


def dbg(msg):
    if not DEBUG:
        return
    try:
        with open(LOG, "a", encoding="utf-8") as f:
            f.write(str(msg) + "\n")
    except Exception:
        pass


def load_tools():
    path = sys.argv[1] if len(sys.argv) > 1 else None
    if path and os.path.isfile(path):
        try:
            with open(path, encoding="utf-8") as f:
                tools = json.load(f)
            if isinstance(tools, list) and tools:
                dbg("loaded %d tools from %s" % (len(tools), path))
                return tools
        except Exception as e:
            dbg("load tools failed: %s" % e)
    return BUILTIN_TOOLS


TOOLS = load_tools()
dbg("=== pet_mcp_server start, tools=%d ===" % len(TOOLS))


# DSH's MCP client speaks newline-delimited JSON (NDJSON), not Content-Length framing.
FRAMING = os.environ.get("PET_MCP_FRAMING", "newline")  # newline | content-length | both

def send(obj):
    body = json.dumps(obj, ensure_ascii=False)
    raw = body.encode("utf-8")
    if FRAMING in ("both", "content-length"):
        data = ("Content-Length: %d\r\n\r\n" % len(raw)) + body
        sys.stdout.write(data)
        sys.stdout.flush()
    if FRAMING in ("both", "newline"):
        sys.stdout.write(body + "\n")
        sys.stdout.flush()
    dbg(">> (%s) %s" % (FRAMING, body[:400]))


def reply_ok(idv, result):
    send({"jsonrpc": "2.0", "id": idv, "result": result})


def find_memory(entries, mid):
    for e in entries:
        if e.get("id") == mid:
            return e
    return None


def recall_entries(query="", kind="", date_from="", date_to="", limit=8):
    entries = active(load_memories())
    q = normalize_memory(query)
    qgrams = grams(memory_key(q)) if q else set()
    lo, hi = parse_date(date_from), parse_date(date_to)
    scored = []
    for e in entries:
        if kind and str(e.get("kind", "")).lower() != str(kind).lower():
            continue
        updated = parse_date(e.get("updated_at"))
        if lo and updated < lo:
            continue
        if hi and updated > hi:
            continue
        until = parse_date(e.get("valid_until"))
        if until and 0 < until < time.time():
            continue
        score = 0.5 + float(e.get("importance", 3) or 3) * 0.08 + (0.6 if e.get("pinned") else 0.0)
        if e.get("kind") in ("profile", "rule", "pet_self"):
            score += 0.25
        if qgrams:
            tags = " ".join(str(t) for t in (e.get("tags") or []))
            g = grams(memory_key(str(e.get("text", "")) + " " + tags))
            hit = len(qgrams & g)
            score += 4.0 * hit / max(1, len(qgrams) + len(g) - hit)
            if score < 0.55:
                continue
        days = max(0.0, (time.time() - (updated or time.time())) / 86400.0)
        score += max(0.0, 0.3 - days * 0.01)
        scored.append((score, updated, e))
    scored.sort(key=lambda x: (x[0], x[1]), reverse=True)
    return [e for _, _, e in scored[:max(1, min(30, int(limit or 8)))]]


def memory_text_result(idv, text):
    reply_ok(idv, {"content": [{"type": "text", "text": text}], "isError": False})


def handle(msg):
    method = msg.get("method")
    idv = msg.get("id")
    params = msg.get("params") or {}
    dbg("<< method=%s id=%s" % (method, idv))

    if method == "server/discover" or method == "initialize":
        # DSH's MCP client probes with `server/discover`. Return a superset of common fields so
        # both DSH's custom protocol and standard MCP clients accept it.
        proto = params.get("protocolVersion") or "2025-03-26"
        reply_ok(idv, {
            "protocolVersion": proto,
            "capabilities": {"tools": {"listChanged": False}},
            "serverInfo": {"name": "starry-pet-tools", "version": "1.0.0"},
            "name": "starry-pet-tools",
            "version": "1.0.0",
            "description": "Starry desk pet emotion & motion tools",
            "tools": TOOLS,
        })
        return
    if method == "notifications/initialized" or method == "initialized":
        return  # notification, no reply
    if method == "ping":
        reply_ok(idv, {})
        return
    if method == "tools/list":
        reply_ok(idv, {"tools": TOOLS})
        return
    if method == "tools/call":
        name = params.get("name")
        args = params.get("arguments") or {}
        dbg("tool call: %s %s" % (name, json.dumps(args, ensure_ascii=False) if args else "{}"))
        # Long-term memory tools are handled here so the model receives the real result.
        short = (name or "").lower()
        if short.startswith("mcp__") and "__" in short:
            short = short.rsplit("__", 1)[-1]
        if short == "remember_memory":
            content = normalize_memory(args.get("content") or args.get("memory") or args.get("text") or "")
            if not content:
                memory_text_result(idv, json.dumps(
                    {"ok": False, "saved": False, "error": "content 不能为空"}, ensure_ascii=False))
                return
            if looks_sensitive(content):
                memory_text_result(idv, json.dumps(
                    {"ok": False, "saved": False, "error": "包含敏感信息，已拒绝记录"}, ensure_ascii=False))
                return
            items = load_memories()
            key = memory_key(content)
            dup = next((e for e in active(items) if memory_key(e.get("text", "")) == key), None)
            if dup:
                memory_text_result(idv, json.dumps(
                    {"ok": False, "saved": False, "error": "已经记过类似的内容了", "id": dup.get("id", "")},
                    ensure_ascii=False))
                return
            entry = new_entry(
                content,
                args.get("kind") or "preference",
                args.get("importance") or 3,
                args.get("tags") or [],
                args.get("pinned") in (True, "true", "True", 1),
                "tool", args.get("valid_until") or "")
            similar = None
            for e in active(items):
                s = similarity(key, memory_key(e.get("text", "")))
                if s >= 0.78 and (similar is None or s > similar[0]):
                    similar = (s, e)
            if similar:
                similar[1]["status"] = "superseded"
                similar[1]["updated_at"] = now_iso()
                entry["supersedes"] = similar[1].get("id", "")
            items.append(entry)
            rows = active(items)
            while len(rows) > MEMORY_MAX_ENTRIES:
                items.remove(rows[0])
                rows.pop(0)
            saved = save_memories(items)
            memory_text_result(idv, json.dumps({
                "ok": saved, "saved": saved, "id": entry["id"],
                "note": ("已记住：" + content) if saved else "写入失败"}, ensure_ascii=False))
            return
        if short == "recall_memory":
            hits = recall_entries(
                args.get("query") or args.get("q") or "",
                args.get("kind") or "",
                args.get("from") or "",
                args.get("to") or "",
                args.get("limit") or 8)
            total = len(active(load_memories()))
            if hits:
                lines = ["长期记忆（共 %d 条，命中 %d 条；用 id 可 update/forget/pin）：" % (total, len(hits))]
                for e in hits:
                    lines.append("- [%s] %s（%s%s%s）" % (
                        e.get("id", ""), e.get("text", ""), e.get("kind", ""),
                        "，重要度 %s" % e.get("importance", 3),
                        "，常驻" if e.get("pinned") else ""))
                text = "\n".join(lines)
            else:
                text = "长期记忆里没有找到相关内容。" if total else "长期记忆目前是空的。"
            memory_text_result(idv, text)
            return
        if short == "update_memory":
            items = load_memories()
            entry = find_memory(items, str(args.get("id") or ""))
            if not entry:
                memory_text_result(idv, json.dumps(
                    {"ok": False, "error": "找不到这条记忆（id 不对）"}, ensure_ascii=False))
                return
            for key in ("text", "kind", "status", "supersedes", "valid_until"):
                if key in args:
                    value = normalize_memory(args.get(key)) if key == "text" else str(args.get(key))
                    if key == "text" and (not value or looks_sensitive(value)):
                        memory_text_result(idv, json.dumps(
                            {"ok": False, "error": "新内容为空或包含敏感信息"}, ensure_ascii=False))
                        return
                    entry[key] = value
            if "importance" in args:
                try:
                    entry["importance"] = max(1, min(5, int(args["importance"])))
                except Exception:
                    pass
            if "pinned" in args:
                entry["pinned"] = args["pinned"] in (True, "true", "True", 1)
            if "tags" in args and isinstance(args["tags"], list):
                entry["tags"] = [str(t) for t in args["tags"] if str(t).strip()][:8]
            entry["updated_at"] = now_iso()
            memory_text_result(idv, json.dumps(
                {"ok": save_memories(items), "id": entry["id"], "note": "记忆已更新"}, ensure_ascii=False))
            return
        if short == "forget_memory":
            items = load_memories()
            entry = find_memory(items, str(args.get("id") or ""))
            if not entry:
                memory_text_result(idv, json.dumps(
                    {"ok": False, "error": "找不到这条记忆（id 不对）"}, ensure_ascii=False))
                return
            items.remove(entry)
            memory_text_result(idv, json.dumps(
                {"ok": save_memories(items), "note": "记忆已删除"}, ensure_ascii=False))
            return
        if short == "pin_memory":
            items = load_memories()
            entry = find_memory(items, str(args.get("id") or ""))
            if not entry:
                memory_text_result(idv, json.dumps(
                    {"ok": False, "error": "找不到这条记忆（id 不对）"}, ensure_ascii=False))
                return
            entry["pinned"] = args.get("pinned") in (True, "true", "True", 1)
            entry["updated_at"] = now_iso()
            memory_text_result(idv, json.dumps(
                {"ok": save_memories(items), "id": entry["id"], "note": "常驻状态已更新"}, ensure_ascii=False))
            return
        if short == "save_skill":
            result = save_skill_tool(args)
            memory_text_result(idv, json.dumps(result, ensure_ascii=False))
            return
        if short == "use_skill":
            result = use_skill_tool(args)
            if isinstance(result, dict):
                memory_text_result(idv, json.dumps(result, ensure_ascii=False))
            else:
                memory_text_result(idv, result)
            return
        if short == "create_calendar_event":
            result = create_calendar_event_tool(args)
            memory_text_result(idv, json.dumps(result, ensure_ascii=False))
            return
        # Ack only. The Unity side applies emotion/motion effects from DSH's tool/call events.
        reply_ok(idv, {
            "content": [{"type": "text", "text": json.dumps({"ok": True, "tool": name}, ensure_ascii=False)}],
            "isError": False,
        })
        return
    if method == "resources/list":
        reply_ok(idv, {"resources": []})
        return
    if method == "prompts/list":
        reply_ok(idv, {"prompts": []})
        return
    if idv is not None:
        # Unknown method: respond with a proper JSON-RPC error so DSH doesn't hang.
        send({"jsonrpc": "2.0", "id": idv, "error": {"code": -32601, "message": "method not found: %s" % method}})


def main():
    buf = b""
    while True:
        try:
            chunk = sys.stdin.buffer.read(1)
            if not chunk:
                dbg("stdin EOF, exiting")
                break
            buf += chunk
            # Try Content-Length framed message.
            if buf.startswith(b"Content-Length:"):
                if b"\r\n\r\n" in buf:
                    head, rest = buf.split(b"\r\n\r\n", 1)
                    try:
                        n = int(head.decode("ascii").split(":")[1].strip())
                    except Exception:
                        buf = buf[1:]
                        continue
                    if len(rest) >= n:
                        payload = rest[:n]
                        buf = rest[n:]
                        try:
                            handle(json.loads(payload.decode("utf-8")))
                        except Exception as e:
                            dbg("handle error: %s\n%s" % (e, traceback.format_exc()))
                continue
            # Newline-delimited JSON fallback.
            if buf.endswith(b"\n"):
                line = buf.strip()
                buf = b""
                if line:
                    try:
                        handle(json.loads(line.decode("utf-8")))
                    except Exception as e:
                        dbg("handle(ndjson) error: %s" % e)
        except Exception as e:
            dbg("main error: %s\n%s" % (e, traceback.format_exc()))
            break


if __name__ == "__main__":
    main()
