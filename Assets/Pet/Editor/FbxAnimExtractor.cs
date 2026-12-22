#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// One-click developer pipeline: .fbx -> standalone .anim assets -> AssetBundle (.bundle)
/// that the pet's Settings panel ("开发者选项 -> 动作调试") can load at runtime.
///
/// Why a bundle is needed: a built player has no FBX importer, so the only way to hand the
/// running pet a Humanoid clip is an AssetBundle containing the already-imported AnimationClip
/// (see DevClipPlayer.cs). This tool does the whole chain in one menu click:
///
///   1. Extract every AnimationClip of the selected FBX into
///      Assets/Pet/Animations/Dev/&lt;fbxName&gt;/&lt;fbxName&gt;_&lt;clip&gt;.anim (loop enabled);
///   2. Pack each .anim into its own bundle at
///      &lt;projectRoot&gt;/DevAnimBundles/&lt;clipFile&gt;.bundle;
///   3. Reveal the bundle folder in Explorer so it can be picked in 动作调试.
///
/// FBX rig requirement: Animation Type = Humanoid, Import Animation = on. Otherwise the clip
/// cannot retarget onto the VRM pet and a warning dialog is shown first.
///
/// Batchmode:
///   Unity.exe -batchmode -quit -nographics -projectPath &lt;root&gt; \
///       -executeMethod FbxAnimExtractor.BatchConvert \
///       -fbxFile "Assets/DevModels/MyMove.fbx" [-bundleOut "DevAnimBundles"]
/// </summary>
public static class FbxAnimExtractor
{
    private const string DefaultOutDir = "Assets/Pet/Animations/Dev";
    private const string DefaultBundleDirName = "DevAnimBundles";

