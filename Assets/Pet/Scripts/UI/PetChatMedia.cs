using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

/// <summary>
/// Renders multimodal content returned by the model inside chat bubbles: images (data URL,
/// local file or http) and Mermaid flowcharts (a compact node/arrow diagram drawn with uGUI).
///
/// Everything is built from code like the rest of the pet UI — no prefabs or external image
/// assets. Sprites are cached by URL so a log rebuild does not re-download the same picture.
/// </summary>
public static class PetChatMedia
{
    private const float ContentWidth = 210f;   // BubbleWidth (236) minus the bubble's 13px padding ×2
    private const float NodeWidth = 158f;
    private const float NodeHeight = 28f;
    private const float NodeStep = 58f;

    private static readonly Dictionary<string, Sprite> Cache = new Dictionary<string, Sprite>();
    private static readonly Regex Edge = new Regex(
        @"(?<from>[A-Za-z][A-Za-z0-9_]*)(?:\[[^\]]*\]|\{[^}]*\}|\([^)]*\))?\s*--+>\s*(?<to>[A-Za-z][A-Za-z0-9_]*)(?:\[[^\]]*\]|\{[^}]*\}|\([^)]*\))?",
        RegexOptions.Compiled);
    private static readonly Regex NodeDef = new Regex(
        @"(?<id>[A-Za-z][A-Za-z0-9_]*)(?:\[(?<box>[^\]]*)\]|\{(?<diamond>[^}]*)\}|\((?<round>[^)]*)\))?",
        RegexOptions.Compiled);

