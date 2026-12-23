using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RepoInsighware.Design
{
    /// <summary>
    /// Low-resolution backdrop capture for one liquid-glass surface (menu window,
    /// Island or watermark). The camera image is cropped to the surface, blurred
    /// offscreen, and then drawn as the very first thing inside the owning window.
    /// This guarantees the blur stays underneath all labels and controls and avoids
    /// a full-screen alpha-mask overlay.
    ///
    /// Crop, blur and rounded mask run entirely on the GPU. The former
    /// ReadPixels / CPU blur / re-upload path forced the CPU to wait for the whole
    /// frame to finish rendering on every capture; it is kept only as a fallback
    /// for devices without the built-in Hidden/Internal-Colored shader.
    /// </summary>
    public sealed class LiquidGlassBlur : MonoBehaviour
    {
        private const int Downsample = 4;
        // Refresh at ~30 fps on a 60 fps game.
        private const int CaptureIntervalFrames = 2;
        private const int BlurPadding = 8;
        private const float WindowCornerRadius = 11f;
        private const float CaptureOpacity = 0.92f;

        private Rect windowRect;
        private float requestedOpacity;
        private bool requested;
        private int lastCaptureFrame = -1000;
        private float lastImageEffectTime = -1000f;
        private bool captureFailureLogged;
        // Corner radius used when masking the captured backdrop to the window.
        // Surfaces with a different pill radius (Island, watermark) override it.
        private float configuredRadius = WindowCornerRadius;

        // GPU path: the finished backdrop (blurred colour + mask in alpha).
        private RenderTexture windowTarget;

        // CPU fallback resources; allocated only when the GPU path is unavailable.
        private Texture2D captureTexture;
        private Texture2D windowTexture;
        private Color32[] capturePixels;
        private Color32[] workPixels;
        private Color32[] windowPixels;
        private int captureWidth;
        private int captureHeight;
        private int windowWidth;
        private int windowHeight;

        private LiquidGlassCameraHook hook;

        /// <summary>Geometry of one capture, in quarter-resolution camera pixels.</summary>
        private struct CaptureLayout
        {
            public int ReducedWidth;
            public int ReducedHeight;
            public float ScaleX;
            public float ScaleY;
            public int CropX;
            public int CropY;
            public int CropWidth;
            public int CropHeight;
            public int LocalX;          // window origin inside the crop
            public int LocalY;
            public int TargetWidth;
            public int TargetHeight;
        }

        internal bool HasRecentCapture
        {
            get
            {
                return Time.frameCount - lastCaptureFrame < CaptureIntervalFrames + 3 &&
                       Time.unscaledTime - lastImageEffectTime < 0.75f &&
                       CurrentBackdrop() != null;
            }
        }

        internal void Configure(Rect rect, bool isRequested, float opacity, float cornerRadius = WindowCornerRadius)
        {
            windowRect = rect;
            requested = isRequested;
            requestedOpacity = Mathf.Clamp01(opacity);
            configuredRadius = cornerRadius;
        }

        /// <summary>Draw only inside the window callback, before any content.</summary>
        internal void DrawWindow(Rect rect, float alpha)
        {
            if (!requested || Event.current == null || Event.current.type != EventType.Repaint ||
                !HasRecentCapture)
                return;

            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(alpha));
            GUI.DrawTexture(rect, CurrentBackdrop(), ScaleMode.StretchToFill, true);
            GUI.color = previous;
        }

        private Texture CurrentBackdrop()
        {
            // A render texture loses its contents on a device reset / resolution change.
            if (windowTarget != null)
                return windowTarget.IsCreated() ? windowTarget : null;
            return windowTexture != null ? windowTexture : null;
        }

        // ============================================================
        // CAPTURE  (called by LiquidGlassCameraHook from OnRenderImage)
        // ============================================================

        internal void OnCameraImage(RenderTexture source)
        {
            lastImageEffectTime = Time.unscaledTime;

            if (!requested || Time.frameCount - lastCaptureFrame < CaptureIntervalFrames)
                return;

            CaptureLayout layout = BuildLayout(source);

            try
            {
                if (GlassGpu.Available)
                    CaptureOnGpu(source, layout);
                else
                    CaptureOnCpu(source, layout);

                lastCaptureFrame = Time.frameCount;
            }
            catch (System.Exception ex)
            {
                if (!captureFailureLogged)
                {
                    captureFailureLogged = true;
                    Debug.LogWarning("[IW] Liquid Glass blur capture failed: " + ex.Message);
                }
            }
        }

        private CaptureLayout BuildLayout(RenderTexture source)
        {
            CaptureLayout layout = new CaptureLayout();
            float screenWidth = Mathf.Max(1f, Screen.width);
            float screenHeight = Mathf.Max(1f, Screen.height);

            layout.ReducedWidth = Mathf.Max(1, source.width / Downsample);
            layout.ReducedHeight = Mathf.Max(1, source.height / Downsample);
            layout.ScaleX = layout.ReducedWidth / screenWidth;
            layout.ScaleY = layout.ReducedHeight / screenHeight;

            // Convert the GUI-space window bounds to the low-resolution camera
            // texture (which uses a bottom-left origin), with padding so the
            // blur kernel never samples a hard crop edge.
            int winLeft = Mathf.FloorToInt(windowRect.x * layout.ScaleX);
            int winBottom = Mathf.FloorToInt((Screen.height - windowRect.yMax) * layout.ScaleY);

            // Keep the output texture dimensions fixed while dragging. Using
            // ceil(xMax)-floor(xMin) made its size alternate at subpixel/low-res
            // boundaries, reallocating textures and visibly flashing the top/right rim.
            layout.TargetWidth = Mathf.Max(1, Mathf.CeilToInt(windowRect.width * layout.ScaleX));
            layout.TargetHeight = Mathf.Max(1, Mathf.CeilToInt(windowRect.height * layout.ScaleY));

            // Keep a fixed-size padded source crop too. Near a screen edge the crop
            // slides inward instead of shrinking, so the blur kernel and texture UVs
            // remain stable as the window is moved along that edge.
            layout.CropWidth = Mathf.Max(1, Mathf.Min(layout.ReducedWidth, layout.TargetWidth + BlurPadding * 2));
            layout.CropHeight = Mathf.Max(1, Mathf.Min(layout.ReducedHeight, layout.TargetHeight + BlurPadding * 2));
            layout.CropX = Mathf.Clamp(
                winLeft - BlurPadding, 0, Mathf.Max(0, layout.ReducedWidth - layout.CropWidth));
            layout.CropY = Mathf.Clamp(
                winBottom - BlurPadding, 0, Mathf.Max(0, layout.ReducedHeight - layout.CropHeight));
            layout.LocalX = winLeft - layout.CropX;
            layout.LocalY = winBottom - layout.CropY;
            return layout;
        }

        // ------------------------------------------------------------
        // GPU path
        // ------------------------------------------------------------

        private void CaptureOnGpu(RenderTexture source, CaptureLayout layout)
        {
            EnsureWindowTarget(layout.TargetWidth, layout.TargetHeight);

            // The blur has to average the encoded (sRGB) values, as the picture always did.
            // In a linear-space project the GPU would decode them on every read, so the
            // passes run on linear targets that hold a raw byte copy of the encoded image.
            bool rawPasses = GlassGpu.UseRawPasses;
            RenderTextureReadWrite passMode =
                rawPasses ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.Default;

            bool previousSrgbWrite = GL.sRGBWrite;
            RenderTexture encoded = null;
            RenderTexture ping = null;
            RenderTexture pong = null;
            RenderTexture masked = null;
            try
            {
                ping = GetBlurTarget(layout.CropWidth, layout.CropHeight, passMode);
                pong = GetBlurTarget(layout.CropWidth, layout.CropHeight, passMode);

                float invReducedWidth = 1f / layout.ReducedWidth;
                float invReducedHeight = 1f / layout.ReducedHeight;
                float invCropWidth = 1f / layout.CropWidth;
                float invCropHeight = 1f / layout.CropHeight;

                // Downsample only the part of the camera image behind the window.
                // This first copy keeps the camera's own sRGB write state.
                RenderTexture firstTarget = ping;
                if (rawPasses)
                {
                    encoded = GetBlurTarget(
                        layout.CropWidth, layout.CropHeight, RenderTextureReadWrite.sRGB);
                    firstTarget = encoded;
                }

                Graphics.Blit(
                    source,
                    firstTarget,
                    new Vector2(layout.CropWidth * invReducedWidth, layout.CropHeight * invReducedHeight),
                    new Vector2(layout.CropX * invReducedWidth, layout.CropY * invReducedHeight));

                if (rawPasses)
                    GlassGpu.CopyRaw(encoded, ping);

                // Every further copy reads one of our own targets, so whatever is decoded
                // on read has to be encoded on write.
                GL.sRGBWrite = !rawPasses && ping.sRGB;

                // A bilinear copy shifted by half a texel on both axes is a [1 1]/2 box
                // filter in X and Y. Four of them (alternating direction, so the image
                // stays centred) compose to exactly the 5x5 1-4-6-4-1 binomial kernel,
                // without needing a custom shader.
                Vector2 fullScale = Vector2.one;
                Vector2 halfTexel = new Vector2(0.5f * invCropWidth, 0.5f * invCropHeight);
                Graphics.Blit(ping, pong, fullScale, halfTexel);
                Graphics.Blit(pong, ping, fullScale, -halfTexel);
                Graphics.Blit(ping, pong, fullScale, halfTexel);
                Graphics.Blit(pong, ping, fullScale, -halfTexel);

                // Cut the padding away. Clamped sampling covers windows that reach
                // past the screen edge.
                RenderTexture finalTarget = windowTarget;
                if (rawPasses)
                {
                    masked = GetBlurTarget(
                        layout.TargetWidth, layout.TargetHeight, RenderTextureReadWrite.Linear);
                    finalTarget = masked;
                }

                Graphics.Blit(
                    ping,
                    finalTarget,
                    new Vector2(layout.TargetWidth * invCropWidth, layout.TargetHeight * invCropHeight),
                    new Vector2(layout.LocalX * invCropWidth, layout.LocalY * invCropHeight));

                UpdateMask(layout);
                GlassGpu.WriteAlphaMask(finalTarget, maskQuads, CaptureOpacity * requestedOpacity);

                if (rawPasses)
                    GlassGpu.CopyRaw(masked, windowTarget);
            }
            finally
            {
                GL.sRGBWrite = previousSrgbWrite;
                ReleaseTemporary(encoded);
                ReleaseTemporary(ping);
                ReleaseTemporary(pong);
                ReleaseTemporary(masked);
            }
        }

        private static void ReleaseTemporary(RenderTexture target)
        {
            if (target != null)
                RenderTexture.ReleaseTemporary(target);
        }

        private static RenderTexture GetBlurTarget(int width, int height, RenderTextureReadWrite mode)
        {
            RenderTexture target = RenderTexture.GetTemporary(
                width,
                height,
                0,
                RenderTextureFormat.ARGB32,
                mode);
            target.filterMode = FilterMode.Bilinear;
            target.wrapMode = TextureWrapMode.Clamp;
            return target;
        }

        private void EnsureWindowTarget(int width, int height)
        {
            if (windowTarget != null && windowTarget.width == width && windowTarget.height == height)
                return;

            DestroyObject(ref windowTarget);
            windowTarget = new RenderTexture(
                width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = "Insightware_LiquidGlass_Window",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                useMipMap = false,
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        // ------------------------------------------------------------
        // Rounded mask
        // Depends only on the window size, never on its position, so it is
        // rebuilt when the surface is resized instead of on every capture.
        // ------------------------------------------------------------

        internal struct MaskQuad
        {
            public float XMin;
            public float YMin;
            public float XMax;
            public float YMax;
            public float Coverage;
        }

        private readonly List<MaskQuad> maskQuads = new List<MaskQuad>(64);
        private float[] maskRow;
        private float[] maskPreviousRow;
        private int maskWidth;
        private int maskHeight;
        private float maskScaleX;
        private float maskScaleY;
        private float maskRectWidth;
        private float maskRectHeight;
        private float maskRadius;

        private void UpdateMask(CaptureLayout layout)
        {
            if (maskQuads.Count > 0 &&
                maskWidth == layout.TargetWidth && maskHeight == layout.TargetHeight &&
                maskScaleX == layout.ScaleX && maskScaleY == layout.ScaleY &&
                maskRectWidth == windowRect.width && maskRectHeight == windowRect.height &&
                maskRadius == configuredRadius)
                return;

            maskWidth = layout.TargetWidth;
            maskHeight = layout.TargetHeight;
            maskScaleX = layout.ScaleX;
            maskScaleY = layout.ScaleY;
            maskRectWidth = windowRect.width;
            maskRectHeight = windowRect.height;
            maskRadius = configuredRadius;

            maskQuads.Clear();
            if (maskRow == null || maskRow.Length < maskWidth)
            {
                maskRow = new float[maskWidth];
                maskPreviousRow = new float[maskWidth];
            }

            Rect local = new Rect(0f, 0f, maskRectWidth, maskRectHeight);
            float stepX = 1f / Mathf.Max(0.001f, maskScaleX);
            float stepY = 1f / Mathf.Max(0.001f, maskScaleY);
            int groupStart = 0;

            // Rows with the same coverage are merged, so the straight part of the
            // window is a single band and only the corner rows are emitted one by one.
            for (int y = 0; y < maskHeight; y++)
            {
                float guiY = maskRectHeight - (y + 0.5f) * stepY;
                for (int x = 0; x < maskWidth; x++)
                    maskRow[x] = RoundedRectCoverage((x + 0.5f) * stepX, guiY, local, maskRadius);

                if (y > 0 && !SameRow(maskRow, maskPreviousRow, maskWidth))
                {
                    AddMaskRows(maskPreviousRow, groupStart, y);
                    groupStart = y;
                }

                float[] swap = maskPreviousRow;
                maskPreviousRow = maskRow;
                maskRow = swap;
            }

            AddMaskRows(maskPreviousRow, groupStart, maskHeight);
        }

        private static bool SameRow(float[] a, float[] b, int length)
        {
            for (int i = 0; i < length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }

            return true;
        }

        private void AddMaskRows(float[] row, int yMin, int yMax)
        {
            int start = 0;
            for (int x = 1; x <= maskWidth; x++)
            {
                if (x < maskWidth && row[x] == row[start])
                    continue;

                maskQuads.Add(new MaskQuad
                {
                    XMin = start,
                    YMin = yMin,
                    XMax = x,
                    YMax = yMax,
                    Coverage = row[start]
                });
                start = x;
            }
        }

        private static float RoundedRectCoverage(float x, float y, Rect rect, float radius)
        {
            if (rect.width <= 0f || rect.height <= 0f)
                return 0f;

            float r = Mathf.Min(radius, Mathf.Min(rect.width * 0.5f, rect.height * 0.5f));
            float cx = Mathf.Clamp(x, rect.xMin + r, rect.xMax - r);
            float cy = Mathf.Clamp(y, rect.yMin + r, rect.yMax - r);
            float dx = x - cx;
            float dy = y - cy;
            float distance = Mathf.Sqrt(dx * dx + dy * dy) - r;
            // Keep the edge ramp subpixel when the texture is enlarged to window size.
            return Mathf.Clamp01(0.5f - distance * 0.5f);
        }

        // ------------------------------------------------------------
        // CPU fallback  (synchronous readback; same picture, much slower)
        // ------------------------------------------------------------

        private void CaptureOnCpu(RenderTexture source, CaptureLayout layout)
        {
            EnsureCpuResources(
                layout.CropWidth, layout.CropHeight, layout.TargetWidth, layout.TargetHeight);

            RenderTexture previous = RenderTexture.active;
            RenderTexture lowResolution = null;
            try
            {
                lowResolution = GetBlurTarget(
                    layout.ReducedWidth, layout.ReducedHeight, RenderTextureReadWrite.Default);
                Graphics.Blit(source, lowResolution);
                RenderTexture.active = lowResolution;

                // ReadPixels already fills the CPU copy: no Apply (upload) is needed.
                captureTexture.ReadPixels(
                    new Rect(layout.CropX, layout.CropY, layout.CropWidth, layout.CropHeight), 0, 0, false);
                capturePixels = captureTexture.GetPixels32();

                BlurRows(capturePixels, workPixels, layout.CropWidth, layout.CropHeight);
                BlurColumns(workPixels, capturePixels, layout.CropWidth, layout.CropHeight);
                CopyWindowAndApplyRoundedMask(layout);

                windowTexture.SetPixels32(windowPixels);
                windowTexture.Apply(false, false);
            }
            finally
            {
                RenderTexture.active = previous;
                if (lowResolution != null)
                    RenderTexture.ReleaseTemporary(lowResolution);
            }
        }

        private void EnsureCpuResources(int captureW, int captureH, int windowW, int windowH)
        {
            if (captureTexture != null && windowTexture != null &&
                captureWidth == captureW && captureHeight == captureH &&
                windowWidth == windowW && windowHeight == windowH)
                return;

            ReleaseResources();
            captureWidth = captureW;
            captureHeight = captureH;
            windowWidth = windowW;
            windowHeight = windowH;

            captureTexture = new Texture2D(captureW, captureH, TextureFormat.RGBA32, false, false)
            {
                name = "Insightware_LiquidGlass_Capture",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            windowTexture = new Texture2D(windowW, windowH, TextureFormat.RGBA32, false, false)
            {
                name = "Insightware_LiquidGlass_Window",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            capturePixels = new Color32[captureW * captureH];
            workPixels = new Color32[captureW * captureH];
            windowPixels = new Color32[windowW * windowH];
        }

        private void CopyWindowAndApplyRoundedMask(CaptureLayout layout)
        {
            float opacity = CaptureOpacity * requestedOpacity;
            UpdateMask(layout);

            for (int i = 0; i < maskQuads.Count; i++)
            {
                MaskQuad quad = maskQuads[i];
                byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(opacity * quad.Coverage) * 255f);
                int xMin = (int)quad.XMin;
                int xMax = (int)quad.XMax;

                for (int y = (int)quad.YMin; y < (int)quad.YMax; y++)
                {
                    int sourceRow = Mathf.Clamp(layout.LocalY + y, 0, layout.CropHeight - 1) * layout.CropWidth;
                    int targetRow = y * layout.TargetWidth;
                    for (int x = xMin; x < xMax; x++)
                    {
                        Color32 color = capturePixels[
                            sourceRow + Mathf.Clamp(layout.LocalX + x, 0, layout.CropWidth - 1)];
                        color.a = alpha;
                        windowPixels[targetRow + x] = color;
                    }
                }
            }
        }

        // 1-4-6-4-1 / 16 in integer arithmetic (same result as the former float weights).
        private static Color32 Kernel(Color32 a, Color32 b, Color32 c, Color32 d, Color32 e)
        {
            return new Color32(
                (byte)((a.r + e.r + ((b.r + d.r) << 2) + c.r * 6) >> 4),
                (byte)((a.g + e.g + ((b.g + d.g) << 2) + c.g * 6) >> 4),
                (byte)((a.b + e.b + ((b.b + d.b) << 2) + c.b * 6) >> 4),
                255);
        }

        private static void BlurRows(Color32[] source, Color32[] destination, int width, int height)
        {
            int last = width - 1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                Color32 a = source[row];
                Color32 b = a;
                Color32 c = a;
                Color32 d = source[row + Mathf.Min(last, 1)];
                for (int x = 0; x < width; x++)
                {
                    Color32 e = source[row + (x + 2 < last ? x + 2 : last)];
                    destination[row + x] = Kernel(a, b, c, d, e);
                    a = b;
                    b = c;
                    c = d;
                    d = e;
                }
            }
        }

        private static void BlurColumns(Color32[] source, Color32[] destination, int width, int height)
        {
            int last = height - 1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                int row0 = Mathf.Max(0, y - 2) * width;
                int row1 = Mathf.Max(0, y - 1) * width;
                int row3 = Mathf.Min(last, y + 1) * width;
                int row4 = Mathf.Min(last, y + 2) * width;
                for (int x = 0; x < width; x++)
                {
                    destination[row + x] = Kernel(
                        source[row0 + x], source[row1 + x], source[row + x], source[row3 + x], source[row4 + x]);
                }
            }
        }

        // ============================================================
        // LIFETIME
        // ============================================================

        private void OnEnable()
        {
            hook = LiquidGlassCameraHook.Attach(gameObject, this);
        }

        private void OnDisable()
        {
            if (hook != null)
                hook.Detach(this);
            hook = null;
            ReleaseResources();
        }

        private void OnDestroy()
        {
            ReleaseResources();
        }

        private void ReleaseResources()
        {
            DestroyObject(ref windowTarget);
            DestroyObject(ref captureTexture);
            DestroyObject(ref windowTexture);
            capturePixels = null;
            workPixels = null;
            windowPixels = null;
            captureWidth = captureHeight = 0;
            windowWidth = windowHeight = 0;
        }

        private static void DestroyObject<T>(ref T resource) where T : UnityEngine.Object
        {
            if (resource == null)
                return;

            RenderTexture target = resource as RenderTexture;
            if (target != null)
                target.Release();

            if (Application.isPlaying)
                Destroy(resource);
            else
                DestroyImmediate(resource);
            resource = null;
        }
    }

    /// <summary>
    /// The only OnRenderImage callback of the glass system. All surfaces of a camera
    /// share it, so the mandatory full-screen pass-through copy happens once per frame
    /// instead of once per surface.
    /// </summary>
    internal sealed class LiquidGlassCameraHook : MonoBehaviour
    {
        private readonly List<LiquidGlassBlur> surfaces = new List<LiquidGlassBlur>(3);
        private bool retired;

        internal static LiquidGlassCameraHook Attach(GameObject cameraObject, LiquidGlassBlur surface)
        {
            LiquidGlassCameraHook hook = null;
            LiquidGlassCameraHook[] existing = cameraObject.GetComponents<LiquidGlassCameraHook>();
            for (int i = 0; i < existing.Length; i++)
            {
                // A retired hook is only waiting for the end-of-frame Destroy.
                if (existing[i] != null && !existing[i].retired)
                {
                    hook = existing[i];
                    break;
                }
            }

            if (hook == null)
                hook = cameraObject.AddComponent<LiquidGlassCameraHook>();

            if (!hook.surfaces.Contains(surface))
                hook.surfaces.Add(surface);
            return hook;
        }

        internal void Detach(LiquidGlassBlur surface)
        {
            surfaces.Remove(surface);
            if (surfaces.Count > 0 || retired)
                return;

            // No visible surface: the game camera pays nothing.
            retired = true;
            enabled = false;
            if (Application.isPlaying)
                Destroy(this);
            else
                DestroyImmediate(this);
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (source == null)
                return;

            // Preserve the camera output. The processed copies are used only as
            // backdrop textures drawn beneath the IMGUI window contents.
            Graphics.Blit(source, destination);
            if (destination == null)
                return;

            for (int i = 0; i < surfaces.Count; i++)
            {
                if (surfaces[i] != null)
                    surfaces[i].OnCameraImage(source);
            }

            // Unity expects the destination to stay the active target.
            RenderTexture.active = destination;
        }
    }

    /// <summary>Alpha-mask drawing with the built-in Hidden/Internal-Colored shader.</summary>
    internal static class GlassGpu
    {
        private static bool probed;
        private static Material addMaterial;
        private static Material multiplyMaterial;

        internal static bool Available
        {
            get
            {
                if (!probed)
                {
                    probed = true;
                    Shader shader = Shader.Find("Hidden/Internal-Colored");
                    if (shader != null && shader.isSupported)
                    {
                        // result = source + target   (forces alpha to 1, keeps the colour)
                        addMaterial = CreateMaterial(shader, BlendMode.One, BlendMode.One);
                        // result = source * target   (writes the mask, keeps the colour)
                        multiplyMaterial = CreateMaterial(shader, BlendMode.Zero, BlendMode.SrcColor);
                    }
                }

                return addMaterial != null && multiplyMaterial != null;
            }
        }

        private static bool rawProbed;
        private static bool rawSupported;

        /// <summary>
        /// True when the blur passes need colour-conversion-free copies (linear-space
        /// project) and the device really makes them. Checked once with a 4x4 texture;
        /// without support the blur runs in linear light, which only makes small bright
        /// spots behind the glass slightly stronger.
        /// </summary>
        internal static bool UseRawPasses
        {
            get
            {
                if (!rawProbed)
                {
                    rawProbed = true;
                    try
                    {
                        rawSupported = QualitySettings.activeColorSpace == ColorSpace.Linear &&
                                       SystemInfo.copyTextureSupport != CopyTextureSupport.None &&
                                       ProbeRawCopy();
                    }
                    catch (System.Exception)
                    {
                        rawSupported = false;
                    }
                }

                return rawSupported;
            }
        }

        /// <summary>Copies the stored bytes between two targets of the same size.</summary>
        internal static void CopyRaw(RenderTexture source, RenderTexture target)
        {
            if (!target.IsCreated())
                target.Create();
            Graphics.CopyTexture(source, target);
        }

        private static bool ProbeRawCopy()
        {
            const int size = 4;
            RenderTexture previous = RenderTexture.active;
            bool previousSrgbWrite = GL.sRGBWrite;
            RenderTexture encoded = RenderTexture.GetTemporary(
                size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture raw = RenderTexture.GetTemporary(
                size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try
            {
                RenderTexture.active = raw;
                GL.Clear(false, true, Color.clear);
                RenderTexture.active = encoded;
                GL.sRGBWrite = true;
                GL.Clear(false, true, new Color(0.5f, 0.5f, 0.5f, 1f));
                CopyRaw(encoded, raw);

                // A mid grey shows any conversion: both targets must hold the same byte.
                int expected = ReadFirstByte(encoded, false);
                int actual = ReadFirstByte(raw, true);
                return expected > 16 && expected < 239 && Mathf.Abs(expected - actual) <= 1;
            }
            finally
            {
                GL.sRGBWrite = previousSrgbWrite;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(encoded);
                RenderTexture.ReleaseTemporary(raw);
            }
        }

        private static int ReadFirstByte(RenderTexture source, bool linear)
        {
            Texture2D pixels = new Texture2D(1, 1, TextureFormat.RGBA32, false, linear)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            RenderTexture.active = source;
            pixels.ReadPixels(new Rect(0f, 0f, 1f, 1f), 0, 0, false);
            int value = pixels.GetPixels32()[0].r;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(pixels);
            else
                UnityEngine.Object.DestroyImmediate(pixels);
            return value;
        }

        /// <summary>Destroys the shared materials; they are re-created on demand.</summary>
        internal static void Release()
        {
            DestroyMaterial(ref addMaterial);
            DestroyMaterial(ref multiplyMaterial);
            probed = false;
        }

        private static void DestroyMaterial(ref Material material)
        {
            if (material != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(material);
                else
                    UnityEngine.Object.DestroyImmediate(material);
            }

            material = null;
        }

        private static Material CreateMaterial(Shader shader, BlendMode source, BlendMode destination)
        {
            Material material = new Material(shader)
            {
                name = "Insightware_LiquidGlass_Mask",
                hideFlags = HideFlags.HideAndDontSave
            };
            material.SetInt("_SrcBlend", (int)source);
            material.SetInt("_DstBlend", (int)destination);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)CompareFunction.Always);
            return material;
        }

        internal static void WriteAlphaMask(
            RenderTexture target, List<LiquidGlassBlur.MaskQuad> quads, float opacity)
        {
            RenderTexture.active = target;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, target.width, 0f, target.height);

            // The camera's own alpha is meaningless here; start from an opaque image.
            addMaterial.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(new Color(0f, 0f, 0f, 1f));
            Quad(0f, 0f, target.width, target.height);
            GL.End();

            multiplyMaterial.SetPass(0);
            GL.Begin(GL.QUADS);
            for (int i = 0; i < quads.Count; i++)
            {
                LiquidGlassBlur.MaskQuad quad = quads[i];
                GL.Color(new Color(1f, 1f, 1f, Mathf.Clamp01(opacity * quad.Coverage)));
                Quad(quad.XMin, quad.YMin, quad.XMax, quad.YMax);
            }
            GL.End();

            GL.PopMatrix();
        }

        private static void Quad(float xMin, float yMin, float xMax, float yMax)
        {
            GL.Vertex3(xMin, yMin, 0f);
            GL.Vertex3(xMin, yMax, 0f);
            GL.Vertex3(xMax, yMax, 0f);
            GL.Vertex3(xMax, yMin, 0f);
        }
    }
}
