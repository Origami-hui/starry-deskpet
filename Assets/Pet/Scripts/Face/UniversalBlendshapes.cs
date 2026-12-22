using UnityEngine;
using VRM;
using UniVRM10;
using System.Collections.Generic;

[DisallowMultipleComponent]
public class UniversalBlendshapes : MonoBehaviour
{
    [Header("Universal Preview")]
    [Range(0f, 1f)] public float Blink, Blink_L, Blink_R, LookUp, LookDown, LookLeft, LookRight, Neutral;
    [Range(0f, 1f)] public float A, I, U, E, O, Joy, Angry, Sorrow, Fun;
    public float fadeSpeed = 5f, safeTimeout = 2f, minHoldTime = 0.1f;

    private VRMBlendShapeProxy proxy0; private Vrm10Instance vrm1; private Vrm10RuntimeExpression expr1;
    private class BlendState { public float value, lastInput, lastUpdateTime, holdUntil; }

    private readonly Dictionary<string, BlendState> states = new();
    private readonly List<KeyValuePair<BlendShapeKey, float>> reusableList = new();

    private static readonly string[] keys = new[]
    {
        "Blink", "Blink_L", "Blink_R",
        "LookUp", "LookDown", "LookLeft", "LookRight",
        "Neutral", "A", "I", "U", "E", "O",
        "Joy", "Angry", "Sorrow", "Fun"
    };

    private static readonly BlendShapePreset[] vrm0Presets = new[]
    {
        BlendShapePreset.Blink, BlendShapePreset.Blink_L, BlendShapePreset.Blink_R,
        BlendShapePreset.LookUp, BlendShapePreset.LookDown, BlendShapePreset.LookLeft, BlendShapePreset.LookRight,
        BlendShapePreset.Neutral,
        BlendShapePreset.A, BlendShapePreset.I, BlendShapePreset.U, BlendShapePreset.E, BlendShapePreset.O,
        BlendShapePreset.Joy, BlendShapePreset.Angry, BlendShapePreset.Sorrow, BlendShapePreset.Fun
    };
    // BlendShapeKey.CreateFromPreset allocates a struct per preset per frame otherwise; build
    // the keys once. Each entry is a (key, value) pair whose value we refresh in place.
    private static readonly BlendShapeKey[] vrm0Keys = BuildVrm0Keys();
    private static readonly KeyValuePair<BlendShapeKey, float>[] vrm0Pairs = BuildVrm0Pairs();

    private static BlendShapeKey[] BuildVrm0Keys()
    {
        var arr = new BlendShapeKey[vrm0Presets.Length];
        for (int i = 0; i < arr.Length; i++) arr[i] = BlendShapeKey.CreateFromPreset(vrm0Presets[i]);
        return arr;
    }

    private static KeyValuePair<BlendShapeKey, float>[] BuildVrm0Pairs()
    {
        var arr = new KeyValuePair<BlendShapeKey, float>[vrm0Keys.Length];
        for (int i = 0; i < arr.Length; i++) arr[i] = new KeyValuePair<BlendShapeKey, float>(vrm0Keys[i], 0f);
        return arr;
    }

    private static readonly Dictionary<string, string> vrm10KeyMap = new()
    {
        { "A", "aa" }, { "I", "ih" }, { "U", "ou" }, { "E", "ee" }, { "O", "oh" },
        { "Joy", "happy" }, { "Angry", "angry" }, { "Sorrow", "sad" }, { "Fun", "relaxed" },
        { "Blink", "blink" }, { "Blink_L", "blinkLeft" }, { "Blink_R", "blinkRight" },
        { "LookUp", "lookUp" }, { "LookDown", "lookDown" }, { "LookLeft", "lookLeft" }, { "LookRight", "lookRight" },
        { "Neutral", "neutral" }
    };

    private readonly Dictionary<string, ExpressionKey> vrm1ExpressionKeyMap = new();
    private readonly float[] valueCache = new float[keys.Length];
    private float nextRefRetry;
    private bool vrm0AppliedOnce;

    private void Awake()
    {
        for (int i = 0; i < keys.Length; i++)
            states[keys[i]] = new BlendState();
        ResolveRefs();
    }

    /// <summary>
    /// Vrm10Instance builds its Runtime during OnEnable, and this component is added at runtime by
    /// VRMLoader after the model already exists. Caching the runtime expression once in Awake used
    /// to latch null forever, which silently disabled every expression. Retry until it resolves.
    /// </summary>
    private void ResolveRefs()
    {
        if (proxy0 == null) proxy0 = GetComponent<VRMBlendShapeProxy>();
        if (vrm1 == null) vrm1 = GetComponentInChildren<Vrm10Instance>(true);
        if (vrm1 != null && expr1 == null) expr1 = vrm1.Runtime?.Expression;

        if (expr1 == null) return;

        vrm1ExpressionKeyMap.Clear();
        foreach (var k in expr1.ExpressionKeys)
        {
            if (!vrm1ExpressionKeyMap.ContainsKey(k.Name))
                vrm1ExpressionKeyMap[k.Name] = k;
        }

        ReportUnboundChannels();
    }