    private static string DefaultBundleDir
    {
        get
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath).Replace('\\', '/');
            return projectRoot + "/" + DefaultBundleDirName;
        }
    }

    // ------------------------------------------------------------------ menu

    [MenuItem("Assets/Convert FBX to Animation Bundle", false, 1100)]
    public static void ConvertMenu()
    {
        ConvertSelected();
    }

    [MenuItem("Assets/Convert FBX to Animation Bundle", true)]
    private static bool ConvertMenuValidate()
    {
        return GetSelectedFbxPaths().Count > 0;
    }

    [MenuItem("Pet tools/Convert FBX to Animation Bundle")]
    public static void ConvertToolsMenu()
    {
        ConvertSelected();
    }

    [MenuItem("Assets/Export Animation Bundle", false, 1101)]
    public static void ExportAnimMenu()
    {
        ExportSelectedAnims();
    }

    [MenuItem("Assets/Export Animation Bundle", true)]
    private static bool ExportAnimMenuValidate()
    {
        return GetSelectedAssetPaths(IsAnim).Count > 0;
    }

    [MenuItem("Pet tools/Export .anim to Bundle")]
    public static void ExportAnimToolsMenu()
    {
        ExportSelectedAnims();
    }

    // ------------------------------------------------------------- selection

    private static List<string> GetSelectedFbxPaths()
    {
        return GetSelectedAssetPaths(IsFbx);
    }

    private static List<string> GetSelectedAssetPaths(Func<string, bool> predicate)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string guid in Selection.assetGUIDs)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (predicate(path) && seen.Add(path)) result.Add(path);
        }

        // Selecting the asset's root object (e.g. from a scene or a sub-asset) also works.
        if (result.Count == 0)
        {
            foreach (UnityEngine.Object obj in Selection.objects)
            {
                if (obj == null) continue;
                string path = AssetDatabase.GetAssetPath(obj);
                if (predicate(path) && seen.Add(path)) result.Add(path);
            }
        }
        return result;
    }

    private static bool IsFbx(string path)
    {
        return !string.IsNullOrEmpty(path) &&
               path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAnim(string path)
    {
        return !string.IsNullOrEmpty(path) &&
               path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Pack already-extracted .anim assets into bundles in one click.</summary>
    private static void ExportSelectedAnims()
    {
        List<string> paths = GetSelectedAssetPaths(IsAnim);
        if (paths.Count == 0)
        {
            EditorUtility.DisplayDialog("导出动作 Bundle",
                "请先在 Project 窗口选中至少一个 .anim 文件。", "好");
            return;
        }

        var jobs = new List<BundleJob>();
        var created = new List<UnityEngine.Object>();
        foreach (string animPath in paths)
        {
            string fileName = SanitizeFileName(Path.GetFileNameWithoutExtension(animPath));
            jobs.Add(new BundleJob
            {
                assetPath = animPath,
                bundleName = fileName + ".bundle",
                fbxPath = ""
            });
            var asset = AssetDatabase.LoadMainAssetAtPath(animPath);
            if (asset != null) created.Add(asset);
        }

        List<string> bundles = BuildBundles(jobs, DefaultBundleDir);
        FinishSelection(created, bundles);
        if (bundles.Count > 0 && !Application.isBatchMode)
            EditorUtility.RevealInFinder(bundles[0]);
    }

    private static void ConvertSelected()
    {
        List<string> paths = GetSelectedFbxPaths();
        if (paths.Count == 0)
        {
            EditorUtility.DisplayDialog("转换为动作 Bundle",
                "请先在 Project 窗口选中至少一个 .fbx 文件。", "好");
            return;
        }

        var created = new List<UnityEngine.Object>();
        var jobs = new List<BundleJob>();
        foreach (string fbxPath in paths)
        {
            if (!ConfirmHumanoid(fbxPath)) continue;
            ExtractOne(fbxPath, DefaultOutDir, true, created, jobs);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        List<string> bundles = BuildBundles(jobs, DefaultBundleDir);
        FinishSelection(created, bundles);
        if (bundles.Count > 0 && !Application.isBatchMode)
            EditorUtility.RevealInFinder(bundles[0]);
    }

    // ---------------------------------------------------------------- import

    /// <summary>
    /// A Humanoid clip stores humanoid muscle curves and retargets onto any humanoid Avatar
    /// (the VRM pet's is generated at runtime by UniVRM). Generic/Legacy clips cannot retarget,
    /// so warn before converting one.
    /// </summary>
    private static bool ConfirmHumanoid(string fbxPath)
    {
        var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
        if (importer == null || importer.animationType == ModelImporterAnimationType.Human) return true;
        if (Application.isBatchMode) return true;

        string msg =
            "该 FBX 的 Rig 类型是 " + importer.animationType + "，不是 Humanoid。\n\n" +
            "转换出的动作无法重定向到桌宠（桌宠是 VRM Humanoid 骨架）。\n" +
            "建议在 Rig 页把 Animation Type 改为 Humanoid、Avatar Definition 选 Create From This Model，\n" +
            "确认 Avatar 能正常生成后再转换。";
        return EditorUtility.DisplayDialog("Rig 类型提醒", msg, "仍然转换", "取消");
    }

    private class BundleJob
    {
        public string assetPath;     // project-relative .anim path
        public string bundleName;    // output file name, e.g. MyMove_Dance.bundle
        public string fbxPath;
    }

    private static void ExtractOne(string fbxPath, string outRoot, bool forceLoop,
        List<UnityEngine.Object> created, List<BundleJob> jobs)
    {
        string fbxName = Path.GetFileNameWithoutExtension(fbxPath);

        // One sub-folder per FBX so clips from different files never collide.
        string targetDir = outRoot + "/" + SanitizeFileName(fbxName);
        EnsureFolder(targetDir);

        var clips = AssetDatabase.LoadAllAssetsAtPath(fbxPath)
            .OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal))
            .ToList();

        if (clips.Count == 0)
        {
            Debug.LogWarning("[FbxAnimExtractor] no AnimationClip in " + fbxPath +
                             " (is Animation -> Import Animation enabled?)");
            return;
        }

        var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
        string rigType = importer != null ? importer.animationType.ToString() : "?";
        bool single = clips.Count == 1;
        foreach (AnimationClip clip in clips)
        {
            string clipName = string.IsNullOrEmpty(clip.name) ? "clip" : clip.name.Trim();
            // Classic default take names carry no meaning; use the FBX name instead.
            bool defaultTake = single &&
                               (clipName == "mixamo.com" ||
                                clipName.StartsWith("Take ", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(clipName, fbxName, StringComparison.OrdinalIgnoreCase));
            string fileName = SanitizeFileName(defaultTake ? fbxName : fbxName + "_" + clipName);
            string dest = targetDir + "/" + fileName + ".anim";

            if (AssetDatabase.LoadMainAssetAtPath(dest) != null)
            {
                // Re-conversion replaces the previous output; the FBX stays the source of truth.
                Debug.Log("[FbxAnimExtractor] overwrite " + dest);
                AssetDatabase.DeleteAsset(dest);
            }

            var copy = new AnimationClip();
            EditorUtility.CopySerialized(clip, copy);
            copy.name = fileName;
            AssetDatabase.CreateAsset(copy, dest);

            if (forceLoop) SetLoopTime(copy, true);
            EditorUtility.SetDirty(copy);

            created.Add(copy);
            jobs.Add(new BundleJob
            {
                assetPath = dest,
                bundleName = fileName + ".bundle",
                fbxPath = fbxPath
            });
            Debug.Log("[FbxAnimExtractor] " + fbxPath + " -> " + dest +
                      " (len=" + clip.length.ToString("0.00") + "s, loop=" + (forceLoop || GetLoopTime(copy)) +
                      ", rig=" + rigType + ")");
        }
    }

    // --------------------------------------------------------------- bundles

    /// <summary>
    /// Pack each .anim into its own AssetBundle. One bundle per clip keeps the file picked in
    /// 动作调试 unambiguous (DevClipPlayer plays the longest clip of a bundle when there are
    /// several). Uses AssetBundleBuild so the .anim assets keep no persistent assetBundleName.
    /// </summary>
    private static List<string> BuildBundles(List<BundleJob> jobs, string outDir)
    {
        var outputs = new List<string>();
        if (jobs == null || jobs.Count == 0) return outputs;

        try
        {
            Directory.CreateDirectory(outDir);

            // Duplicate bundle names would make BuildAssetBundles fail; suffix them instead.
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var builds = new List<AssetBundleBuild>();
            foreach (BundleJob job in jobs)
            {
                string bundleName = job.bundleName;
                if (!used.Add(bundleName))
                {
                    string stem = Path.GetFileNameWithoutExtension(bundleName);
                    int i = 2;
                    while (!used.Add(stem + "_" + i + ".bundle")) i++;
                    bundleName = stem + "_" + i + ".bundle";
                }
                builds.Add(new AssetBundleBuild
                {
                    assetBundleName = bundleName,
                    assetNames = new[] { job.assetPath }
                });
            }

            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
                outDir, builds.ToArray(), BuildAssetBundleOptions.ChunkBasedCompression, target);
            if (manifest == null)
            {
                Debug.LogError("[FbxAnimExtractor] BuildAssetBundles failed (see Console for details).");
                return outputs;
            }

            foreach (AssetBundleBuild b in builds)
            {
                string full = Path.Combine(outDir, b.assetBundleName).Replace('\\', '/');
                if (File.Exists(full))
                {
                    outputs.Add(full);
                    long kb = new FileInfo(full).Length / 1024;
                    Debug.Log("[FbxAnimExtractor] bundle " + full + " (" + kb + " KB, target=" + target + ")");
                }
                else
                {
                    Debug.LogError("[FbxAnimExtractor] bundle missing after build: " + full);
                }
            }

            // Keep the output folder clean: only the .bundle files are meant to be picked.
            CleanManifests(outDir);
        }
        catch (Exception e)
        {
            Debug.LogError("[FbxAnimExtractor] bundle build failed: " + e);
        }
        return outputs;
    }

    private static void CleanManifests(string outDir)
    {
        try
        {
            string dirName = Path.GetFileName(outDir.TrimEnd('/', '\\'));
            string manifestFile = Path.Combine(outDir, dirName);
            if (File.Exists(manifestFile)) File.Delete(manifestFile);
            foreach (string m in Directory.GetFiles(outDir, "*.manifest"))
            {
                try { File.Delete(m); } catch { }
            }
        }
        catch { }
    }

    // --------------------------------------------------------------- helpers

    private static void SetLoopTime(AnimationClip clip, bool loop)
    {
        var so = new SerializedObject(clip);
        SerializedProperty prop = so.FindProperty("m_AnimationClipSettings.m_LoopTime");
        if (prop == null)
        {
            Debug.LogWarning("[FbxAnimExtractor] m_LoopTime not found on " + clip.name);
            return;
        }
        prop.boolValue = loop;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(clip);
    }

    private static bool GetLoopTime(AnimationClip clip)
    {
        var so = new SerializedObject(clip);
        SerializedProperty prop = so.FindProperty("m_AnimationClipSettings.m_LoopTime");
        return prop != null && prop.boolValue;
    }

    private static void EnsureFolder(string assetFolder)
    {
        assetFolder = assetFolder.Replace('\\', '/').TrimEnd('/');
        if (assetFolder == "Assets" || string.IsNullOrEmpty(assetFolder) ||
            AssetDatabase.IsValidFolder(assetFolder)) return;

        string parent = Path.GetDirectoryName(assetFolder).Replace('\\', '/');
        string leaf = Path.GetFileName(assetFolder);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "clip";
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "clip" : name;
    }

    private static void FinishSelection(List<UnityEngine.Object> created, List<string> bundles)
    {
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        if (created.Count > 0 && !Application.isBatchMode)
        {
            Selection.objects = created.ToArray();
            EditorGUIUtility.PingObject(created[created.Count - 1]);
        }
        Debug.Log("[FbxAnimExtractor] done: " + created.Count + " clip(s) extracted, " +
                  bundles.Count + " bundle(s) built." + (bundles.Count > 0 ? " Pick a .bundle in 动作调试: " + bundles[0] : ""));
    }

    // ----------------------------------------------------------------- batch

    /// <summary>
    /// CLI entry point. -fbxFile must point inside the project (Assets/... or a path under the
    /// project root); drag external FBX files into the project first so Unity can import them.
    /// -fbxDir accepts a project-relative folder and processes every .fbx under it recursively.
    /// -bundleOut overrides the bundle output folder (default &lt;projectRoot&gt;/DevAnimBundles).
    /// </summary>
    public static void BatchConvert()
    {
        try
        {
            string[] args = Environment.GetCommandLineArgs();
            string fbxFile = GetArg(args, "-fbxFile");
            string fbxDir = GetArg(args, "-fbxDir");
            string outRoot = GetArg(args, "-animOut");
            if (string.IsNullOrEmpty(outRoot)) outRoot = DefaultOutDir;
            string bundleOut = GetArg(args, "-bundleOut");
            if (string.IsNullOrEmpty(bundleOut)) bundleOut = DefaultBundleDir;

            var files = new List<string>();
            if (!string.IsNullOrEmpty(fbxFile))
            {
                string p = ToAssetPath(fbxFile);
                if (!File.Exists(p))
                {
                    Debug.LogError("[FbxAnimExtractor] -fbxFile not found: " + p);
                    EditorApplication.Exit(1);
                    return;
                }
                files.Add(p);
            }
            if (!string.IsNullOrEmpty(fbxDir))
            {
                string d = ToAssetPath(fbxDir);
                if (!Directory.Exists(d))
                {
                    Debug.LogError("[FbxAnimExtractor] -fbxDir not found: " + d);
                    EditorApplication.Exit(1);
                    return;
                }
                files.AddRange(Directory.GetFiles(d, "*.fbx", SearchOption.AllDirectories)
                    .Select(f => f.Replace('\\', '/'))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }

            if (files.Count == 0)
            {
                Debug.LogError("[FbxAnimExtractor] pass -fbxFile <path> or -fbxDir <folder>");
                EditorApplication.Exit(1);
                return;
            }

            var created = new List<UnityEngine.Object>();
            var jobs = new List<BundleJob>();
            foreach (string fbxPath in files)
            {
                ExtractOne(fbxPath, outRoot, true, created, jobs);
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            List<string> bundles = BuildBundles(jobs, bundleOut);
            Debug.Log("[FbxAnimExtractor] batch done: " + created.Count + " clip(s), " +
                      bundles.Count + " bundle(s) from " + files.Count + " fbx.");
            EditorApplication.Exit(bundles.Count > 0 || created.Count > 0 ? 0 : 1);
        }
        catch (Exception e)
        {
            Debug.LogError("[FbxAnimExtractor] batch failed: " + e);
            EditorApplication.Exit(1);
        }
    }

    private static string GetArg(string[] args, string key)
    {
        int i = Array.IndexOf(args, key);
        return (i >= 0 && i + 1 < args.Length) ? args[i + 1] : null;
    }

    private static string ToAssetPath(string path)
    {
        path = path.Replace('\\', '/');
        if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return path;

        string projectRoot = Path.GetDirectoryName(Application.dataPath).Replace('\\', '/');
        string full = Path.GetFullPath(path).Replace('\\', '/');
        if (full.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase))
            return full.Substring(projectRoot.Length + 1);
        return path;
    }
}

#endif