    public static void AddImage(Transform parent, string url, string alt)
    {
        if (string.IsNullOrEmpty(url)) return;
        var holder = new GameObject("ChatImage", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        holder.transform.SetParent(parent, false);
        var rect = (RectTransform)holder.transform;
        var img = holder.GetComponent<Image>();
        img.color = Color.white;
        img.preserveAspect = true;
        img.raycastTarget = false;

        var le = holder.GetComponent<LayoutElement>();
        le.preferredWidth = ContentWidth;
        le.minWidth = ContentWidth;
        le.preferredHeight = 110f;
        rect.sizeDelta = new Vector2(ContentWidth, 110f);

        Sprite cached;
        if (Cache.TryGetValue(url, out cached) && cached != null)
        {
            Apply(img, rect, le, cached, url);
            return;
        }

        PetChatMediaLoader.Ensure().Load(url, sprite =>
        {
            if (img == null) return;
            if (sprite == null)
            {
                img.gameObject.SetActive(false);
                le.preferredHeight = 22f;
                rect.sizeDelta = new Vector2(ContentWidth, 22f);
                var fail = PetUIFactory.Label(parent,
                    "图片无法显示：" + (string.IsNullOrEmpty(alt) ? Short(url) : alt),
                    10, PetUIFactory.TextFaint, TextAnchor.UpperLeft);
                fail.lineSpacing = 1f;
                return;
            }
            Apply(img, rect, le, sprite, url);
        });
    }

    private static void Apply(Image img, RectTransform rect, LayoutElement le, Sprite sprite, string url)
    {
        if (!Cache.ContainsKey(url)) Cache[url] = sprite;
        img.sprite = sprite;
        img.type = Image.Type.Simple;
        float aspect = sprite.rect.width / Mathf.Max(1f, sprite.rect.height);
        float h = Mathf.Clamp(ContentWidth / aspect, 80f, 220f);
        le.preferredHeight = h;
        rect.sizeDelta = new Vector2(ContentWidth, h);
    }

    /// <summary>Draw a compact Mermaid flowchart. Unknown syntax degrades to a readable code card.</summary>
    public static void AddFlowChart(Transform parent, string code)
    {
        if (string.IsNullOrEmpty(code)) return;

        var nodes = new List<Node>();
        var edges = new List<EdgeLink>();
        string[] lines = code.Replace("\r", "").Split('\n');
        bool hasEdge = false;
        foreach (string line in lines)
        {
            string t = line.Trim();
            if (t.Length == 0) continue;
            if (t.StartsWith("graph ", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("flowchart ", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (Match e in Edge.Matches(t))
            {
                edges.Add(new EdgeLink { from = FindNode(nodes, e.Groups["from"].Value), to = FindNode(nodes, e.Groups["to"].Value) });
                hasEdge = true;
            }
            if (Edge.IsMatch(t)) continue;
            foreach (Match n in NodeDef.Matches(t))
            {
                string id = n.Groups["id"].Value;
                if (id == "graph" || id == "flowchart") continue;
                string label = n.Groups["box"].Success ? n.Groups["box"].Value
                             : n.Groups["diamond"].Success ? n.Groups["diamond"].Value
                             : n.Groups["round"].Success ? n.Groups["round"].Value
                             : id;
                var node = FindNode(nodes, id);
                node.label = label;
                node.decision = n.Groups["diamond"].Success;
            }
        }

        // Edges may reference a node before its own line; labels are filled on second pass.
        foreach (string line in lines)
        {
            string t = line.Trim();
            if (t.Length == 0 || Edge.IsMatch(t)) continue;
            foreach (Match n in NodeDef.Matches(t))
            {
                string id = n.Groups["id"].Value;
                if (id == "graph" || id == "flowchart") continue;
                var node = FindNode(nodes, id);
                if (string.IsNullOrEmpty(node.label) || node.label == id)
                {
                    node.label = n.Groups["box"].Success ? n.Groups["box"].Value
                               : n.Groups["diamond"].Success ? n.Groups["diamond"].Value
                               : n.Groups["round"].Success ? n.Groups["round"].Value : id;
                    node.decision = n.Groups["diamond"].Success;
                }
            }
        }

        if (nodes.Count == 0)
        {
            var fallback = PetUIFactory.Label(parent, "```mermaid\n" + code + "\n```", 11,
                PetUIFactory.TextDim, TextAnchor.UpperLeft);
            fallback.lineSpacing = 1.1f;
            return;
        }

        // Order by first appearance in the edges, then append isolated nodes.
        var order = new List<Node>();
        if (hasEdge)
        {
            foreach (var e in edges)
            {
                if (!order.Contains(e.from)) order.Add(e.from);
                if (!order.Contains(e.to)) order.Add(e.to);
            }
        }
        foreach (var n in nodes) if (!order.Contains(n)) order.Add(n);
        if (order.Count > 12)
        {
            var many = PetUIFactory.Label(parent, "流程图节点过多（" + order.Count + "），仅显示前 12 个",
                10, PetUIFactory.TextFaint, TextAnchor.UpperLeft);
            order = order.GetRange(0, 12);
        }

        float height = order.Count * NodeStep + 6f;
        var holder = new GameObject("MermaidFlow", typeof(RectTransform));
        holder.transform.SetParent(parent, false);
        var rect = (RectTransform)holder.transform;
        rect.sizeDelta = new Vector2(ContentWidth, height);
        var le = holder.AddComponent<LayoutElement>();
        le.preferredWidth = ContentWidth;
        le.minWidth = ContentWidth;
        le.preferredHeight = height;
        le.minHeight = height;

        for (int i = 0; i < order.Count; i++)
        {
            float y = -i * NodeStep - 4f;
            if (i > 0)
            {
                // Edge: thin line plus a small arrow glyph, centred between two nodes.
                var line = new GameObject("Edge", typeof(RectTransform), typeof(Image));
                line.transform.SetParent(holder.transform, false);
                var lr = (RectTransform)line.transform;
                lr.anchorMin = lr.anchorMax = new Vector2(0.5f, 1f);
                lr.pivot = new Vector2(0.5f, 1f);
                lr.sizeDelta = new Vector2(2f, NodeStep - NodeHeight - 6f);
                lr.anchoredPosition = new Vector2(0f, y + NodeHeight + 2f);
                var li = line.GetComponent<Image>();
                li.color = PetUIFactory.KeyFlat(PetUIFactory.TextFaint);
                li.raycastTarget = false;

                var arrow = PetUIFactory.Label(holder.transform, "▼", 10, PetUIFactory.Accent,
                    TextAnchor.MiddleCenter, false);
                var ar = (RectTransform)arrow.transform;
                ar.anchorMin = ar.anchorMax = new Vector2(0.5f, 1f);
                ar.pivot = new Vector2(0.5f, 1f);
                ar.sizeDelta = new Vector2(16f, 12f);
                ar.anchoredPosition = new Vector2(0f, y - 6f);
            }

            var plate = PetUIFactory.Card(holder.transform, "FlowNode", 8, Color.white,
                order[i].decision ? PetUIFactory.Accent : PetUIFactory.BorderColor);
            var pr = plate;
            pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 1f);
            pr.pivot = new Vector2(0.5f, 1f);
            pr.sizeDelta = new Vector2(NodeWidth, NodeHeight);
            pr.anchoredPosition = new Vector2(0f, y);

            var text = PetUIFactory.Label(plate, order[i].label, 11, PetUIFactory.TextMain,
                TextAnchor.MiddleCenter, true);
            PetUIFactory.Stretch((RectTransform)text.transform, 6f, 2f, 6f, 2f);
        }
    }

    private static Node FindNode(List<Node> list, string id)
    {
        foreach (var n in list) if (n.id == id) return n;
        var added = new Node { id = id, label = id };
        list.Add(added);
        return added;
    }

    private static string Short(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        return url.Length > 48 ? url.Substring(0, 48) + "…" : url;
    }

    private class Node { public string id; public string label; public bool decision; }
    private class EdgeLink { public Node from; public Node to; }
}

/// <summary>Coroutine host for image downloads; cached sprites make repeated renders cheap.</summary>
public sealed class PetChatMediaLoader : MonoBehaviour
{
    private static PetChatMediaLoader instance;

    public static PetChatMediaLoader Ensure()
    {
        if (instance != null) return instance;
        var go = new GameObject("PetChatMediaLoader");
        instance = go.AddComponent<PetChatMediaLoader>();
        return instance;
    }

    public void Load(string url, Action<Sprite> done)
    {
        StartCoroutine(LoadRoutine(url, done));
    }

    private IEnumerator LoadRoutine(string url, Action<Sprite> done)
    {
        Sprite sprite = null;
        UnityWebRequest http = null;
        try
        {
            if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                int comma = url.IndexOf(',');
                if (comma > 0 && url.Substring(0, comma).Contains(";base64"))
                {
                    byte[] bytes = Convert.FromBase64String(url.Substring(comma + 1));
                    sprite = FromBytes(bytes, url);
                }
            }
            else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                http = UnityWebRequestTexture.GetTexture(url);
                http.timeout = 12;
            }
            else
            {
                string path = url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)
                    ? url.Substring(8) : url;
                if (!File.Exists(path))
                    path = Path.Combine(Application.persistentDataPath, Path.GetFileName(path));
                if (File.Exists(path)) sprite = FromBytes(File.ReadAllBytes(path), url);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ChatMedia] load failed: " + e.Message);
            sprite = null;
        }

        // yield is deliberately outside try/catch: C# forbids yielding inside a try with catch.
        if (http != null)
        {
            yield return http.SendWebRequest();
            try
            {
                if (http.result == UnityWebRequest.Result.Success)
                {
                    var tex = ((DownloadHandlerTexture)http.downloadHandler).texture;
                    sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                        new Vector2(0.5f, 0.5f), 100f);
                    sprite.name = url;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[ChatMedia] http image failed: " + e.Message);
                sprite = null;
            }
            http.Dispose();
        }

        if (done != null) done(sprite);
    }

    private static Sprite FromBytes(byte[] bytes, string url)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!tex.LoadImage(bytes)) { UnityEngine.Object.Destroy(tex); return null; }
        var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
        sprite.name = url;
        return sprite;
    }
}
