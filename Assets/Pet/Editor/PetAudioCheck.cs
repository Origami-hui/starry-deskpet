using UnityEngine;

/// <summary>
/// Editor-side probe for the sound-effect bank: proves the clips really resolve through
/// <c>Resources.Load</c> after <c>Assets/Pet/Audio</c> moved under <c>Resources</c>.
/// Run headless: Unity.exe -batchmode -quit -executeMethod PetAudioCheck.Run
/// </summary>
public static class PetAudioCheck
{
    public static void Run()
    {
        var all = Resources.LoadAll<AudioClip>("Audio");
        Debug.Log("[AudioCheck] clips under Resources/Audio = " + (all != null ? all.Length : 0));
        Debug.Log("[AudioCheck] verify: " + PetAudio.VerifyAll());
        PetAudio.Enabled = true;
        PetAudio.Master = 0.7f;
        Debug.Log("[AudioCheck] drag: " + PetAudio.Play("Audio/ME_02/PET/Drag_v2", 0.6f, 0.6f, 1.2f));
        Debug.Log("[AudioCheck] describe: " + PetAudio.Describe());
    }
}
