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
        "description": "把一条记忆归档，不再注入或检索。",
        "inputSchema": {"type": "object", "properties": {"id": {"type": "string"}}, "required": ["id"]},
    },
    {
        "name": "pin_memory",
        "description": "把一条记忆加入/移出常驻核心。",
        "inputSchema": {"type": "object", "properties": {
            "id": {"type": "string"}, "pinned": {"type": "boolean"}}, "required": ["id", "pinned"]},
    },
]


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
                rows[0]["status"] = "archived"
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
            entry["status"] = "archived"
            entry["updated_at"] = now_iso()
            memory_text_result(idv, json.dumps(
                {"ok": save_memories(items), "note": "记忆已归档，不再使用"}, ensure_ascii=False))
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
