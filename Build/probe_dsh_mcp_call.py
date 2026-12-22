"""End-to-end probe: DSH agent + our MCP server, induced to call set_emotion.

Boots an isolated DSH runtime with --patch mounting pet_mcp_server.py as an MCP server,
sends a prompt that asks the pet to be happy and emote, and watches session events for a
set_emotion tool call. Confirms route B works end to end.
"""
import json, os, shutil, subprocess, sys, tempfile, threading, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(ROOT, "Assets", "StreamingAssets", "dsh-runtime",
                   "deepseek-harness-sdk-runtime-win-x64.exe")
MCP = os.path.join(ROOT, "Assets", "Pet", "Tools", "pet_mcp_server.py")
PET_HOME = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow",
                        "DefaultCompany", "Starry Desk Pet", "dsh-home")
CFG = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow",
                   "DefaultCompany", "Starry Desk Pet", "pet-config.json")
PY = sys.executable

api_key = ""
try:
    with open(CFG, encoding="utf-8-sig") as f:
        api_key = json.load(f).get("apiKey", "")
except Exception:
    pass
print("python:", PY, "api key set:", bool(api_key))

home = tempfile.mkdtemp(prefix="dsh-mcp-call-")
if os.path.isdir(os.path.join(PET_HOME, "profiles")):
    shutil.copytree(os.path.join(PET_HOME, "profiles"), os.path.join(home, "profiles"))

# Clear debug log
try: os.remove(os.path.join(os.path.dirname(MCP), "pet_mcp_debug.log"))
except Exception: pass

patch = os.path.join(home, "mcp.patch.yml")
with open(patch, "w", encoding="utf-8") as f:
    f.write("""- id: mcp-manager
  config:
    servers:
      starry:
        transport: stdio
        command: "%s"
        args: ["%s"]
        enabled: true
        toolLoading: eager
""" % (PY.replace("\\", "/"), MCP.replace("\\", "/")))

# persona with the same tool-usage coda the pet appends, to test natural (unforced) calls
persona_patch = os.path.join(home, "persona.patch.yml")
persona = ("你是 Starry，一个住在用户桌面上的 Q 版少女桌宠。说话简短、可爱、口语化。"
           "你可以调用 set_emotion 工具来表达当下的情绪（开心/难过/惊讶/生气/思考/平静），"
           "当回复里情绪明显时调用一次，不需要在每次回复都调用。")
def q(s): return '"' + s.replace("\\", "/").replace('"', '\\"') + '"'
with open(persona_patch, "w", encoding="utf-8") as f:
    f.write("- id: system-prompt\n  config:\n    personaPrefix: " + q(persona) + "\n")
print("patch:\n" + open(patch, encoding="utf-8").read())

env = os.environ.copy()
env["DSH_HOME"] = home
env["DEEPSEEK_API_KEY"] = api_key or "sk-probe"
env["DSH_PERMISSION_MODE"] = "danger-full-access"

proc = subprocess.Popen(
    [EXE, "--profile", "sdk", "--patch", patch, "--patch", persona_patch], cwd=home, env=env,
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    creationflags=0x08000000,
)
frames = []
def rd_out():
    for line in proc.stdout:
        try: frames.append(json.loads(line.decode("utf-8","replace")))
        except Exception: pass
def rd_err():
    for line in proc.stderr:
        s = line.decode("utf-8","replace").strip()
        if s and "api" not in s.lower() and "key" not in s.lower():
            print("ERR", s[:200])
threading.Thread(target=rd_out, daemon=True).start()
threading.Thread(target=rd_err, daemon=True).start()

seq=[0]
def send(method, params=None, wait=1.0):
    seq[0]+=1; mid=seq[0]
    f={"jsonrpc":"2.0","id":mid,"method":method}
    if params is not None: f["params"]=params
    proc.stdin.write((json.dumps(f,ensure_ascii=False)+"\n").encode()); proc.stdin.flush()
    dl=time.time()+wait
    while time.time()<dl:
        for x in frames:
            if x.get("id")==mid and ("result" in x or "error" in x): return x
        time.sleep(0.05)
    return None

time.sleep(3)
r = send("initialize", {"cwd":home,"provider":"deepseek-official","model":"deepseek-flash",
                        "reasoningEffort":"off","approvalRequests":False}, wait=8)
print("INIT:", json.dumps(r,ensure_ascii=False)[:200] if r else "TIMEOUT")
time.sleep(4)  # let MCP server connect & tools register

prompt = "哈哈太好了，我刚刚升职加薪啦！"
send("session/prompt", {"sessionId":"probe-mcp-call","contentBlocks":[{"type":"text","text":prompt}]}, wait=2)

# Wait for turn to finish
deadline=time.time()+70
while time.time()<deadline:
    if any(x.get("method")=="session.status" and str(x.get("params",{}).get("status","")).lower()=="idle" for x in frames):
        break
    time.sleep(0.3)

# Scan all events for tool calls
calls=[]
for x in frames:
    blob=json.dumps(x,ensure_ascii=False)
    if "set_emotion" in blob or "play_motion" in blob:
        calls.append(blob[:400])
print("\n=== TOOL CALL EVENTS (%d) ===" % len(calls))
for c in calls[:10]: print(c)

# MCP debug log
dbglog=os.path.join(os.path.dirname(MCP),"pet_mcp_debug.log")
if os.path.isfile(dbglog):
    print("\n=== MCP SERVER DEBUG LOG ===")
    print(open(dbglog,encoding="utf-8",errors="replace").read()[:3000])

proc.terminate()
try: proc.wait(timeout=4)
except Exception: proc.kill()
shutil.rmtree(home, ignore_errors=True)
print("DONE")
