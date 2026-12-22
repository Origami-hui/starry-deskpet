"""Probe the bundled DSH runtime to find the accepted image content-block shape.

Uses an isolated temporary DSH_HOME (profile files copied from the pet's home, sessions NOT
copied) so the running pet's session store is never touched. Starts the runtime exactly the way
PetDshRuntime does, handshakes, then sends one image block in the first format that the official
SDK documents. Prints every protocol frame so we can see the exact accept/reject reason.
"""
import base64
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(ROOT, "Assets", "StreamingAssets", "dsh-runtime", "deepseek-harness-sdk-runtime-win-x64.exe")
PET_HOME = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow", "DefaultCompany", "Starry Desk Pet", "dsh-home")
CFG = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow", "DefaultCompany", "Starry Desk Pet", "pet-config.json")
IMG = os.path.join(ROOT, "Assets", "Pet", "Icons", "AppIcon.png")

with open(CFG, encoding="utf-8-sig") as f:
    api_key = json.load(f).get("apiKey", "")

home = tempfile.mkdtemp(prefix="dsh-img-probe-")
shutil.copytree(os.path.join(PET_HOME, "profiles"), os.path.join(home, "profiles"))
print("temp home:", home)

env = os.environ.copy()
env["DSH_HOME"] = home
env["DEEPSEEK_API_KEY"] = api_key
env["DSH_PERMISSION_MODE"] = "danger-full-access"

proc = subprocess.Popen(
    [EXE, "--profile", "sdk"],
    cwd=home, env=env,
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
)

frames = []
def read_stdout():
    for raw in proc.stdout:
        line = raw.decode("utf-8", "replace").strip()
        if not line:
            continue
        frames.append(line)
        print("<<", line[:600])
threading.Thread(target=read_stdout, daemon=True).start()

def read_stderr():
    for raw in proc.stderr:
        line = raw.decode("utf-8", "replace").strip()
        if line and "api" not in line.lower() and "key" not in line.lower():
            print("ERR", line[:300])
threading.Thread(target=read_stderr, daemon=True).start()

def send(obj):
    data = json.dumps(obj, ensure_ascii=False).encode("utf-8") + b"\n"
    proc.stdin.write(data)
    proc.stdin.flush()
    print(">>", json.dumps(obj, ensure_ascii=False)[:400])

def wait_for(pred, timeout=60):
    t0 = time.time()
    while time.time() - t0 < timeout:
        for line in frames:
            try:
                obj = json.loads(line)
            except Exception:
                continue
            if pred(obj):
                return obj
        time.sleep(0.2)
    return None

time.sleep(3)
send({"jsonrpc": "2.0", "id": 1, "method": "initialize",
      "params": {"cwd": home, "provider": "deepseek-official", "model": "deepseek-flash",
                 "reasoningEffort": "off", "approvalRequests": False}})
init = wait_for(lambda o: o.get("id") == 1 and ("result" in o or "error" in o), 30)
print("INIT:", "ok" if init and "result" in init else init)
if not init or "error" in init:
    proc.terminate(); shutil.rmtree(home, ignore_errors=True); sys.exit(1)

with open(IMG, "rb") as f:
    b64 = base64.b64encode(f.read()).decode("ascii")

block = {"type": "image", "data": b64, "mimeType": "image/png"}
send({"jsonrpc": "2.0", "id": 2, "method": "session/prompt",
      "params": {"sessionId": "probe-image", "contentBlocks": [
          {"type": "text", "text": "这张图里是什么？用一句话描述。"}, block]}})
prompt = wait_for(lambda o: o.get("id") == 2 and ("result" in o or "error" in o), 30)
print("PROMPT ACK:", prompt)

# Wait for the agent turn to finish and collect any assistant text / errors.
final = wait_for(lambda o: o.get("method") == "session.status" and
                 str(o.get("params", {}).get("status", "")).lower() == "idle", 90)
texts = []
for line in frames:
    try:
        o = json.loads(line)
    except Exception:
        continue
    p = o.get("params", {}) or {}
    if o.get("method") == "session.event":
        evt = p.get("event", {}) if isinstance(p.get("event"), dict) else p
        blob = json.dumps(evt, ensure_ascii=False)
        if "image" in blob.lower() and ("reject" in blob.lower() or "unsupported" in blob.lower() or "error" in blob.lower()):
            print("IMAGE ERROR EVENT:", blob[:500])
        if "text" in blob and "assistant" in blob.lower():
            texts.append(blob[:500])

print("FINAL STATUS:", final)
print("ASSISTANT HITS:", len(texts))
for t in texts[-3:]:
    print("TEXT:", t)

proc.terminate()
try:
    proc.wait(timeout=5)
except Exception:
    proc.kill()
shutil.rmtree(home, ignore_errors=True)
print("DONE")
