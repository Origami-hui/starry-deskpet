using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UniVRM10;

/// <summary>
/// Why expressions do not show up.
///
/// Three things have to line up for a VRM 1.0 face to move:
///   1. the mesh carries blend shapes at all,
///   2. the VRM asset declares expressions and maps each preset to those shapes,
///   3. a component actually calls SetWeight on the runtime expression.
/// This prints all three plus any destroyed-script components, so a break is visible.
///
/// Menu: Pet tools / Diagnose face rig   (read-only)
/// </summary>
public static class FaceDiagnostics
{
    private const string VrmPath = "Assets/Pet/Models/starry_expr.vrm";
    private const string ScenePath = "Assets/Pet/Scenes/PetMain.unity";

    [MenuItem("Pet tools/Diagnose face rig")]
    public static void DiagnoseFace()
    {
        DiagnoseAsset();
        DiagnoseScene();
    }

    private static void DiagnoseAsset()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(VrmPath);
        if (prefab == null)
        {
            Debug.LogError("[Face] cannot load " + VrmPath);
            return;
        }

        Debug.Log("[Face] ===== asset: " + VrmPath);
        DumpBlendShapes(prefab, "asset");
        DumpVrmExpressions(prefab, "asset");
    }

    private static void DiagnoseScene()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Debug.Log("[Face] ===== scene: " + ScenePath);

        foreach (var root in scene.GetRootGameObjects())
            DumpMissingScripts(root);

        var modelRoot = FindChildByName(scene, "Model");
        if (modelRoot == null)
        {
            Debug.LogError("[Face] no root GameObject named 'Model'");
            return;
        }

        DumpBlendShapes(modelRoot, "scene");
        DumpVrmExpressions(modelRoot, "scene");

        var uni = modelRoot.GetComponentInChildren<UniversalBlendshapes>(true);
        Debug.Log("[Face] UniversalBlendshapes=" + (uni != null) +
                  (uni != null ? " enabled=" + uni.enabled + " go=" + uni.gameObject.name : ""));

        // The scene model only receives the components VRMLoader knows about. Compare the
        // template's list against what actually landed on the VRM host.
        var template = FindChildByName(scene, "componentTemplate");
        var vrm10 = modelRoot.GetComponentInChildren<Vrm10Instance>(true);
        var animator = modelRoot.GetComponentInChildren<Animator>(true);
        var host = vrm10 != null ? vrm10.gameObject : (animator != null ? animator.gameObject : modelRoot);

        var kids = new StringBuilder();
        foreach (Transform c in modelRoot.transform) kids.Append(c.name).Append(", ");
        Debug.Log("[Face] Model children: " + kids);
        Debug.Log("[Face] vrm10 on=" + (vrm10 != null ? PathOf(vrm10.transform) : "none") +
                  "  host=" + host.name);

        if (template != null)
        {
            var names = new StringBuilder();
            foreach (var mb in template.GetComponents<MonoBehaviour>())
                if (mb != null) names.Append(mb.GetType().Name).Append(", ");
            Debug.Log("[Face] template components: " + names);
        }

        var injected = new StringBuilder();
        foreach (var mb in host.GetComponents<MonoBehaviour>())
            if (mb != null) injected.Append(mb.GetType().Name).Append(", ");
        Debug.Log("[Face] host(" + host.name + ") components: " + injected);
    }

    private static void DumpBlendShapes(GameObject root, string tag)
    {
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        Debug.Log("[Face] " + tag + ": skinnedMeshRenderers=" + smrs.Length);
        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null)
            {
                Debug.Log("[Face]   " + smr.name + " -> mesh=null");
                continue;
            }
            int n = smr.sharedMesh.blendShapeCount;
            var names = new StringBuilder();
            for (int i = 0; i < n && i < 40; i++)
                names.Append(i == 0 ? "" : ", ").Append(smr.sharedMesh.GetBlendShapeName(i));
            Debug.Log("[Face]   " + smr.name + " mesh=" + smr.sharedMesh.name +
                      " blendShapes=" + n + (n > 0 ? " [" + names + "]" : ""));
        }
    }

    private static void DumpVrmExpressions(GameObject root, string tag)
    {
        var vrm10 = root.GetComponentInChildren<Vrm10Instance>(true);
        if (vrm10 == null)
        {
            Debug.Log("[Face] " + tag + ": no Vrm10Instance");
            return;
        }

        var vrm = vrm10.Vrm;
        Debug.Log("[Face] " + tag + ": Vrm10Instance found, Vrm(VRM10Object)=" + (vrm != null));

        if (vrm != null && vrm.Expression != null)
        {
            int defined = 0;
            foreach (var (preset, clip) in vrm.Expression.Clips)
            {
                if (clip == null) continue;
                defined++;
                int binds = clip.MorphTargetBindings != null ? clip.MorphTargetBindings.Length : 0;
                Debug.Log("[Face]   clip " + preset + " name=" + clip.name + " morphBinds=" + binds);
            }
            int custom = vrm.Expression.CustomClips != null ? vrm.Expression.CustomClips.Count : 0;
            Debug.Log("[Face]   preset clips defined=" + defined + " customClips=" + custom);
        }
        else
        {
            Debug.LogError("[Face]   VRM10Object or its Expression block is missing");
        }

        // Runtime is only created by Vrm10Instance.OnEnable, so a component that caches it in
        // Awake can permanently hold null. Report what the runtime exposes right now.
        var runtime = vrm10.Runtime;
        if (runtime == null)
        {
            Debug.LogError("[Face]   Runtime is NULL (Vrm10Instance not initialised yet)");
            return;
        }

        var expr = runtime.Expression;
        if (expr == null)
        {
            Debug.LogError("[Face]   Runtime.Expression is NULL");
            return;
        }
        var keys = new StringBuilder();
        int keyCount = 0;
        foreach (var k in expr.ExpressionKeys)
        {
            keys.Append(keyCount == 0 ? "" : ", ").Append(k.Name);
            keyCount++;
        }
        Debug.Log("[Face]   runtime expressionKeys(" + keyCount + ")=" + keys);
    }

    private static void DumpMissingScripts(GameObject root)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
            if (missing > 0)
                Debug.LogError("[Face] MISSING SCRIPT x" + missing + " on " + PathOf(t));
        }
    }

    private static GameObject FindChildByName(UnityEngine.SceneManagement.Scene scene, string name)
    {
        foreach (var root in scene.GetRootGameObjects())
        {
            if (root.name == name) return root;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.gameObject;
        }
        return null;
    }

    private static string PathOf(Transform t)
    {
        string path = t.name;
        while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
        return path;
    }
}
