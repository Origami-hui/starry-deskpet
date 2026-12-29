using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Selects the active harness backend by priority and degrades at turn boundaries.
/// Local is always the last resort so the pet always has a brain (PRD F1/F2/F8).
/// Holds no protocol / process logic of its own.
/// </summary>
public class HarnessRegistry
{
    private readonly List<IHarnessBackend> backends = new List<IHarnessBackend>();
    private readonly HashSet<string> disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private IHarnessBackend current;
    private HarnessContext ctx;
    private Action<HarnessEvent> sink;
    private bool warnedOnce;

    /// <summary>Ordered backend ids, e.g. ["dsh","local"]. Unknown ids are ignored.</summary>
    public List<string> BackendOrder = new List<string> { "dsh", "local" };

    public IHarnessBackend Current { get { return current; } }

    public void Register(IHarnessBackend backend)
    {
        if (backend == null || backends.Any(b => b.Id == backend.Id)) return;
        backends.Add(backend);
    }

    public IHarnessBackend Find(string id)
    {
        return backends.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Initialize all backends in priority order; pick the first available one.</summary>
    public IHarnessBackend Initialize(HarnessContext context, Action<HarnessEvent> eventSink)
    {
        ctx = context;
        sink = eventSink;
        warnedOnce = false;

        foreach (var id in BackendOrder)
        {
            var b = Find(id);
            if (b == null) continue;
            // 不在后端序列里的后端（如大脑选"无"时的 DSH）不要初始化——DSH 会拉起一个后台进程，
            // 即使最终不被选中也白白占用资源，且一旦启动失败会误报后端不可用。
            if (!IsInOrder(b.Id)) { b.Shutdown(); continue; }
            try
            {
                b.OnEvent -= OnBackendEvent;
                b.OnEvent += OnBackendEvent;
                b.Initialize(ctx);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Harness] init " + b.Id + " failed: " + e.Message);
            }
        }

        current = PickAvailable();
        if (current == null)
        {
            // Local is registered by the controller and must always be usable. If somehow none is,
            // surface the condition instead of leaving a null brain.
            Debug.LogError("[Harness] no backend available; falling back to first registered");
            current = backends.FirstOrDefault();
            if (current != null)
            {
                try { current.Initialize(ctx); } catch { }
            }
        }
        Debug.Log("[Harness] active backend = " + (current != null ? current.Id : "<none>"));
        return current;
    }

    private bool IsInOrder(string id)
    {
        foreach (var s in BackendOrder)
            if (string.Equals(s, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private IHarnessBackend PickAvailable()
    {
        foreach (var id in BackendOrder)
        {
            if (disabled.Contains(id)) continue;
            var b = Find(id);
            if (b != null && b.IsAvailable) return b;
        }
        // 序列里没有任何可用后端时，绝不回退到序列外的后端（比如大脑选"无"时的 DSH）。
        return null;
    }

    private void OnBackendEvent(HarnessEvent ev)
    {
        var unavailable = ev as BackendUnavailableEvent;
        if (unavailable != null)
        {
            HandleUnavailable(unavailable);
            return;
        }
        // Only forward events from the active backend: a background backend must not paint
        //气泡 into the conversation while it is not the selected brain.
        // Events are raised by whichever backend is current; each backend only emits while active.
        sink?.Invoke(ev);
    }

    private void HandleUnavailable(BackendUnavailableEvent ev)
    {
        // Find which backend raised it via the sender is not available in the event; instead
        // mark the current one disabled and degrade at the next boundary.
        // Local is the eternal fallback and is never disabled - it may fail a single request
        // (HTTP error) without becoming unusable.
        var failed = current;
        if (failed != null && failed.Id != "local")
        {
            disabled.Add(failed.Id);
            Debug.LogWarning("[Harness] backend " + failed.Id + " unavailable: " + ev.Reason);
        }
        var next = PickAvailable();
        if (next != null && next != current)
        {
            current = next;
            if (!warnedOnce)
            {
                warnedOnce = true;
                ctx?.Notify?.Invoke("AI模式配置已切换", "已切换到 " + next.DisplayName + "，" + ReasonLabel(ev.Reason));
            }
            Debug.Log("[Harness] degraded to " + current.Id);
        }
        else if (failed != null)
        {
            // failed was the last one; re-enable Local as the eternal fallback.
            var local = Find("local");
            if (local != null && local != current)
            {
                current = local;
                Debug.Log("[Harness] last-resort fallback to local");
            }
        }
        sink?.Invoke(ev);
    }

    private static string ReasonLabel(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return "基础功能照常可用。";
        if (reason.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0)
            return "请检查 API Key，基础功能照常可用。";
        if (reason.IndexOf("runtime", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reason.IndexOf("exe", StringComparison.OrdinalIgnoreCase) >= 0)
            return "未找到运行时，基础功能照常可用。";
        return "基础功能照常可用。";
    }

    /// <summary>Called at the start of each turn: if current is disabled, switch first.</summary>
    public void EnsureBoundary()
    {
        if (current == null || disabled.Contains(current.Id))
        {
            var next = PickAvailable() ?? Find("local");
            if (next != null) current = next;
        }
    }

    public void Send(string text, TurnOptions options)
    {
        EnsureBoundary();
        if (current == null) { sink?.Invoke(new BackendUnavailableEvent("没有可用的AI模式配置")); return; }
        current.Send(text, options);
    }

    public void Cancel() { if (current != null) current.Cancel(); }

    public void Shutdown()
    {
        foreach (var b in backends)
        {
            try
            {
                // Backends are MonoBehaviours reused across ApplyConfig rebuilds. Detach this
                // registry's handler before shutting down: otherwise a new HarnessRegistry adds
                // a second OnBackendEvent subscriber to the same DshBackend, and every event
                // (traces, ProactiveTurnDoneEvent) is delivered twice -> duplicate WeChat pushes.
                b.OnEvent -= OnBackendEvent;
                b.Shutdown();
            }
            catch (Exception e) { Debug.LogWarning("[Harness] shutdown " + b.Id + ": " + e.Message); }
        }
    }

    /// <summary>Capabilities of the active backend - UI reads this, never the concrete type.</summary>
    public HarnessCapability CurrentCapabilities
    {
        get { return current != null ? current.Capabilities : HarnessCapability.None; }
    }

    public void SetOrder(IEnumerable<string> order)
    {
        if (order == null) return;
        // De-duplicate: a settings round-trip once produced ["dsh","local","dsh","local","local"],
        // which made Initialize handshake the same DSH process repeatedly.
        var list = order.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        if (list.Count == 0) return;
        BackendOrder = list;
    }

    /// <summary>
    /// Ask every backend to forget its own conversation state. The pet's chat list and the
    /// backend's session are two different things: DSH keeps a resumable transcript on disk, so
    /// without this a brand new chat still resumed the previous one's context.
    /// </summary>
    public void NewSession()
    {
        foreach (var b in backends)
        {
            try { b.NewSession(); }
            catch (Exception e) { Debug.LogWarning("[Harness] new session on " + b.Id + " failed: " + e.Message); }
        }
    }

    /// <summary>Re-enable all backends (e.g. after config change) and re-pick.</summary>
    public void Reset()
    {
        disabled.Clear();
        warnedOnce = false;
        current = PickAvailable() ?? Find("local");
    }
}
