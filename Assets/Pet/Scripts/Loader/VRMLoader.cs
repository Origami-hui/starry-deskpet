using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using VRM;
using UniGLTF;
using SFB;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UniVRM10;
using System;
using Newtonsoft.Json;

#if UNITY_EDITOR
using UnityEditor;
#endif

public class VRMLoader : MonoBehaviour
{
    public Button loadVRMButton;
    public GameObject mainModel;
    public GameObject customModelOutput;
    public RuntimeAnimatorController animatorController;
    public GameObject componentTemplatePrefab;

    [Header("Built-in default avatar")]
    [Tooltip("File name of a VRM/ME model placed in StreamingAssets. Loaded on startup when no model is selected. Leave empty to keep the scene's baked default model.")]
    public string defaultModelFileName = "starry_expr.vrm";

    private GameObject currentModel;
    private bool isLoading = false;
    private bool introPlayedOnce;
    private const string LegacyModelPathKey = "SavedPathModel";
    private RuntimeGltfInstance currentGltf;
    private AssetBundle currentBundle;

    // Snapshot of the template components kept outside the scene hierarchy. The live
    // componentTemplate child of customModelOutput used to be destroyed as a "previous custom
    // model" on the first switch, so every model loaded afterwards received no components at
    // all (no mouse tracking, no reach IK, no head pat). ClearPreviousCustomModel now spares
    // the template AND we keep this own copy as a fallback if the scene reference is lost.
    private GameObject templateBackup;

    void Start()
    {
        EnsureTemplateBackup();

        int texCap;
        if (PetLaunchArgs.TryPrefixedValue("-vrmtex=", out texCap) && texCap >= 256 && texCap <= 8192)
            PetVrmTextureDeserializer.MaxTextureSize = texCap;

        // Scope brightness to the pet hierarchy from the very first frame, so a settings
        // change can never leak onto menu sprites or backdrop geometry.
        if (mainModel != null)
            PetVisualTweaks.SetTarget(mainModel.transform.parent != null ? mainModel.transform.parent : mainModel.transform);

        string savedPath = SaveLoadHandler.Instance != null
            ? SaveLoadHandler.Instance.data.selectedModelPath
            : null;

        if (string.IsNullOrEmpty(savedPath) && PlayerPrefs.HasKey(LegacyModelPathKey))
        {
            savedPath = PlayerPrefs.GetString(LegacyModelPathKey);
            if (SaveLoadHandler.Instance != null)
            {
                SaveLoadHandler.Instance.data.selectedModelPath = savedPath;
                SaveLoadHandler.Instance.SaveToDisk();
            }
            PlayerPrefs.DeleteKey(LegacyModelPathKey);
            PlayerPrefs.Save();
        }
        if (SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data.enableRandomAvatar)
        {
            TryLoadRandomAvatar();
            return;
        }
        // A saved path is usable only if it is a DLC/prefab reference or an existing file.
        // Stale absolute paths (e.g. from a previous machine/build) are treated as "no selection".
        if (!string.IsNullOrEmpty(savedPath) && IsDLCReference(savedPath))
        {
            LoadVRM(savedPath);
            return;
        }
        if (!string.IsNullOrEmpty(savedPath) && File.Exists(savedPath))
        {
            LoadVRM(savedPath);
            return;
        }

        // No usable user-selected model: try the built-in default avatar from StreamingAssets.
        // Falls back to the scene's baked model if the file is missing or fails to load.
        LoadBuiltInDefaultModel();
    }

    private void LoadBuiltInDefaultModel()
    {
        if (string.IsNullOrEmpty(defaultModelFileName)) return;

        // If the scene's baked default model was already replaced with the starry
        // model by the editor installer, just keep it active instead of loading a
        // second copy from StreamingAssets.
        if (mainModel != null && IsStarryModel(mainModel))
        {
            EnableMainModel();
            return;
        }

        string path = Path.Combine(Application.streamingAssetsPath, defaultModelFileName);
        if (!File.Exists(path))
        {
            Debug.LogWarning("[VRMLoader] Built-in default model not found at: " + path + " - keeping scene default model.");
            return;
        }

        LoadVRM(path);
    }

