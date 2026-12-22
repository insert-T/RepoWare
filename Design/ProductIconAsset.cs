using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace Insightware.Styles
{
    /// <summary>
    /// Shared high-resolution Insightware product mark loaded from the plugin's
    /// embedded resources, so the icon works regardless of the game's working folder.
    ///
    /// The artwork can be any PNG or JPEG: it is cropped to a centred square and
    /// gets the iPhone-style rounded corners here, so the file needs no preparation.
    /// </summary>
    internal static class ProductIconAsset
    {
        private const string ResourceName = "RepoInsighware.Assets.InsightwareProductIcon.png";

        // Large enough for the 18–28px logo slots, small enough to build instantly.
        private const int MaxIconSize = 256;

        private static Texture2D texture;
        private static bool loadAttempted;
        private static bool warningLogged;

        internal static Texture2D Get()
        {
            if (texture != null || loadAttempted)
                return texture;

            loadAttempted = true;
            Texture2D source = null;
            Texture2D rounded = null;
            try
            {
                byte[] bytes;
                Assembly assembly = Assembly.GetExecutingAssembly();
                using (Stream stream = assembly.GetManifestResourceStream(ResourceName))
                {
                    if (stream == null)
                        throw new InvalidOperationException("Embedded resource not found: " + ResourceName);

                    bytes = new byte[(int)stream.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = stream.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0)
                            throw new EndOfStreamException("Could not read the complete product icon.");
                        offset += read;
                    }
                }

                source = new Texture2D(2, 2, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };

                if (!TryLoadPng(source, bytes))
                    throw new InvalidOperationException("Unity could not decode the embedded product icon.");

                int size = Mathf.Min(MaxIconSize, Mathf.Min(source.width, source.height));
                Color32[] pixels = BuildRoundedIcon(source.GetPixels32(), source.width, source.height, size);

                // A separate RGBA texture: decoding a JPEG leaves one without alpha.
                rounded = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
                {
                    name = "Insightware_ProductIcon_iOSRounded",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                rounded.SetPixels32(pixels);

                // Mip chain for clean minification in the small in-game logo slots.
                rounded.Apply(true, true);
                texture = rounded;
                rounded = null;
            }
            catch (Exception ex)
            {
                if (!warningLogged)
                {
                    warningLogged = true;
                    Debug.LogWarning("[Insightware] Product icon could not be loaded: " + ex.Message);
                }
            }
            finally
            {
                DestroyTexture(source);
                DestroyTexture(rounded);
            }

            return texture;
        }

        // Centre-crops the image to a square, scales it down to size x size and
        // multiplies its alpha by the rounded mask.
        private static Color32[] BuildRoundedIcon(Color32[] source, int width, int height, int size)
        {
            int side = Math.Min(width, height);
            int left = (width - side) / 2;
            int bottom = (height - side) / 2;
            Color32[] result = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                int y0 = bottom + (int)((long)y * side / size);
                int y1 = bottom + (int)(((long)(y + 1) * side + size - 1) / size);

                for (int x = 0; x < size; x++)
                {
                    int x0 = left + (int)((long)x * side / size);
                    int x1 = left + (int)(((long)(x + 1) * side + size - 1) / size);

                    // Average of the covered source pixels, colour weighted by alpha.
                    long red = 0, green = 0, blue = 0, alpha = 0;
                    for (int sy = y0; sy < y1; sy++)
                    {
                        for (int sx = x0; sx < x1; sx++)
                        {
                            Color32 c = source[sy * width + sx];
                            red += c.r * c.a;
                            green += c.g * c.a;
                            blue += c.b * c.a;
                            alpha += c.a;
                        }
                    }

                    if (alpha == 0)
                        continue;   // fully transparent in the artwork itself

                    // The colour is kept under the mask, so the mips get no dark fringe.
                    float opacity = alpha / (float)((y1 - y0) * (x1 - x0));
                    result[y * size + x] = new Color32(
                        (byte)(red / alpha),
                        (byte)(green / alpha),
                        (byte)(blue / alpha),
                        (byte)(opacity * RoundedMask(x, y, size) + 0.5f));
                }
            }

            return result;
        }

        // Anti-aliased iPhone-like squircle: |x|^5 + |y|^5 <= 1. Unlike a plain
        // rounded rectangle, the straight sides flow smoothly into the corners.
        private static float RoundedMask(int px, int py, int size)
        {
            double half = size * 0.5;
            double x = Math.Abs(px + 0.5 - half) / half;
            double y = Math.Abs(py + 0.5 - half) / half;
            double x4 = x * x * x * x;
            double y4 = y * y * y * y;
            double shape = x4 * x + y4 * y;
            if (shape < 0.5)
                return 1f;

            // Distance to the edge in pixels, from the gradient of the shape.
            double distance = (1.0 - shape) / (5.0 * Math.Sqrt(x4 * x4 + y4 * y4)) * half;
            return (float)Math.Max(0.0, Math.Min(1.0, distance + 0.5));
        }

        private static bool TryLoadPng(Texture2D target, byte[] data)
        {
            Type imageConversion = null;
            try
            {
                imageConversion = Type.GetType(
                    "UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
            }
            catch { }

            if (imageConversion == null)
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length && imageConversion == null; i++)
                {
                    try { imageConversion = assemblies[i].GetType("UnityEngine.ImageConversion", false); }
                    catch { }
                }
            }

            if (imageConversion != null)
            {
                MethodInfo method = imageConversion.GetMethod(
                    "LoadImage",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new Type[] { typeof(Texture2D), typeof(byte[]), typeof(bool) },
                    null);
                if (method != null)
                {
                    object result = method.Invoke(null, new object[] { target, data, false });
                    return result is bool && (bool)result;
                }
            }

            // Compatibility with Unity versions that expose LoadImage on Texture2D.
            MethodInfo instanceMethod = typeof(Texture2D).GetMethod(
                "LoadImage",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new Type[] { typeof(byte[]) },
                null);
            if (instanceMethod == null)
                return false;

            object instanceResult = instanceMethod.Invoke(target, new object[] { data });
            return instanceResult is bool && (bool)instanceResult;
        }

        internal static void Release()
        {
            if (texture != null)
                DestroyTexture(texture);
            texture = null;
            loadAttempted = false;
            warningLogged = false;
        }

        private static void DestroyTexture(Texture2D value)
        {
            if (value == null)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(value);
            else
                UnityEngine.Object.DestroyImmediate(value);
        }
    }
}
