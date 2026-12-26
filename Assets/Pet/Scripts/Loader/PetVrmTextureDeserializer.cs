using System;
using System.Threading.Tasks;
using UniGLTF;
using UnityEngine;

/// <summary>
/// Caps VRM/GLB texture resolution at import time.
///
/// Some user avatars ship a single 8192x8192 PNG. UniGLTF's default deserializer creates a
/// full-size ARGB32 Texture2D (256 MB with mipmaps) and keeps the CPU-readable copy alive,
/// which is what makes the pet process commit 1 GB+ during startup and keeps Unity's splash
/// on screen for seconds while the PNG is decoded on the main thread. The character is only
/// 259x368 px on the desktop, so anything above 2048 is wasted anyway.
///
/// Textures are downscaled once, off the main thread only in the sense that UniGLTF awaits
/// between steps; the actual blit is a cheap GPU op compared with decoding an 8K PNG.
/// Pass -vrmtex=N to override the cap (256..8192).
/// </summary>
public sealed class PetVrmTextureDeserializer : ITextureDeserializer
{
    public static int MaxTextureSize = 1024;

    public async Task<Texture2D> LoadTextureAsync(DeserializingTextureInfo textureInfo, IAwaitCaller awaitCaller)
    {
        if (textureInfo == null || textureInfo.ImageData == null) return null;

        try
        {
            bool linear = textureInfo.ColorSpace == UniGLTF.ColorSpace.Linear;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, textureInfo.UseMipmap, linear);
            if (!texture.LoadImage(textureInfo.ImageData, false))
            {
                UnityEngine.Object.DestroyImmediate(texture);
                return null;
            }

            int longest = Mathf.Max(texture.width, texture.height);
            if (longest > MaxTextureSize)
            {
                float scale = (float)MaxTextureSize / longest;
                int w = Mathf.Max(1, Mathf.RoundToInt(texture.width * scale));
                int h = Mathf.Max(1, Mathf.RoundToInt(texture.height * scale));

                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32,
                    linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
                Graphics.Blit(texture, rt);

                var small = new Texture2D(w, h, TextureFormat.RGBA32, textureInfo.UseMipmap, linear);
                RenderTexture.active = rt;
                small.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                RenderTexture.active = null;
                RenderTexture.ReleaseTemporary(rt);

                // Dropping the 8K source immediately is what keeps the import peak low.
                small.Apply(false, true);   // no CPU-readable copy either (was leaking a full RGBA buffer)
                UnityEngine.Object.DestroyImmediate(texture);
                texture = small;
                Debug.Log("[VRM] downscaled texture " + longest + " -> " + Mathf.Max(w, h) +
                          " (cap=" + MaxTextureSize + ")");
            }
            else
            {
                // No CPU-readable copy after import: the mesh materials only need the GPU texture.
                texture.Apply(false, true);
            }

            await awaitCaller.NextFrame();

            texture.wrapModeU = textureInfo.WrapModeU;
            texture.wrapModeV = textureInfo.WrapModeV;
            texture.filterMode = textureInfo.FilterMode;
            return texture;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[VRM] texture import failed: " + e.Message);
            return null;
        }
    }
}
