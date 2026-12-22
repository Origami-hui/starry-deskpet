using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>Diagnostics for the imported starry model (materials / shaders / bones).</summary>
public static class PetDiagnostics
{
    [MenuItem("Pet tools/Diagnose starry model")]
    public static void Diagnose()
    {
        const string path = "Assets/Pet/Models/starry_expr.vrm";
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (go == null)
        {
            Debug.LogError("[Diag] cannot load " + path);
            return;
        }

        Debug.Log("[Diag] root=" + go.name + " components=" + go.GetComponents<Component>().Length);

        int renderers = 0, mats = 0, bones = 0;
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            renderers++;
            foreach (var m in r.sharedMaterials)
            {
                if (m == null) continue;
                mats++;
                Debug.Log("[Diag] mat=" + m.name + " shader=" + (m.shader != null ? m.shader.name : "<null>"));
            }
        }
        foreach (var t in go.GetComponentsInChildren<Transform>(true)) bones++;
        var animator = go.GetComponentInChildren<Animator>(true);
        var vrm10 = go.GetComponentInChildren<UniVRM10.Vrm10Instance>(true);
        var vrm0 = go.GetComponentInChildren<VRM.VRMMeta>(true);

        Debug.Log("[Diag] renderers=" + renderers + " materials=" + mats + " transforms=" + bones);
        Debug.Log("[Diag] animator=" + (animator != null) +
                  " avatar=" + (animator != null && animator.avatar != null ? animator.avatar.name : "<none>") +
                  " vrm10=" + (vrm10 != null) + " vrm0=" + (vrm0 != null) +
                  " renderPipeline=" + GraphicsSettings.currentRenderPipeline);
    }
}
