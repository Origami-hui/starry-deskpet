using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// VRM 材质的编辑前置工具。
///
/// 为什么需要它：.vrm 由 UniVRM 的 ScriptedImporter 导入，材质 / 贴图 / prefab 全都是
/// 导入过程派生出来的只读子资产（sub-asset），存在 .vrm 文件内部。Unity 不允许编辑
/// importer 的产物，改了也落不了盘。只有把它们「提取」成独立的 .mat 资产才能编辑。
///
/// 菜单：
///   MateEngine/Materials/1. Extract Model Materials   提取 + 赋回场景 + 保存场景
///   MateEngine/Materials/2. Report Model Materials    只报告，不改任何东西
///   MateEngine/Materials/9. Restore Scene From Backup 撤销第 1 步对场景的改动
/// </summary>
public static class ModelMaterialExtractor
{
    private const string MaterialDir = "Assets/Pet/Materials/Model";
    private const string ScenePath = "Assets/Pet/Scenes/PetMain.unity";
    private const string ContainerName = "Model";
    private const string BackupPath = "Temp/PetMain.before_extract.unity";

    // ------------------------------------------------------------------ 菜单

    [MenuItem("MateEngine/Materials/1. Extract Model Materials", false, 1)]
    public static void ExtractForScene()
    {
        if (!File.Exists(ScenePath))
        {
            Debug.LogError("[MatExtract] Scene not found: " + ScenePath);
            return;
        }

        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        File.Copy(ScenePath, BackupPath, true);

        var renderers = CollectModelRenderers();
        if (renderers.Count == 0)
        {
            Debug.LogError("[MatExtract] No renderer found under a root named '" + ContainerName + "'.");
            return;
        }

        var (created, reused, assigned) = ExtractAndAssign(renderers);
        AssetDatabase.SaveAssets();
        if (assigned > 0)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        Debug.Log("[MatExtract] done. renderers=" + renderers.Count +
                  " materialsCreated=" + created + " alreadyExtracted=" + reused +
                  " slotsAssigned=" + assigned + " sceneSaved=" + (assigned > 0) +
                  " backup=" + BackupPath);
    }

    [MenuItem("MateEngine/Materials/2. Report Model Materials", false, 2)]
    public static void Report()
    {
        if (EditorSceneManager.GetActiveScene().path != ScenePath)
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        var renderers = CollectModelRenderers();
        var sb = new StringBuilder();
        sb.AppendLine("[MatReport] renderers=" + renderers.Count);

        var seen = new HashSet<Material>();
        foreach (var r in renderers)
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null || !seen.Add(m)) continue;
                string path = AssetDatabase.GetAssetPath(m);
                string kind = string.IsNullOrEmpty(path) ? "<runtime>"
                            : path.EndsWith(".mat") ? "EDITABLE"
                            : path.EndsWith(".vrm") || path.EndsWith(".glb") ? "READ-ONLY (inside model file)"
                            : "EDITABLE";
                sb.AppendLine("[MatReport]   " + m.name + "  shader=" + (m.shader ? m.shader.name : "?") +
                              "  path=" + (string.IsNullOrEmpty(path) ? "?" : path) + "  -> " + kind);
            }
        }
        Debug.Log(sb.ToString());
    }

    [MenuItem("MateEngine/Materials/9. Restore Scene From Backup", false, 90)]
    public static void Restore()
    {
        if (!File.Exists(BackupPath))
        {
            Debug.LogError("[MatExtract] No backup at " + BackupPath);
            return;
        }
        File.Copy(BackupPath, ScenePath, true);
        AssetDatabase.Refresh();
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Debug.Log("[MatExtract] scene restored from " + BackupPath);
    }

    // ------------------------------------------------------------------ 内部

    /// <summary>Models live under a root GameObject named "Model" (VRMLoader.mainModel sits there).</summary>
    private static List<Renderer> CollectModelRenderers()
    {
        var list = new List<Renderer>();
        var scene = EditorSceneManager.GetActiveScene();
        foreach (var root in scene.GetRootGameObjects())
        {
            if (root.name != ContainerName) continue;
            list.AddRange(root.GetComponentsInChildren<Renderer>(true));
        }
        return list;
    }

    /// <summary>
    /// Copies every material that is not already a standalone .mat into <see cref="MaterialDir"/>
    /// and writes the copies back into the renderer slots. Shared sources are only copied once,
    /// so materials shared between meshes stay shared.
    /// </summary>
    private static (int created, int reused, int assigned) ExtractAndAssign(List<Renderer> renderers)
    {
        EnsureFolder(MaterialDir);

        var map = new Dictionary<Material, Material>();
        int created = 0, reused = 0, assigned = 0;

        foreach (var r in renderers)
        {
            var mats = r.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;

            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                if (src == null) continue;

                string srcPath = AssetDatabase.GetAssetPath(src);
                if (!string.IsNullOrEmpty(srcPath) && srcPath.EndsWith(".mat"))
                {
                    reused++;   // already a real material asset, leave it alone
                    continue;
                }

                if (!map.TryGetValue(src, out var copy))
                {
                    copy = CreateStandaloneCopy(src);
                    map[src] = copy;
                    created++;
                }
                mats[i] = copy;
                changed = true;
                assigned++;
            }

            if (changed) r.sharedMaterials = mats;
        }
        return (created, reused, assigned);
    }

    private static Material CreateStandaloneCopy(Material src)
    {
        string name = Sanitize(string.IsNullOrEmpty(src.name) ? "Material" : src.name);
        string path = AssetDatabase.GenerateUniqueAssetPath(MaterialDir + "/" + name + ".mat");

        // The copy keeps every shader property and every texture reference. Textures still point
        // at the .vrm's own read-only sub-assets, which is fine: you can reference them, you just
        // cannot edit them. Replacing a texture with your own PNG works normally.
        var copy = new Material(src) { name = Path.GetFileNameWithoutExtension(path) };
        AssetDatabase.CreateAsset(copy, path);
        return copy;
    }

    private static string Sanitize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        string r = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(r) ? "Material" : r;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = Path.GetFileName(path);
        if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }
}