    /// <summary>
    /// A VRM can declare all 18 preset expressions while binding almost none of them to actual
    /// blend shapes. Those channels accept SetWeight and do nothing, which reads as "expressions
    /// are broken". Say it once, up front, instead of leaving it a mystery.
    /// </summary>
    private void ReportUnboundChannels()
    {
        if (vrm1 == null || vrm1.Vrm == null || vrm1.Vrm.Expression == null) return;

        var bound = new List<string>();
        var empty = new List<string>();
        foreach (var (preset, clip) in vrm1.Vrm.Expression.Clips)
        {
            if (clip == null) continue;
            int binds = clip.MorphTargetBindings != null ? clip.MorphTargetBindings.Length : 0;
            if (binds > 0) bound.Add(preset.ToString());
            else empty.Add(preset.ToString());
        }

        Debug.Log("[Expressions] bound=" + bound.Count + " [" + string.Join(", ", bound) + "]" +
                  "  unbound=" + empty.Count + " [" + string.Join(", ", empty) + "]");
        if (empty.Count > 0)
            Debug.LogWarning("[Expressions] this avatar has no blend shapes for: " +
                             string.Join(", ", empty) + " - those expressions cannot ever show.");
    }

    private void LateUpdate()
    {
        // Half-second retry: cheap enough to run every frame, fast enough to catch a model that
        // finished initialising a few frames after this component was injected.
        if (expr1 == null && proxy0 == null && Time.time >= nextRefRetry)
        {
            nextRefRetry = Time.time + 0.5f;
            ResolveRefs();
        }

        float now = Time.time;
        float dt = Time.deltaTime;

        for (int i = 0; i < keys.Length; i++)
        {
            string key = keys[i];
            float input = valueCache[i] = GetInputValue(i);
            UpdateState(key, input, now, dt);
        }

        if (proxy0 != null)
        {
            // VRM0's Apply walks every bound material/blend shape. Skip the whole SetValues+Apply
            // path when no expression changed (the pet is idle most of the time), and refresh the
            // pre-built pair array in place instead of allocating keys and a list each frame.
            bool anyChanged = !vrm0AppliedOnce;
            for (int i = 0; i < vrm0Pairs.Length; i++)
            {
                float v = states[keys[i]].value;
                if (!Mathf.Approximately(v, vrm0Pairs[i].Value))
                {
                    vrm0Pairs[i] = new KeyValuePair<BlendShapeKey, float>(vrm0Keys[i], v);
                    anyChanged = true;
                }
            }
            if (anyChanged)
            {
                proxy0.SetValues(vrm0Pairs);
                proxy0.Apply();
                vrm0AppliedOnce = true;
            }
        }
        else if (expr1 != null)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                if (!vrm10KeyMap.TryGetValue(key, out var mapped)) mapped = key;
                if (vrm1ExpressionKeyMap.TryGetValue(mapped, out var exprKey))
                {
                    expr1.SetWeight(exprKey, states[key].value);
                }
            }
        }
    }

    /// <summary>Debug helper for the self test.</summary>
    public string Describe()
    {
        string path = gameObject.name;
        for (var t = transform.parent; t != null; t = t.parent) path = t.name + "/" + path;

        return "at=" + path +
               " proxy0=" + (proxy0 != null) +
               " vrm1=" + (vrm1 != null) +
               " runtimeExpr=" + (expr1 != null) +
               " mappedKeys=" + vrm1ExpressionKeyMap.Count +
               " joy=" + Joy.ToString("0.00");
    }

    private float GetInputValue(int i) => i switch    {
        0 => Blink,
        1 => Blink_L,
        2 => Blink_R,
        3 => LookUp,
        4 => LookDown,
        5 => LookLeft,
        6 => LookRight,
        7 => Neutral,
        8 => A,
        9 => I,
        10 => U,
        11 => E,
        12 => O,
        13 => Joy,
        14 => Angry,
        15 => Sorrow,
        16 => Fun,
        _ => 0f
    };


    private void UpdateState(string key, float input, float now, float dt)
    {
        if (!states.TryGetValue(key, out var state)) return;

        bool changed = !Mathf.Approximately(input, state.lastInput);
        bool activelyDriven = !Mathf.Approximately(input, 0f);

        if (changed || activelyDriven)
        {
            state.lastInput = input;
            state.lastUpdateTime = now;
            state.value = input;
            state.holdUntil = now + minHoldTime;
        }
        else
        {
            if (now < state.holdUntil)
            {
                state.value = input;
            }
            else
            {
                float idleTime = now - state.lastUpdateTime;
                if (idleTime > safeTimeout)
                {
                    state.value = 0f;
                }
                else
                {
                    state.value = Mathf.MoveTowards(state.value, 0f, fadeSpeed * dt);
                }
            }
        }
    }
}
