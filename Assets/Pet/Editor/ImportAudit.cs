using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Batchmode-only audit of the freshly imported KAWAII animation FBX set.
/// Refreshes the AssetDatabase, then reports per-FBX AnimationClip count and
/// Humanoid rig status. Purely read-only; never modifies assets.
/// Invoke: -executeMethod ImportAudit.Run
/// </summary>
public static class ImportAudit
{
    private const string Root = "Assets/Pet/Animations/IMPORT_ANIM/KAWAII_ANIMATIONS_100";

    public static void Run()
    {
        Debug.Log("[ImportAudit] AssetDatabase.Refresh ...");
        AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);

        if (!AssetDatabase.IsValidFolder(Root))
        {
            Debug.LogError("[ImportAudit] folder not found: " + Root);
            return;
        }

        string[] guids = AssetDatabase.FindAssets("t:Model", new[] { Root });
        int humanoid = 0, nonHumanoid = 0, withClip = 0, noClip = 0, totalClips = 0;
        var bad = new List<string>();
        var summaries = new List<string>();

        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!path.EndsWith(".FBX", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) continue;

            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            bool isHuman = importer != null && importer.animationType == ModelImporterAnimationType.Human;
            if (isHuman) humanoid++; else { nonHumanoid++; bad.Add("NON-HUMANOID " + path); }

            var clips = AssetDatabase.LoadAllAssetsAtPath(path)
                .OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).ToList();
            int n = clips.Count;
            totalClips += n;
            if (n > 0) withClip++; else { noClip++; bad.Add("NO-CLIP " + path); }

            string rel = path.Substring(Root.Length + 1);
            summaries.Add(string.Format("{0} | clips={1} | humanoid={2} | len={3:F2}s",
                rel, n, isHuman, clips.Count > 0 ? clips.Max(c => c.length) : 0f));
        }

        string lineFile = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Build", "kawaii_import_audit.txt");
        var lines = new List<string>
        {
            "models=" + guids.Length,
            "humanoid=" + humanoid + " nonHumanoid=" + nonHumanoid,
            "withClip=" + withClip + " noClip=" + noClip + " totalClips=" + totalClips,
            "",
            "--- ISSUES ---"
        };
        lines.AddRange(bad);
        lines.Add("");
        lines.Add("--- ALL ---");
        lines.AddRange(summaries);
        try { File.WriteAllLines(lineFile, lines); Debug.Log("[ImportAudit] wrote " + lineFile); }
        catch (Exception e) { Debug.LogWarning("[ImportAudit] write failed: " + e.Message); }

        Debug.Log(string.Format("[ImportAudit] DONE models={0} humanoid={1} nonHumanoid={2} withClip={3} noClip={4} totalClips={5}",
            guids.Length, humanoid, nonHumanoid, withClip, noClip, totalClips));
    }
}
