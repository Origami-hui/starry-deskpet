using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using System.Collections.Generic;
using Kirurobo;

/// <summary>
/// Builds the minimal PetMain scene for the clean desktop-pet port.
/// Menu: Pet tools / Build PetMain scene
/// Creates: Main Camera, Lights, Model container + component template,
/// Settings host (VRMLoader + SaveLoadHandler), SoundFX, Shadow, MateEngineAPI,
/// and UniWindowController (transparent top-most window).
/// Camera / model transform values mirror "Mate Engine Main.unity".
/// </summary>
public static class PetSceneBuilder
{
    private const string ScenePath = "Assets/Pet/Scenes/PetMain.unity";
    private const string StarryAssetPath = "Assets/Pet/Models/starry_expr.vrm";
    private const string AnimatorPath = "Assets/Pet/Animations/AvatarAnimatorControllerV2 1.controller";
    private const string WindowPrefabPath = "Assets/ThirdParty/Kirurobo/UniWindowController/Runtime/Prefabs/UniWindowController.prefab";

    [MenuItem("Pet tools/Build PetMain scene")]
    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        BuildCamera();
        BuildLights();
        var modelRoot = BuildModelRoot();
        var template = BuildComponentTemplate(modelRoot);

        var loader = BuildSettingsHost(modelRoot, template);

        new GameObject("SoundFX");
        new GameObject("Shadow");
        var api = new GameObject("MateEngineAPI");
        new GameObject("CircleMenu").transform.SetParent(api.transform, false);

        // In-game UI (chat + settings + voice HUD), built at runtime by PetHUD.
        var petUi = new GameObject("PetUI");
        petUi.AddComponent<PetHUD>();

        BuildWindowController();

        // Import the VRM with the VRM scripted importer before trying to use it.
        AssetDatabase.ImportAsset(StarryAssetPath,
            ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

        var starry = AssetDatabase.LoadAssetAtPath<GameObject>(StarryAssetPath);
        if (starry != null)
        {
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(starry, modelRoot.transform);
            inst.name = "VRMModel";
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.identity;
            inst.transform.localScale = Vector3.one;
            SetLayerRecursive(inst, modelRoot.layer);

            var animator = inst.GetComponentInChildren<Animator>(true);
            var controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(AnimatorPath);
            if (animator != null)
            {
                if (controller != null)
                {
                    animator.runtimeAnimatorController = controller;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                }
                animator.applyRootMotion = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
                Debug.Log("[PetSceneBuilder] animator found. controller=" +
                          (controller != null ? controller.name : "<none>") +
                          ", avatar=" + (animator.avatar != null ? animator.avatar.name : "<none>"));
            }
            else
            {
                Debug.LogWarning("[PetSceneBuilder] starry instance has no Animator.");
            }

            loader.mainModel = inst;

            int injectable = 0;
            foreach (var c in template.GetComponents<MonoBehaviour>()) if (c != null) injectable++;
            Debug.Log("[PetSceneBuilder] starry model installed as VRMModel. template components=" + injectable);
        }
        else
        {
            Debug.LogWarning("[PetSceneBuilder] starry asset could not be loaded from " + StarryAssetPath);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("[PetSceneBuilder] Created " + ScenePath);
    }

    private static void BuildCamera()
    {
        var camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.59829634f, 0.514151f, 1f, 0f);
        cam.orthographic = true;
        cam.orthographicSize = 1.1f;
        cam.nearClipPlane = 0.01f;
        cam.farClipPlane = 10f;
        camGo.transform.position = new Vector3(0f, 0.27f, -3.27f);
        camGo.transform.rotation = Quaternion.identity;
        camGo.AddComponent<AudioListener>();
    }

