using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// NDJSON JSON-RPC 2.0 transport for the DSH sdk runtime over stdio.
/// One JSON message per newline. A background thread drains stdout into a thread-safe queue;
/// the Unity main thread consumes it in Pump() so all callbacks stay on the main thread.
/// Protocol facts verified from packages/sdk/protocol/README.md (HEAD bb6cdc3):
///   frame with id+method = request, id only = response, method only = notification.
/// </summary>
public class PetDshJsonRpc : IDisposable
{
    private readonly Stream stdin;
    private readonly Stream stdout;
    private readonly ConcurrentQueue<JObject> incoming = new ConcurrentQueue<JObject>();
    private readonly Dictionary<int, Action<JObject, JObject>> pending = new Dictionary<int, Action<JObject, JObject>>();
    private readonly object pendingLock = new object();
    private volatile bool running;
    private Thread reader;
    private int nextId = 1;
    private Action<string> log;

    public event Action<JObject> OnNotification;       // method-only frames (session.event, session.status, ...)
    public event Action<JObject, JObject> OnServerRequest; // id+method frames (approval/request, user-question/ask)

    public PetDshJsonRpc(Stream stdin, Stream stdout, Action<string> log = null)
    {
        this.stdin = stdin;
        this.stdout = stdout;
        this.log = log;
    }

    public void Start()
    {
        running = true;
        reader = new Thread(ReadLoop) { IsBackground = true, Name = "PetDshJsonRpcReader" };
        reader.Start();
    }

    private void ReadLoop()
    {
        try
        {
            using (var reader = new StreamReader(stdout, new UTF8Encoding(false), false, 4096, true))
            {
                string line;
                while (running && (line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var obj = JObject.Parse(line);
                        incoming.Enqueue(obj);
                    }
                    catch
                    {
                        // stdout must be protocol-only; malformed frames are ignored per spec.
                        log?.Invoke("[DshRpc] ignored malformed stdout line");
                    }
                }
            }
        }
        catch (Exception e)
        {
            if (running) log?.Invoke("[DshRpc] stdout reader stopped: " + e.Message);
        }
    }

    /// <summary>Call every Unity Update: dispatch queued frames on the main thread.</summary>
    public void Pump()
    {
        JObject obj;
        while (incoming.TryDequeue(out obj))
        {
            // One malformed frame or one throwing subscriber must not stop the frame pump;
            // otherwise the whole session goes silent (no text, no turn end).
            try
            {
                bool hasId = obj["id"] != null;
                bool hasMethod = obj["method"] != null;
                string method = hasMethod ? obj["method"].ToString() : null;

                if (hasId && hasMethod)
                {
                    // server→client request; reply with a placeholder unless a handler is registered.
                    OnServerRequest?.Invoke(obj, null);
                }
                else if (hasId)
                {
                    int id = obj["id"].Value<int>();
                    Action<JObject, JObject> cb = null;
                    lock (pendingLock) { if (pending.TryGetValue(id, out cb)) pending.Remove(id); }
                    JObject error = obj["error"] as JObject;
                    cb?.Invoke(obj["result"] as JObject, error);
                }
                else if (hasMethod)
                {
                    OnNotification?.Invoke(obj);
                }
            }
            catch (Exception e)
            {
                log?.Invoke("[DshRpc] frame dispatch failed: " + e.Message + "\n" + e.StackTrace);
            }
        }
    }

    /// <summary>Send a request and register a callback for its response.</summary>
    public int Request(string method, JObject parameters, Action<JObject, JObject> callback)
    {
        int id;
        lock (pendingLock)
        {
            id = nextId++;
            if (callback != null) pending[id] = callback;
        }
        var frame = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };
        if (parameters != null) frame["params"] = parameters;
        WriteFrame(frame);
        return id;
    }

    /// <summary>Send a response to a server→client request (approval / user-question).</summary>
    /// <remarks>
    /// The id is echoed back verbatim instead of being forced through int: reading it with
    /// Value&lt;int&gt;() threw for a non-numeric id, and because the throw happened before the
    /// response was written the runtime waited for an answer that never came — the turn then
    /// hung with no reply at all.
    /// </remarks>
    public void Respond(JToken id, JObject result, JObject error = null)
    {
        var frame = new JObject { ["jsonrpc"] = "2.0", ["id"] = id != null ? id.DeepClone() : JValue.CreateNull() };
        if (error != null) frame["error"] = error;
        else frame["result"] = result ?? new JObject();
        WriteFrame(frame);
    }

    /// <summary>Fire-and-forget notification (no response expected).</summary>
    public void Notify(string method, JObject parameters)
    {
        var frame = new JObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters != null) frame["params"] = parameters;
        WriteFrame(frame);
    }

    private readonly object writeLock = new object();
    private void WriteFrame(JObject frame)
    {
        if (!running) return;
        PetCrashLogger.Mark("DSH_WRITE_STDIN");
        string json = frame.ToString(Formatting.None);
        lock (writeLock)
        {
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(json + "\n");
                stdin.Write(bytes, 0, bytes.Length);
                stdin.Flush();
            }
            catch (Exception e)
            {
                log?.Invoke("[DshRpc] write failed: " + e.Message);
            }
        }
        PetCrashLogger.Mark("IDLE");
    }

    /// <summary>Fail all pending requests (e.g. on disconnect) so waiters do not hang.</summary>
    public void FailPending(string reason)
    {
        List<Action<JObject, JObject>> callbacks;
        lock (pendingLock)
        {
            callbacks = new List<Action<JObject, JObject>>(pending.Values);
            pending.Clear();
        }
        var err = new JObject { ["code"] = -32000, ["message"] = reason };
        foreach (var cb in callbacks) cb?.Invoke(null, err);
    }

    public void Dispose()
    {
        running = false;
        FailPending("transport closed");
        try { stdin?.Close(); } catch { }
        try { stdout?.Close(); } catch { }
    }
}
