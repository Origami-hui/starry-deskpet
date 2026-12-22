using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// One-shot editor utility: replace the baked VRM0 "VRMModel" in the scene with
/// the imported starry_expr.vrm (VRM 1.0) prefab, reusing VRMLoader's own
/// component-injection logic so the static scene model matches runtime behaviour.
///
/// Menu: MateEngine / Install Starry As Scene Model
/// Undo: Ctrl+Z restores the old baked model. To fully revert, delete the
///       starry .vrm + .meta under Assets/MATE ENGINE - Avatar and clear
///       VRMLoader.defaultModelFileName.
/// </summary>
public static class StarrySceneModelInstaller
{
    private const string StarryAssetPath = "Assets/MATE ENGINE - Avatar/starry_expr.vrm";
    private const string OldModelName = "VRMModel";
    private const string ContainerName = "Model";

    [MenuItem("MateEngine/Install Starry As Scene Model")]
    public static void Install()
    {
        var starryPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(StarryAssetPath);
        if (starryPrefab == null)
        {
            Debug.LogError("[StarryInstaller] Cannot load imported VRM prefab at: " + StarryAssetPath +
                           "\nCheck that the .vrm meta uses ScriptedImporter (guid f66ead3390398f443aa127b741826ad9).");
            return;
        }

        var scene = SceneManager.GetActiveScene();
        var roots = scene.GetRootGameObjects();
        var loader = roots.SelectMany(r => r.GetComponentsInChildren<VRMLoader>(true)).FirstOrDefault();

        GameObject container = roots.FirstOrDefault(go => go.name == ContainerName);
        if (container == null)
        {
            Debug.LogError("[StarryInstaller] Scene root GameObject named '" + ContainerName + "' not found.");
            return;
        }

        GameObject oldModel = container.transform.Cast<Transform>()
            .FirstOrDefault(t => t.name == OldModelName)?.gameObject;
        if (oldModel == null)
        {
            Debug.LogWarning("[StarryInstaller] No baked '" + OldModelName + "' found; nothing to replace. " +
                             "If already installed, ignore this.");
            return;
        }

        Vector3 pos = oldModel.transform.localPosition;
        Quaternion rot = oldModel.transform.localRotation;
        Vector3 scale = oldModel.transform.localScale;

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(starryPrefab, container.transform);
        Undo.RegisterCreatedObjectUndo(instance, "Install Starry Model");
        instance.name = OldModelName; // keep the name so any name-based lookups still work
        instance.transform.localPosition = pos;
        instance.transform.localRotation = rot;
        instance.transform.localScale = scale;

        // Reuse VRMLoader's proven injection logic (adds all Mate Engine gameplay
        // components from componentTemplatePrefab and binds the animator).
        if (loader != null)
        {
            var inject = typeof(VRMLoader).GetMethod("InjectComponentsFromPrefab",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            inject?.Invoke(loader, new object[] { loader.componentTemplatePrefab, instance });

            foreach (var smr in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                smr.enabled = true;

            var newAnimator = instance.GetComponentInChildren<Animator>();
            if (loader.animatorController != null && newAnimator != null)
                newAnimator.runtimeAnimatorController = loader.animatorController;
        }

        Undo.DestroyObjectImmediate(oldModel);

        // Point VRMLoader.mainModel at the new instance so Reset/Default shows starry too.
        if (loader != null)
        {
            var so = new SerializedObject(loader);
            var p = so.FindProperty("mainModel");
            if (p != null) { p.objectReferenceValue = instance; so.ApplyModifiedProperties(); }
        }

        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[StarryInstaller] Scene model replaced with starry: " + instance.name);
    }
}
