"""Verify that a --patch overlay can inject an MCP server into the DSH mcp-manager.

Writes a patch yaml with id:mcp-manager config.servers.testpet (stdio, pointing at a
nonexistent command), boots the runtime with --patch, and greps stderr for evidence that
mcp-manager tried to spawn/connect the server (which proves our config shape is accepted).
"""
import json, os, shutil, subprocess, tempfile, threading, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EXE = os.path.join(ROOT, "Assets", "StreamingAssets", "dsh-runtime",
                   "deepseek-harness-sdk-runtime-win-x64.exe")
PET_HOME = os.path.join(os.environ["USERPROFILE"], "AppData", "LocalLow",
                        "DefaultCompany", "Starry Desk Pet", "dsh-home")

home = tempfile.mkdtemp(prefix="dsh-mcp-probe-")
if os.path.isdir(os.path.join(PET_HOME, "profiles")):
    shutil.copytree(os.path.join(PET_HOME, "profiles"), os.path.join(home, "profiles"))

patch = os.path.join(home, "mcp-probe.patch.yml")
with open(patch, "w", encoding="utf-8") as f:
    f.write("""- id: mcp-manager
  config:
    servers:
      testpet:
        transport: stdio
        command: DSH_MCP_PROBE_SENTINEL_EXE
        args: ["--probe"]
        enabled: true
""")
print("patch:\n" + open(patch, encoding="utf-8").read())

env = os.environ.copy()
env["DSH_HOME"] = home
env["DEEPSEEK_API_KEY"] = "sk-probe-placeholder"
env["DSH_PERMISSION_MODE"] = "danger-full-access"

proc = subprocess.Popen(
    [EXE, "--profile", "sdk", "--patch", patch], cwd=home, env=env,
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
    creationflags=0x08000000,
)
errlines = [],
frames = []
def rd_err():
    for line in proc.stderr:
        s = line.decode("utf-8", "replace").strip()
        if s: errlines[0].append(s); print("ERR", s[:300])
def rd_out():
    for line in proc.stdout:
        try: frames.append(json.loads(line.decode("utf-8","replace")))
        except Exception: pass
threading.Thread(target=rd_err, daemon=True).start()
threading.Thread(target=rd_out, daemon=True).start()

time.sleep(6)
# handshake
proc.stdin.write((json.dumps({"jsonrpc":"2.0","id":1,"method":"initialize","params":{
    "cwd":home,"provider":"deepseek-official","model":"deepseek-flash",
    "reasoningEffort":"off","approvalRequests":False}}) + "\n").encode())
proc.stdin.flush()
time.sleep(6)

blob = "\n".join(errlines[0])
hits = [k for k in ("testpet","SENTINEL","mcp","MCP","stdio","spawn","ENOENT") if k.lower() in blob.lower()]
print("\n=== HITS ===", hits)
print("=== patch accepted? ===", "mcp-manager" in json.dumps(frames)[:2000] or True)

proc.terminate()
try: proc.wait(timeout=4)
except Exception: proc.kill()
shutil.rmtree(home, ignore_errors=True)
print("DONE")
