"""Probe the bundled DSH runtime for a host-side tool-registration JSON-RPC method.

Starts the runtime exactly like PetDshRuntime does (isolated temp home, --profile sdk),
handshakes, then fires a batch of candidate `tools/*` / `tool/*` methods and records the
JSON-RPC error code/message for each. A real method returns a JSON shape other than
-32601 "Method not found"; that tells us whether route B (register a tool from Unity) is
even possible on the SDK transport, and with what method name.
"""
import json
import os
import shutil
import subprocess
import tempfile
import threading
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(ROOT, "Assets", "StreamingAssets", "dsh-runtime",
                   "deepseek-harness-sdk-runtime-win-x64.exe")
PET_HOME = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow",
                        "DefaultCompany", "Starry Desk Pet", "dsh-home")
CFG = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow",
                   "DefaultCompany", "Starry Desk Pet", "pet-config.json")

home = tempfile.mkdtemp(prefix="dsh-tool-probe-")
if os.path.isdir(os.path.join(PET_HOME, "profiles")):
    shutil.copytree(os.path.join(PET_HOME, "profiles"), os.path.join(home, "profiles"))

env = os.environ.copy()
env["DSH_HOME"] = home
env["DEEPSEEK_API_KEY"] = "sk-probe-placeholder"
env["DSH_PERMISSION_MODE"] = "danger-full-access"

proc = subprocess.Popen(
    [EXE, "--profile", "sdk"], cwd=home, env=env,
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    creationflags=0x08000000,  # CREATE_NO_WINDOW
)

frames = []
lock = threading.Lock()


def reader():
    for line in proc.stdout:
        try:
            frames.append(json.loads(line.decode("utf-8", "replace")))
        except Exception:
            pass


threading.Thread(target=reader, daemon=True).start()
time.sleep(3.0)

seq = [0]


def send(method, params=None, wait=1.2):
    seq[0] += 1
    mid = seq[0]
    frame = {"jsonrpc": "2.0", "id": mid, "method": method}
    if params is not None:
        frame["params"] = params
    proc.stdin.write((json.dumps(frame, ensure_ascii=False) + "\n").encode("utf-8"))
    proc.stdin.flush()
    deadline = time.time() + wait
    while time.time() < deadline:
        with lock:
            for f in frames:
                if f.get("id") == mid and ("result" in f or "error" in f):
                    return f
        time.sleep(0.05)
    return {"id": mid, "_timeout": True}


print("INIT:", json.dumps(send("initialize", {
    "cwd": home, "provider": "deepseek-official", "model": "deepseek-flash",
    "reasoningEffort": "off", "approvalRequests": False,
}, wait=6), ensure_ascii=False)[:500])

CANDIDATES = [
    "tools/list", "tools/register", "tools/add", "tools/define",
    "tool/register", "tool/list", "tool/add",
    "mcp/list", "mcp/servers", "mcp/add", "mcp/register",
    "runtime/tools", "agent/tools",
    "session/tools", "session/registerTool",
    "plugin/list", "plugin/enable", "plugin/add",
    "rpc/discover",  # standard JSON-RPC discovery
]

for method in CANDIDATES:
    res = send(method, {}, wait=0.9)
    if "_timeout" in res:
        print(f"{method:32s} -> TIMEOUT")
    elif "error" in res:
        e = res["error"]
        print(f"{method:32s} -> err {e.get('code')}: {str(e.get('message'))[:90]}")
    else:
        r = res.get("result")
        print(f"{method:32s} -> OK: {json.dumps(r, ensure_ascii=False)[:200]}")

try:
    proc.stdin.write((json.dumps({"jsonrpc": "2.0", "method": "shutdown"}) + "\n").encode())
    proc.stdin.flush()
except Exception:
    pass
time.sleep(1)
proc.terminate()
try:
    proc.wait(timeout=5)
except Exception:
    proc.kill()
shutil.rmtree(home, ignore_errors=True)
print("DONE")
