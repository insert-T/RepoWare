using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace Insightware.Styles
{
    /// <summary>
    /// Shared high-resolution Insightware product mark loaded from the plugin's
    /// embedded resources, so the icon works regardless of the game's working folder.
    /// </summary>
    internal static class ProductIconAsset
    {
        private const string ResourceName = "RepoInsighware.Assets.InsightwareProductIcon.png";
        private static Texture2D texture;
        private static bool loadAttempted;
        private static bool warningLogged;

        internal static Texture2D Get()
        {
            if (texture != null || loadAttempted)
                return texture;

            loadAttempted = true;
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

                Texture2D loaded = new Texture2D(2, 2, TextureFormat.RGBA32, true, true)
                {
                    name = "Insightware_ProductIcon_iOSRounded",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };

                if (!TryLoadPng(loaded, bytes))
                {
                    DestroyTexture(loaded);
                    throw new InvalidOperationException("Unity could not decode the embedded product icon PNG.");
                }

                // Generate a full mip chain offline from the 1024px master for
                // clean minification in the 18–28px in-game logo slots.
                loaded.Apply(true, true);
                loaded.wrapMode = TextureWrapMode.Clamp;
                loaded.filterMode = FilterMode.Trilinear;
                loaded.hideFlags = HideFlags.HideAndDontSave;
                texture = loaded;
            }
            catch (Exception ex)
            {
                if (!warningLogged)
                {
                    warningLogged = true;
                    Debug.LogWarning("[Insightware] Product icon could not be loaded: " + ex.Message);
                }
            }

            return texture;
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
