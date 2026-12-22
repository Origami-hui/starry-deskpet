#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Verify all mood-motion bundles can be loaded from Application.streamingAssetsPath exactly as
/// EmotionMotionPlayer does at runtime. -executeMethod EmotionBundleCheck.Run
/// </summary>
public static class EmotionBundleCheck
{
    public static void Run()
    {
        string dir = Path.Combine(Application.streamingAssetsPath, "pet-animations");
        Debug.Log("[EmoCheck] dir=" + dir + " exists=" + Directory.Exists(dir));
        string[] stems =
        {
            "@ka_idle28_laugh_ka_idle28_laugh", "@ka_idle36_yay_ka_idle36_yay",
            "@ka_idle66_jumpforjoy_ka_idle66_jumpforjoy", "@ka_idle38_cry_ka_idle38_cry",
            "@ka_idle67_feeldown_ka_idle67_feeldown", "@ka_idle27_angry_ka_idle27_angry",
            "@ka_idle42_taunt_ka_idle42_taunt", "@ka_idle29_surprised_ka_idle29_surprised",
            "@ka_idle08_comeupwithanidea_ka_idle08_comeupwithanidea", "@ka_idle04_lookatfeet_ka_idle04_lookatfeet",
            "@ka_idle01_breathing_ka_idle01_breathing", "@ka_idle16_wavehands_ka_idle16_wavehands",
            "@ka_idle44_greetingbow_ka_idle44_greetingbow", "@ka_idle18_shy_ka_idle18_shy",
            "@ka_idle37_tsundere_ka_idle37_tsundere", "@ka_idle65_thumbsup_ka_idle65_thumbsup"
        };
        int ok = 0;
        foreach (string stem in stems)
        {
            string path = Path.Combine(dir, stem + ".bundle");
            if (!File.Exists(path)) { Debug.LogError("[EmoCheck] MISSING " + stem); continue; }
            var ab = AssetBundle.LoadFromFile(path);
            if (ab == null) { Debug.LogError("[EmoCheck] LOAD FAIL " + stem); continue; }
            var clips = ab.LoadAllAssets<AnimationClip>();
            var c = clips != null && clips.Length > 0 ? clips.OrderByDescending(x => x.length).First() : null;
            if (c == null || !c.isHumanMotion) { Debug.LogError("[EmoCheck] BAD CLIP " + stem); ab.Unload(true); continue; }
            ok++;
            ab.Unload(true);
        }
        Debug.Log("[EmoCheck] DONE " + ok + "/" + stems.Length + " mood bundles loadable from StreamingAssets.");
        EditorApplication.Exit(ok == stems.Length ? 0 : 1);
    }
}
#endif