    private static void BuildLights()
    {
        var lights = new GameObject("Lights").transform;

        var avatarLight = new GameObject("Avatar Light").transform;
        avatarLight.SetParent(lights, false);
        var l = avatarLight.gameObject.AddComponent<Light>();
        l.type = LightType.Directional;
        l.intensity = 1.2f;
        avatarLight.rotation = Quaternion.Euler(50f, -30f, 0f);

        var ambi = new GameObject("Ambi Light Self").transform;
        ambi.SetParent(lights, false);
        foreach (var n in new[] { "Top", "Middle", "Bottom" })
        {
            var t = new GameObject("Ambient " + n).transform;
            t.SetParent(ambi, false);
            var al = t.gameObject.AddComponent<Light>();
            al.type = LightType.Directional;
            al.intensity = 0.35f;
        }
    }

    private static GameObject BuildModelRoot()
    {
        var modelRoot = new GameObject("Model");
        int modelLayer = LayerMask.NameToLayer("Model");
        modelRoot.layer = modelLayer >= 0 ? modelLayer : 10;
        modelRoot.transform.position = new Vector3(0f, -0.8f, 0f);
        modelRoot.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
        var box = modelRoot.AddComponent<BoxCollider>();
        box.size = new Vector3(0.5f, 2f, 1f);
        box.center = new Vector3(0f, 1f, 0f);
        return modelRoot;
    }

    private static GameObject BuildComponentTemplate(GameObject modelRoot)
    {
        var template = new GameObject("componentTemplate");
        template.transform.SetParent(modelRoot.transform, false);
        template.SetActive(false);
        AddTemplateComponents(template);
        return template;
    }

    private static VRMLoader BuildSettingsHost(GameObject modelRoot, GameObject template)
    {
        var settings = new GameObject("Settings");
        int uiLayer = LayerMask.NameToLayer("UI");
        settings.layer = uiLayer >= 0 ? uiLayer : 5;
        settings.AddComponent<SaveLoadHandler>();
        var loader = settings.AddComponent<VRMLoader>();
        loader.mainModel = null;
        loader.customModelOutput = modelRoot;
        loader.componentTemplatePrefab = template;
        loader.defaultModelFileName = "starry_expr.vrm";
        loader.animatorController = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(AnimatorPath);
        return loader;
    }

    private static void BuildWindowController()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(WindowPrefabPath);
        if (prefab == null)
        {
            Debug.LogWarning("[PetSceneBuilder] UniWindowController prefab not found at " + WindowPrefabPath);
            return;
        }
        var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.name = "UniWindowController";
        var ctrl = inst.GetComponent<UniWindowController>();
        if (ctrl != null)
        {
            ctrl.isTopmost = true;
            ctrl.isTransparent = true;
            ctrl.shouldFitMonitor = false;
        }
    }

    private static void AddTemplateComponents(GameObject go)
    {
        // Mirrors the old "CustomVRM" template minus the removed features
        // (big screen, speech bubble, random/minecraft messages, clothes).
        string[] names =
        {
            "FixedPosition", "AvatarRebindHandler", "AvatarAnimatorController",
            "AvatarAnimatorReceiver", "AvatarDragSoundHandler", "AvatarGravityController",
            "AvatarParticleHandler", "AvatarMouseTracking", "PetVoiceReactionHandler",
            "HandHolder", "ChibiToggle", "UniversalBlendshapes", "AccessoiresHandler",
            "AvatarWindowHandler", "IKFix", "AvatarSleepController", "AvatarSwayController",
            "AvatarTaskbarController", "AvatarLocomotionController", "AvatarHeadPatHandler",
            "AvatarHideHandler", "AudioDanceDetector"
        };

        var missing = new List<string>();
        foreach (var n in names)
        {
            var type = ResolveType(n);
            if (type != null && typeof(Component).IsAssignableFrom(type))
                go.AddComponent(type);
            else
                missing.Add(n);
        }
        if (missing.Count > 0)
            Debug.LogWarning("[PetSceneBuilder] components not found: " + string.Join(", ", missing));
    }

    private static System.Type ResolveType(string name)
    {
        var t = System.Type.GetType(name + ", Assembly-CSharp");
        if (t != null) return t;
        foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            t = asm.GetType(name);
            if (t != null) return t;
        }
        return null;
    }

    private static void SetLayerRecursive(GameObject go, int layer)
    {
        go.layer = layer;
        foreach (Transform child in go.transform)
            SetLayerRecursive(child.gameObject, layer);
    }
}
