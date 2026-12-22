#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Assigns the desk pet's application icon (an import of the InsideOut icon) to the
/// Windows Standalone player and builds it IN THE SAME PROCESS, so the icon—which
/// PlayerSettings only holds in memory during a batchmode executeMethod—is baked into
/// the exe. A plain icon-asset in Assets does not change the built exe.
///
///   Unity.exe -batchmode -quit -nographics -projectPath <root> \
///       -executeMethod PetIconSetup.BuildWithIcon -logFile <log>
/// </summary>
public static class PetIconSetup
{
    private const string IconPath = "Assets/Pet/Icons/AppIcon.png";
    private const string OutputExe = "Build/StarryDeskPet.exe";

    public static void Apply()
    {
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(IconPath);
        if (tex == null)
        {
            Debug.LogError("[PetIconSetup] icon not found at " + IconPath);
            return;
        }
        PlayerSettings.SetIconsForTargetGroup(BuildTargetGroup.Standalone, new Texture2D[] { tex });
        var readback = PlayerSettings.GetIconsForTargetGroup(BuildTargetGroup.Standalone);
        Debug.Log("[PetIconSetup] icon applied: " + tex.width + "x" + tex.height +
                  " slots=" + (readback == null ? "null" : readback.Length.ToString()));
    }

    /// <summary>Set the icon then build the player, both in one editor process.</summary>
    public static void BuildWithIcon()
    {
        Apply();
        var opts = new BuildPlayerOptions
        {
            scenes = new string[] { "Assets/Pet/Scenes/PetMain.unity" },
            locationPathName = OutputExe,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };
        BuildReport report = BuildPipeline.BuildPlayer(opts);
        Debug.Log("[PetIconSetup] build result=" + report.summary.result +
                  " exe=" + OutputExe);
    }
}
#endif