    private void TryLoadRandomAvatar()
    {
        var options = new System.Collections.Generic.List<string>();
        if (mainModel != null) options.Add("__DEFAULT__");

        var lib = FindObjectOfType<AvatarLibraryMenu>();
        if (lib != null && lib.dlcAvatars != null)
        {
            for (int i = 0; i < lib.dlcAvatars.Count; i++)
            {
                var p = lib.dlcAvatars[i]?.prefab;
                if (p != null) options.Add(p.name);
            }
        }

        try
        {
            string avatarsPath = System.IO.Path.Combine(Application.persistentDataPath, "avatars.json");
            if (System.IO.File.Exists(avatarsPath))
            {
                var entries = JsonConvert.DeserializeObject<System.Collections.Generic.List<AvatarLibraryMenu.AvatarEntry>>(System.IO.File.ReadAllText(avatarsPath));
                if (entries != null)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var fp = entries[i].filePath;
                        if (!string.IsNullOrEmpty(fp)) options.Add(fp);
                    }
                }
            }
        }
        catch { }

        if (options.Count == 0)
        {
            ActivateDefaultModel();
            return;
        }

        int idx = UnityEngine.Random.Range(0, options.Count);
        string pick = options[idx];
        if (pick == "__DEFAULT__") ActivateDefaultModel();
        else LoadVRM(pick);
    }


    public void OpenFileDialogAndLoadVRM()
    {
        if (isLoading) return;

        isLoading = true;
        var extensions = new[] { new ExtensionFilter("Model Files", "vrm", "me", "prefab") };
        string[] paths = StandaloneFileBrowser.OpenFilePanel("Select Model File", "", extensions, false);
        if (paths.Length > 0 && !string.IsNullOrEmpty(paths[0]))
            LoadVRM(paths[0]);

        isLoading = false;
    }

    /// <summary>
    /// Prefer a pre-downscaled copy produced by Build/optimize_vrm_textures.py. The original
    /// path is still what we persist in settings, so users can regenerate or delete the cache.
    /// A stale cache (older than the source) is ignored.
    /// </summary>
    private static string ResolveOptimizedModelPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
            return path;
        string optimized = path + ".opt.vrm";
        try
        {
            if (File.Exists(optimized) &&
                File.GetLastWriteTimeUtc(optimized) >= File.GetLastWriteTimeUtc(path))
                return optimized;
        }
        catch { }
        return path;
    }

    public async void LoadVRM(string path)
    {
        if (path.EndsWith(".me", StringComparison.OrdinalIgnoreCase))
        {
            LoadAssetBundleModel(path);
            if (SaveLoadHandler.Instance != null)
            {
                SaveLoadHandler.Instance.data.selectedModelPath = path;
                SaveLoadHandler.Instance.SaveToDisk();
            }
            return;
        }

        if (IsDLCReference(path))
        {
            GameObject prefab = FindDLCByName(path);
            if (prefab != null)
            {
                GameObject instance = Instantiate(prefab);
                FinalizeLoadedModel(instance, path);
                if (SaveLoadHandler.Instance != null)
                {
                    SaveLoadHandler.Instance.data.selectedModelPath = path;
                    SaveLoadHandler.Instance.SaveToDisk();
                }
            }
            else
            {
                Debug.LogError("[VRMLoader] DLC Prefab not found: " + path);
            }
            return;
        }

        if (!File.Exists(path)) return;

        string loadPath = ResolveOptimizedModelPath(path);
        if (!string.Equals(loadPath, path, StringComparison.OrdinalIgnoreCase))
            Debug.Log("[VRMLoader] using optimized VRM cache: " + loadPath);

        try
        {
            // Read once. The old code read the file here AND again in GlbFileParser,
            // which cost another 60 MB of peak commit for the user's 8K-texture avatar.
            byte[] fileData = await Task.Run(() => File.ReadAllBytes(loadPath));
            if (fileData == null || fileData.Length == 0) return;

            GameObject loadedModel = null;

            try
            {
                var glbData = new GlbBinaryParser(fileData, loadPath).Parse();
                var vrm10Data = Vrm10Data.Parse(glbData);
                if (vrm10Data != null)
                {
                    using var importer10 = new Vrm10Importer(vrm10Data,
                        textureDeserializer: new PetVrmTextureDeserializer());
                    var instance10 = await importer10.LoadAsync(new ImmediateCaller());
                    if (instance10.Root != null)
                    {
                        loadedModel = instance10.Root;
                        Debug.Log("[VRMLoader] importer root='" + loadedModel.name + "'#" + loadedModel.GetInstanceID() +
                                  " path=" + path);
                        currentGltf = instance10;
                        loadedModel.AddComponent<GltfInstanceDisposer>().Bind(instance10);
                    }

                }
            }
            catch { }

            if (loadedModel == null)
            {
                try
                {
                    using var gltfData = new GlbBinaryParser(fileData, loadPath).Parse();
                    VRMImporterContext importer = null;
                    try
                    {
                        importer = new VRMImporterContext(new VRMData(gltfData),
                            textureDeserializer: new PetVrmTextureDeserializer());
                        var instance = await importer.LoadAsync(new ImmediateCaller());
                        if (instance.Root != null)
                        {
                            loadedModel = instance.Root;
                            currentGltf = instance;
                            loadedModel.AddComponent<GltfInstanceDisposer>().Bind(instance);
                        }

                    }
                    finally
                    {
                        importer?.Dispose();
                    }
                }
                catch { return; }
            }

            if (loadedModel == null) return;

            FinalizeLoadedModel(loadedModel, path);
            if (SaveLoadHandler.Instance != null)
            {
                SaveLoadHandler.Instance.data.selectedModelPath = path;
                SaveLoadHandler.Instance.SaveToDisk();
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("[VRMLoader] Failed to load model: " + ex.Message);
        }
    }

    private void LoadAssetBundleModel(string path)
    {
        var bundle = AssetBundle.LoadFromFile(path);
        if (bundle == null)
        {
            Debug.LogError("[VRMLoader] Failed to load AssetBundle at: " + path);
            return;
        }

        var prefab = bundle.LoadAllAssets<GameObject>().FirstOrDefault();
        if (prefab == null)
        {
            Debug.LogError("[VRMLoader] No prefab found in AssetBundle.");
            bundle.Unload(true);
            return;
        }

        var instance = Instantiate(prefab);
        FinalizeLoadedModel(instance, path, bundle);
    }

    private void FinalizeLoadedModel(GameObject loadedModel, string path, AssetBundle bundle = null)
    {
        Debug.Log("[VRMLoader] finalize start: loadedModel='" + (loadedModel != null ? loadedModel.name : "null") +
                  "' id=" + (loadedModel != null ? loadedModel.GetInstanceID() : 0) +
                  " templateId=" + (componentTemplatePrefab != null ? componentTemplatePrefab.GetInstanceID() : 0) +
                  " same=" + (loadedModel != null && loadedModel == componentTemplatePrefab) +
                  " mainModel='" + (mainModel != null ? mainModel.name : "null") + "'" +
                  " modelChildrenbefore=[" + ChildNames(customModelOutput) + "]");
        // A model switch can happen while a ragdoll drag / post-drag blend is still in flight.
        // End it BEFORE Destroy()ing the old rig: otherwise the static activeInstance can stay
        // pointing at a dying controller (or be aborted mid-cleanup), leaving
        // PetRagdollController.Active true, AvatarAnimatorController frozen and the pet stuck
        // in a mid-air pose until the next drag happens to reset it.
        var dragHandle = FindObjectOfType<PetBodyDragHandle>();
        if (dragHandle != null && (PetBodyDragHandle.IsDragActive || PetRagdollController.Active))
            dragHandle.CancelDrag();
        if (PetRagdollController.ActiveInstance != null)
            PetRagdollController.ActiveInstance.Abort();

        DisableMainModel();
        ClearPreviousCustomModel();

        currentBundle = bundle;

        loadedModel.transform.SetParent(customModelOutput.transform, false);
        loadedModel.transform.localPosition = Vector3.zero;
        loadedModel.transform.localRotation = Quaternion.identity;
        loadedModel.transform.localScale = Vector3.one;
        if (!loadedModel.activeSelf) loadedModel.SetActive(true);
        currentModel = loadedModel;

        // Imported VRM nodes all sit on layer 0 while every pet system (hit testing, window
        // bounds / click-through, menu anchors, renderer lists) filters on the "Model" layer
        // the baked scene model uses. Normalise the whole hierarchy so any imported avatar
        // behaves like the baked one.
        ApplyModelLayer(currentModel);
        EnableSkinnedMeshRenderers(currentModel);
        PrepareAnimator(currentModel);
        InjectComponentsFromPrefab(GetTemplateSource(), currentModel);
        EnsureEyeGazeLock(currentModel);
        Debug.Log("[VRMLoader] finalize done: current='" + currentModel.name + "'#" + currentModel.GetInstanceID() +
                  " modelChildren=[" + ChildNames(customModelOutput) + "]");
        PetVisualTweaks.SetTarget(currentModel.transform.parent != null ? currentModel.transform.parent : currentModel.transform);
        PetVisualTweaks.Reapply(); // custom model materials are new instances; re-brighten them

        string displayName = Path.GetFileNameWithoutExtension(path);
        string author = "Unknown";
        string version = "Unknown";
        string fileType = "Unknown";
        Texture2D thumbnail = null;
        bool isME = path.EndsWith(".me", StringComparison.OrdinalIgnoreCase);

        var vrm10Instance = loadedModel.GetComponent<UniVRM10.Vrm10Instance>();
        if (vrm10Instance != null && vrm10Instance.Vrm != null && vrm10Instance.Vrm.Meta != null)
        {
            string metaName = vrm10Instance.Vrm.Meta.Name;
            displayName = IsPlaceholderName(metaName) ? displayName : metaName;
            string metaAuthor = (vrm10Instance.Vrm.Meta.Authors != null && vrm10Instance.Vrm.Meta.Authors.Count > 0) ? vrm10Instance.Vrm.Meta.Authors[0] : null;
            author = IsPlaceholderName(metaAuthor) ? "Unknown" : metaAuthor;
            string metaVersion = vrm10Instance.Vrm.Meta.Version;
            version = IsPlaceholderName(metaVersion) ? "Unknown" : metaVersion;
            fileType = isME ? ".ME (VRM1.X)" : "VRM1.X";
            thumbnail = vrm10Instance.Vrm.Meta.Thumbnail;
        }
        else
        {
            var vrmMeta = loadedModel.GetComponent<VRM.VRMMeta>();
            if (vrmMeta != null && vrmMeta.Meta != null)
            {
                var meta = vrmMeta.Meta;
                displayName = !string.IsNullOrEmpty(meta.Title) ? meta.Title : displayName;
                author = !string.IsNullOrEmpty(meta.Author) ? meta.Author : "Unknown";
                version = !string.IsNullOrEmpty(meta.Version) ? meta.Version : "Unknown";
                fileType = isME ? ".ME (VRM0.X)" : "VRM0.X";
                thumbnail = meta.Thumbnail;
            }
        }

        Texture2D safeThumbnail = MakeReadableCopy(thumbnail);
        int polyCount = GetTotalPolygons(loadedModel);

        if (!IsDLCReference(path))
            AvatarLibraryMenu.AddAvatarToLibrary(displayName, author, version, fileType, path, safeThumbnail, polyCount);

        if (safeThumbnail != null) Destroy(safeThumbnail);

        var libraryMenu = FindObjectOfType<AvatarLibraryMenu>();
        if (libraryMenu != null)
            libraryMenu.ReloadAvatars();

        StartCoroutine(DelayedRefreshStats());


        // Re-measure the camera from the new avatar's own renderers. The old model's Destroy is
        // deferred to end of frame, so without this the renderer cache / measured height can
        // belong to the previous avatar and shrink the pet when the settings panel closes.
        var layout = PetWindowLayout.Instance;
        if (layout != null)
        {
            layout.ResetPoseForRagdoll();
            layout.InvalidateModelBounds();
        }

        StartCoroutine(ReleaseRamAndUnloadAssetsCo());
        SettingsHandlerUtility.ReloadAllSettingsHandlers();
    }

    private bool IsStarryModel(GameObject go)
    {
        if (go == null) return false;
        // The installer renames the imported instance to "VRMModel" and keeps a
        // Vrm10Instance; identify it by the VRM1 component rather than the name.
        return go.GetComponentInChildren<UniVRM10.Vrm10Instance>(true) != null;
    }

    private static bool IsPlaceholderName(string value)
    {
        return string.IsNullOrWhiteSpace(value) ||
               value.Equals("undefined", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("unknown", StringComparison.OrdinalIgnoreCase);
    }

    public Texture2D MakeReadableCopy(Texture texture)
    {
        if (texture == null) return null;
        RenderTexture rt = RenderTexture.GetTemporary(texture.width, texture.height, 0);
        Graphics.Blit(texture, rt);
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        Texture2D readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
        readable.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        readable.Apply();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        return readable;
    }

    public void ResetModel()
    {
        string vrmFolder = Path.Combine(Application.persistentDataPath, "VRM");
        if (Directory.Exists(vrmFolder))
            Directory.Delete(vrmFolder, true);

        ClearPreviousCustomModel(skipRawImageCleanup: true);
        EnableMainModel();

        if (SaveLoadHandler.Instance != null)
        {
            SaveLoadHandler.Instance.data.selectedModelPath = "";
            SaveLoadHandler.Instance.SaveToDisk();
        }


        StartCoroutine(ReleaseRamAndUnloadAssetsCo());
    }

    private void DisableMainModel()
    {
        if (mainModel != null)
            mainModel.SetActive(false);
    }

    private void EnableMainModel()
    {
        if (mainModel == null) return;

        mainModel.SetActive(true);
        // The baked scene model may not carry the pet animator controller, so make
        // sure the animator is wired before the model becomes visible.
        PrepareAnimator(mainModel);

        InjectBakedModelComponents(mainModel);
        PetVisualTweaks.SetTarget(mainModel.transform.parent != null ? mainModel.transform.parent : mainModel.transform);
        PetVisualTweaks.Reapply(); // freshly activated model materials need the current brightness
        var layout = PetWindowLayout.Instance;
        if (layout != null) layout.InvalidateModelBounds();
    }

    /// <summary>
    /// Template components that the baked scene model needs. Custom models get the whole
    /// template in <see cref="FinalizeLoadedModel"/>; the baked model used to get nothing,
    /// which silently disabled mouse tracking (and every other pet behaviour) on first run.
    /// The rest of the template (window snapping, gravity, locomotion, particles) is still
    /// left to custom models so the baked pet keeps its plain behaviour.
    /// </summary>
    /// <summary>
    /// Components the baked scene model needs. Deliberately NOT "everything on the template":
    /// HandHolder and IKFix also write the arm/spine IK, and adding them dropped PetReachIK's
    /// arm weight to zero and skewed the head pitch. Only behaviours that are purely additive
    /// (read the rig, never write it) are listed here.
    /// </summary>
    private static readonly string[] BakedModelComponents =
    {
        "AvatarMouseTracking",      // head / spine / eye follow
        "AvatarAnimatorController", // idle switching + the "being carried" state
        "UniversalBlendshapes",     // expression channel; without it every SetWeight is a no-op
        "AvatarHeadPatHandler",     // head-pat: spring-bone touch + HairStroke + Joy/Fun expression
        "AvatarHideHandler",        // carry to an outer screen edge -> cling clip + hide to tray
    };

    private void InjectBakedModelComponents(GameObject model)
    {
        if (model == null) return;
        EnsureTaskbarLay(model);
        var host = ResolveAvatarHost(model, out var animator);
        var template = GetTemplateSource();
        if (template == null) return;

        foreach (var templateComp in template.GetComponents<MonoBehaviour>())
        {
            if (templateComp == null) continue;
            var type = templateComp.GetType();
            if (System.Array.IndexOf(BakedModelComponents, type.Name) < 0) continue;
            if (host.GetComponent(type) != null) continue;
            InjectOne(templateComp, type, host, animator);
        }
        EnsureEyeGazeLock(model);
    }

    /// <summary>
    /// Snapshot of the template components. Lives outside the scene hierarchy and survives
    /// model switches, so a lost/missing scene reference can never leave a freshly loaded
    /// avatar without interaction components.
    /// </summary>
    private static string ChildNames(GameObject go)
    {
        if (go == null) return "null";
        var sb = new System.Text.StringBuilder();
        foreach (Transform t in go.transform)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(t.name).Append('#').Append(t.gameObject.GetInstanceID());
        }
        return sb.ToString();
    }

    private GameObject GetTemplateSource()
    {
        if (componentTemplatePrefab != null) return componentTemplatePrefab;
        return templateBackup;
    }

    private void EnsureTemplateBackup()
    {
        if (componentTemplatePrefab == null || templateBackup != null) return;
        templateBackup = Instantiate(componentTemplatePrefab);
        templateBackup.name = "componentTemplateBackup";
        templateBackup.hideFlags = HideFlags.HideAndDontSave;
        templateBackup.SetActive(false);
        DontDestroyOnLoad(templateBackup);
        Debug.Log("[VRMLoader] template snapshot: source='" + componentTemplatePrefab.name + "'#" + componentTemplatePrefab.GetInstanceID() +
                  " backup#" + templateBackup.GetInstanceID());
    }

    /// <summary>
    /// The object that owns the Animator (and Vrm10Instance, for VRM1). Components added for a
    /// loaded model must live there: every behaviour resolves its rig through
    /// GetComponent&lt;Animator&gt;() / GetBoneTransform on its own GameObject.
    /// </summary>
    private static GameObject ResolveAvatarHost(GameObject model, out Animator animator)
    {
        animator = null;
        if (model == null) return null;

        var vrm10 = model.GetComponentInChildren<UniVRM10.Vrm10Instance>(true);
        if (vrm10 != null)
            animator = vrm10.GetComponent<Animator>();
        if (animator == null)
            animator = model.GetComponentInChildren<Animator>(true);

        if (animator != null) return animator.gameObject;
        return vrm10 != null ? vrm10.gameObject : model;
    }

    private static void ApplyModelLayer(GameObject model)
    {
        if (model == null) return;
        int petLayer = LayerMask.NameToLayer("Model");
        if (petLayer < 0) petLayer = 10;
        foreach (var t in model.GetComponentsInChildren<Transform>(true))
            t.gameObject.layer = petLayer;
    }

    private void PrepareAnimator(GameObject model)
    {
        ResolveAvatarHost(model, out var animator);
        if (animator == null) return;
        if (animatorController != null) animator.runtimeAnimatorController = animatorController;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        // The controller's default state is "Intro" (the startup wavehands greeting). Let it
        // play on the first avatar only; switching models later must resume Idle directly.
        if (introPlayedOnce)
        {
            int idle = Animator.StringToHash("Idle");
            animator.Play(idle, 0, 0f);
            int loco = animator.GetLayerIndex("Locomotion Layer");
            if (loco > 0 && animator.HasState(loco, idle)) animator.Play(idle, loco, 0f);
        }
        introPlayedOnce = true;
    }

    private void ClearPreviousCustomModel(bool skipRawImageCleanup = false)
    {
        if (customModelOutput != null)
        {
            var children = new List<Transform>();
            foreach (Transform child in customModelOutput.transform) children.Add(child);
            foreach (var child in children)
            {
                if (child == null) continue;
                var go = child.gameObject;
                if (go == mainModel) continue;
                // The scene's componentTemplate also lives under this container. Destroying it
                // used to break every later model switch: the injection source was gone, so new
                // avatars got no mouse tracking / reach IK / head pat components at all.
                if (componentTemplatePrefab != null &&
                    (go == componentTemplatePrefab || go.transform.IsChildOf(componentTemplatePrefab.transform))) continue;
                if (templateBackup != null &&
                    (go == templateBackup || go.transform.IsChildOf(templateBackup.transform))) continue;
                CleanupRawImages(go);
                Destroy(go);
            }
        }

        if (currentBundle != null)
        {
            currentBundle.Unload(true);
            currentBundle = null;
        }

        currentGltf = null;

        if (!skipRawImageCleanup)
            CleanupAllRawImagesInScene();
    }

    private void EnableSkinnedMeshRenderers(GameObject model)
    {
        foreach (var skinnedMesh in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            skinnedMesh.enabled = true;
    }

    private void InjectComponentsFromPrefab(GameObject prefabTemplate, GameObject targetModel)
    {
        if (targetModel == null) return;
        EnsureTaskbarLay(targetModel);
        var host = ResolveAvatarHost(targetModel, out var animator);

        if (prefabTemplate == null)
        {
            Debug.LogError("[VRMLoader] componentTemplate is missing; loaded model gets no interaction components: " + targetModel.name);
            return;
        }

        int added = 0;
        foreach (var templateComp in prefabTemplate.GetComponents<MonoBehaviour>())
        {
            if (templateComp == null) continue;
            var type = templateComp.GetType();
            if (host.GetComponent(type) != null) continue;
            if (InjectOne(templateComp, type, host, animator)) added++;
        }
        Debug.Log("[VRMLoader] injected " + added + " components onto '" + host.name + "' (model=" + targetModel.name +
                  " layer=" + targetModel.layer + " animator=" + (animator != null) +
                  " human=" + (animator != null && animator.isHuman) +
                  " controller=" + (animator != null && animator.runtimeAnimatorController != null) + ")");
    }

    private bool InjectOne(Component templateComp, Type type, GameObject host, Animator animator)
    {
        var added = host.AddComponent(type);
        if (added == null) return false;
        CopyComponentValues(templateComp, added);
        BindAnimator(type, added, animator);
        return true;
    }

    private static readonly string[] AnimatorFieldNames = { "animator", "avatarAnimator" };

    /// <summary>
    /// Hands the rig to a freshly injected behaviour: through its SetAnimator(Animator) hook
    /// when it has one, and through the common backing fields otherwise. Only "animator" used
    /// to be assigned; behaviours that keep the rig in "avatarAnimator" (taskbar controller,
    /// voice reaction, gravity, sway, ...) ran with a null rig on every custom model.
    /// </summary>
    private static void BindAnimator(Type type, Component comp, Animator animator)
    {
        if (comp == null || animator == null) return;
        try
        {
            var setAnim = type.GetMethod("SetAnimator", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(Animator) }, null);
            if (setAnim != null) setAnim.Invoke(comp, new object[] { animator });
        }
        catch (Exception e)
        {
            Debug.LogWarning("[VRMLoader] SetAnimator failed for " + type.Name + ": " + e.Message);
        }

        foreach (var fieldName in AnimatorFieldNames)
        {
            var field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null && field.FieldType == typeof(Animator)) field.SetValue(comp, animator);
        }
    }

    /// <summary>
    /// Adds the taskbar-lay behaviour to whichever object actually carries the Animator.
    /// It is not part of componentTemplatePrefab (that prefab is the window-snap/occluder rig),
    /// so both the baked default avatar and a loaded VRM get it explicitly - the baked path used
    /// to receive only the four whitelisted components, which is why the lay feature silently
    /// never ran on the default model.
    /// </summary>
    private static void EnsureTaskbarLay(GameObject model)
    {
        if (model == null) return;
        var host = ResolveAvatarHost(model, out var animator);
        if (host.GetComponent<PetTaskbarLay>() == null)
        {
            var lay = host.AddComponent<PetTaskbarLay>();
            lay.SetAnimator(animator);
        }
    }

    /// <summary>
    /// Attaches the model-agnostic eye lock to every avatar (baked or imported VRM0/VRM1),
    /// so each model captures and keeps its own eye rest angle and pupils follow the head only.
    /// </summary>
    private static void EnsureEyeGazeLock(GameObject model)
    {
        if (model == null) return;
        var host = ResolveAvatarHost(model, out var animator);
        if (host == null) return;
        var eyeLock = host.GetComponent<PetEyeGazeLock>();
        if (eyeLock == null)
        {
            eyeLock = host.AddComponent<PetEyeGazeLock>();
            eyeLock.SetAnimator(animator);
        }
        eyeLock.Bind();
    }

    private void CopyComponentValues(Component source, Component destination)
    {
        if (source == null || destination == null) return;
        var type = source.GetType();
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var field in fields)
        {
            if (field.IsDefined(typeof(SerializeField), true) || field.IsPublic)
                field.SetValue(destination, field.GetValue(source));
        }
        var props = type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .Where(p => p.CanWrite && p.GetSetMethod(true) != null);
        foreach (var prop in props)
        {
            // Never copy the UnityEngine.Object / Component plumbing properties. In particular
            // "name": writing it onto the freshly added component's GameObject renamed every
            // loaded avatar to "componentTemplate" (the template's object name), and "tag" /
            // "hideFlags" / "enabled" belong to the instance, not to the template's values.
            // Only the behaviour's own properties are meant here.
            var declaring = prop.DeclaringType;
            if (declaring == typeof(UnityEngine.Object) || declaring == typeof(Component) ||
                declaring == typeof(Behaviour) || declaring == typeof(MonoBehaviour) ||
                declaring == typeof(GameObject) || declaring == typeof(Transform))
                continue;
            if (prop.GetIndexParameters().Length != 0) continue;
            try { prop.SetValue(destination, prop.GetValue(source)); }
            catch { }
        }
    }

    private System.Collections.IEnumerator DelayedRefreshStats()
    {
        yield return null;
        var stats = FindObjectOfType<RuntimeModelStats>();
        if (stats != null)
            stats.RefreshNow();
    }

    public int GetTotalPolygons(GameObject model)
    {
        int total = 0;
        foreach (var meshFilter in model.GetComponentsInChildren<MeshFilter>(true))
        {
            var mesh = meshFilter.sharedMesh;
            if (mesh != null)
                total += mesh.triangles.Length / 3;
        }
        foreach (var skinned in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = skinned.sharedMesh;
            if (mesh != null)
                total += mesh.triangles.Length / 3;
        }
        return total;
    }

    public void ActivateDefaultModel()
    {
        ClearPreviousCustomModel(skipRawImageCleanup: true);
        EnableMainModel();

        if (SaveLoadHandler.Instance != null)
        {
            SaveLoadHandler.Instance.data.selectedModelPath = "";
            SaveLoadHandler.Instance.SaveToDisk();
        }


        StartCoroutine(ReleaseRamAndUnloadAssetsCo());
        SettingsHandlerUtility.ReloadAllSettingsHandlers();
    }

    private System.Collections.IEnumerator ReleaseRamAndUnloadAssetsCo()
    {
        yield return Resources.UnloadUnusedAssets();
        yield return null;
        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();
    }

    private void CleanupRawImages(GameObject obj)
    {
        if (obj == null) return;
        var rawImages = obj.GetComponentsInChildren<RawImage>(true);
        foreach (var rawImage in rawImages)
            rawImage.texture = null;
    }

    private void CleanupAllRawImagesInScene()
    {
        var rawImages = GameObject.FindObjectsOfType<RawImage>(true);
        foreach (var rawImage in rawImages)
            rawImage.texture = null;
    }

    private bool IsDLCReference(string path)
    {
#if UNITY_EDITOR
        if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            return true;
#endif
        if (!File.Exists(path) && !path.EndsWith(".vrm") && !path.EndsWith(".me"))
            return true;
        return false;
    }

    private GameObject FindDLCByName(string name)
    {
        var library = FindObjectOfType<AvatarLibraryMenu>();
        if (library == null) return null;
        foreach (var dlc in library.dlcAvatars)
        {
#if UNITY_EDITOR
            string assetPath = AssetDatabase.GetAssetPath(dlc.prefab);
            if (assetPath == name) return dlc.prefab;
#endif
            if (dlc.prefab != null && dlc.prefab.name == name) return dlc.prefab;
        }
        return null;
    }

    public GameObject GetCurrentModel()
    {
        return currentModel;
    }
}
public sealed class GltfInstanceDisposer : MonoBehaviour
{
    private UniGLTF.RuntimeGltfInstance inst;

    public void Bind(UniGLTF.RuntimeGltfInstance i)
    {
        inst = i;
    }

    private void OnDestroy()
    {
        try { inst?.Dispose(); } catch { }
    }
}
