using UnityEngine;

/// <summary>
/// Shared random-playback scheduler for looping clip playlists (the idle playlist and the
/// taskbar sit-loop playlist). It owns the auto-switch timer and always picks the next clip at
/// random from the list, never repeating the one that is currently playing when there are
/// alternatives. Both playlists feed their list length in and receive the next index back.
/// </summary>
public sealed class RandomClipRotator
{
    private float timer;
    private int currentIndex = -1;

    /// <summary>Index of the playlist entry currently playing (-1 when the list is empty).</summary>
    public int CurrentIndex { get { return currentIndex; } }

    /// <summary>Restart the switch timer without changing the current entry.</summary>
    public void ResetTimer()
    {
        timer = 0f;
    }

    /// <summary>Pick a random starting entry (fresh session / new playlist) and restart the timer.</summary>
    public int Reset(int count)
    {
        timer = 0f;
        currentIndex = count > 0 ? PickRandomIndex(count, -1) : -1;
        return currentIndex;
    }

    /// <summary>Keep the current entry valid when the playlist length changes.</summary>
    public void SyncCount(int count)
    {
        if (count <= 0) currentIndex = -1;
        else if (currentIndex < 0) currentIndex = PickRandomIndex(count, -1);
        else if (currentIndex >= count) currentIndex %= count;
    }

    /// <summary>Jump to a known entry (preview / debug); restarts the timer.</summary>
    public void SetCurrent(int index, int count)
    {
        timer = 0f;
        currentIndex = count > 0 ? ((index % count) + count) % count : -1;
    }

    /// <summary>
    /// Advance the timer. Returns true once per interval with a new random index; otherwise
    /// <paramref name="next"/> is the currently playing index.
    /// </summary>
    public bool Tick(float deltaTime, int count, float interval, bool autoSwitch, out int next)
    {
        next = currentIndex;
        if (!autoSwitch || count <= 0) return false;
        timer += deltaTime;
        if (timer < interval) return false;
        timer = 0f;
        if (count <= 1)
        {
            currentIndex = 0;
            next = 0;
            return false;
        }
        currentIndex = PickRandomIndex(count, currentIndex);
        next = currentIndex;
        return true;
    }

    /// <summary>Uniform random index in [0, count); avoids <paramref name="avoid"/> when possible.</summary>
    public static int PickRandomIndex(int count, int avoid)
    {
        if (count <= 1) return 0;
        if (avoid < 0 || avoid >= count) return Random.Range(0, count);
        int pick = Random.Range(0, count - 1);
        if (pick >= avoid) pick++;
        return pick;
    }
}
