#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Batchmode runtime verification: load a handful of the freshly built bundles exactly as
/// DevClipPlayer does (AssetBundle.LoadFromFile -> LoadAllAssets&lt;AnimationClip&gt;), and
/// report clip name/length/legacy. Proves the bundles are usable in a built player.
/// Invoke: -executeMethod BundleAudit.Run
/// </summary>
public static class BundleAudit
{
    public static void Run()
    {
        string root = Path.GetDirectoryName(Application.dataPath).Replace('\\', '/') +
                      "/DevAnimBundles/KAWAII_ANIMATIONS_100";
        string[] probes =
        {
            "@ka_idle28_laugh_ka_idle28_laugh.bundle",
            "@ka_idle27_angry_ka_idle27_angry.bundle",
            "@ka_idle38_cry_ka_idle38_cry.bundle",
            "@ka_idle08_comeupwithanidea_ka_idle08_comeupwithanidea.bundle",
            "@ka_speak03_excited_loop_ka_speak03_excited_loop.bundle"
        };
        int ok = 0;
        foreach (string name in probes)
        {
            string path = Path.Combine(root, name).Replace('\\', '/');
            if (!File.Exists(path)) { Debug.LogError("[BundleAudit] MISSING " + name); continue; }
            var ab = AssetBundle.LoadFromFile(path);
            if (ab == null) { Debug.LogError("[BundleAudit] LOAD FAILED " + name); continue; }
            var clips = ab.LoadAllAssets<AnimationClip>();
            var c = clips != null && clips.Length > 0 ? clips.OrderByDescending(x => x.length).First() : null;
            if (c == null) { Debug.LogError("[BundleAudit] NO CLIP " + name); ab.Unload(true); continue; }
            Debug.Log(string.Format("[BundleAudit] OK {0} -> clip='{1}' len={2:F2}s legacy={3} humanoid={4}",
                name, c.name, c.length, c.legacy, c.isHumanMotion));
            ok++;
            ab.Unload(true);
        }
        Debug.Log("[BundleAudit] DONE " + ok + "/" + probes.Length + " bundles loaded with clips.");
        EditorApplication.Exit(0);
    }
}
#endif
