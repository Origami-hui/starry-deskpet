using System;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Small file helpers shared by the config / chat / memory stores.
///
/// Saving state used to be copy-pasted in four places with slightly different durability:
/// chats.json and memories.jsonl wrote a temp file and swapped it in, while pet-config.json
/// and the avatar settings truncated the destination in place. A crash (or the force-kill used
/// by the launcher / updater) during that write left a half-written JSON that the next launch
/// treated as "no settings". All stores now go through <see cref="WriteAllTextAtomic"/>.
/// </summary>
public static class PetFileUtil
{
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="path"/> via a sibling temp file and
    /// an atomic replace, so readers only ever see the old or the complete new file.
    /// Returns true on success; failures are logged (never thrown) so a full disk cannot crash
    /// the pet on shutdown.
    /// </summary>
    public static bool WriteAllTextAtomic(string path, string content, string logTag = "PetFileUtil")
    {
        if (string.IsNullOrEmpty(path)) return false;
        string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            File.WriteAllText(tmp, content ?? "", Utf8NoBom);
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); }
                catch
                {
                    // Some cloud-synced / AV-locked folders reject Replace; copy still leaves
                    // the temp file intact until the copy completes.
                    File.Copy(tmp, path, true);
                    File.Delete(tmp);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[" + logTag + "] save " + Path.GetFileName(path) + " failed: " + e.Message);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    /// <summary>Deletes a file or directory tree, ignoring "already gone" / locked errors.</summary>
    public static void DeleteQuietly(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch { }
    }
}
