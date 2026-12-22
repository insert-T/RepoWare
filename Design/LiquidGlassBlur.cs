using UnityEngine;

namespace RepoInsighware.Design
{
    /// <summary>
    /// Low-resolution backdrop capture for one liquid-glass menu surface.
    /// The camera image is cropped to the menu, blurred offscreen, and then
    /// drawn as the very first thing inside MainWindow. This guarantees the
    /// blur stays underneath all labels and controls and avoids a full-screen
    /// alpha-mask overlay.
    /// </summary>
    public sealed class LiquidGlassBlur : MonoBehaviour
    {
        private const int Downsample = 4;
        // Refresh at ~30 fps on a 60 fps game. Two separable blur passes keep
        // the live backdrop current without the larger hitch from full-rate CPU readback.
        private const int CaptureIntervalFrames = 2;
        private const int BlurPadding = 8;
        private const float WindowCornerRadius = 11f;
        private const float CaptureOpacity = 0.92f;

        private Texture2D captureTexture;
        private Texture2D windowTexture;
        private Color32[] capturePixels;
        private Color32[] workPixels;
        private Color32[] windowPixels;
        private Rect windowRect;
        private float requestedOpacity;
        private bool requested;
        private int captureWidth;
        private int captureHeight;
        private int windowWidth;
        private int windowHeight;
        private int lastCaptureFrame = -1000;
        private float lastImageEffectTime = -1000f;
        private bool captureFailureLogged;
        // Corner radius used when masking the captured backdrop to the window.
        // Surfaces with a different pill radius (Island, watermark) override it.
        private float configuredRadius = WindowCornerRadius;

        internal bool HasRecentCapture
        {
            get
            {
                return windowTexture != null &&
                       Time.unscaledTime - lastImageEffectTime < 0.75f &&
                       Time.frameCount - lastCaptureFrame < CaptureIntervalFrames + 3;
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
            if (Event.current == null || Event.current.type != EventType.Repaint ||
                !requested || !HasRecentCapture)
                return;

            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(alpha));
            GUI.DrawTexture(rect, windowTexture, ScaleMode.StretchToFill, true);
            GUI.color = previous;
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (source == null || destination == null)
                return;

            // Preserve the camera output. The processed copy is used only as a
            // backdrop texture drawn beneath the IMGUI window contents.
            Graphics.Blit(source, destination);
            lastImageEffectTime = Time.unscaledTime;

            if (!requested || Time.frameCount - lastCaptureFrame < CaptureIntervalFrames)
                return;

            int reducedWidth = Mathf.Max(1, source.width / Downsample);
            int reducedHeight = Mathf.Max(1, source.height / Downsample);
            float scaleX = reducedWidth / Mathf.Max(1f, Screen.width);
            float scaleY = reducedHeight / Mathf.Max(1f, Screen.height);

            // Convert the GUI-space window bounds to the low-resolution camera
            // texture (which uses a bottom-left origin), with padding so the
            // blur kernel never samples a hard crop edge.
            int winLeft = Mathf.FloorToInt(windowRect.x * scaleX);
            int winBottom = Mathf.FloorToInt((Screen.height - windowRect.yMax) * scaleY);

            // Keep the output texture dimensions fixed while dragging. Using
            // ceil(xMax)-floor(xMin) made its size alternate at subpixel/low-res
            // boundaries, reallocating textures and visibly flashing the top/right rim.
            int targetWidth = Mathf.Max(1, Mathf.CeilToInt(windowRect.width * scaleX));
            int targetHeight = Mathf.Max(1, Mathf.CeilToInt(windowRect.height * scaleY));

            // Keep a fixed-size padded source crop too. Near a screen edge the crop
            // slides inward instead of shrinking, so the blur kernel and texture UVs
            // remain stable as the window is moved along that edge.
            int cropWidth = Mathf.Max(1, Mathf.Min(reducedWidth, targetWidth + BlurPadding * 2));
            int cropHeight = Mathf.Max(1, Mathf.Min(reducedHeight, targetHeight + BlurPadding * 2));
            int cropX = Mathf.Clamp(winLeft - BlurPadding, 0, Mathf.Max(0, reducedWidth - cropWidth));
            int cropY = Mathf.Clamp(winBottom - BlurPadding, 0, Mathf.Max(0, reducedHeight - cropHeight));

            EnsureResources(cropWidth, cropHeight, targetWidth, targetHeight);

            RenderTexture previous = RenderTexture.active;
            RenderTexture lowResolution = null;
            try
            {
                lowResolution = RenderTexture.GetTemporary(
                    reducedWidth,
                    reducedHeight,
                    0,
                    RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.Default);
                lowResolution.filterMode = FilterMode.Bilinear;
                Graphics.Blit(source, lowResolution);
                RenderTexture.active = lowResolution;

                captureTexture.ReadPixels(
                    new Rect(cropX, cropY, cropWidth, cropHeight), 0, 0, false);
                captureTexture.Apply(false, false);
                capturePixels = captureTexture.GetPixels32();

                // One horizontal and one vertical pass provide a soft, live blur
                // at quarter resolution. Avoiding a second pair cuts CPU work in
                // half so updating during a drag stays responsive. Padding is
                // cropped away after filtering to avoid edge halos.
                BlurPass(capturePixels, workPixels, cropWidth, cropHeight, true);
                BlurPass(workPixels, capturePixels, cropWidth, cropHeight, false);

                CopyWindowAndApplyRoundedMask(
                    capturePixels,
                    cropWidth,
                    cropHeight,
                    cropX,
                    cropY,
                    winLeft,
                    winBottom,
                    targetWidth,
                    targetHeight,
                    scaleX,
                    scaleY);

                windowTexture.SetPixels32(windowPixels);
                windowTexture.Apply(false, false);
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
            finally
            {
                RenderTexture.active = previous;
                if (lowResolution != null)
                    RenderTexture.ReleaseTemporary(lowResolution);
            }
        }

        private void EnsureResources(int captureW, int captureH, int windowW, int windowH)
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

        private void CopyWindowAndApplyRoundedMask(
            Color32[] source,
            int sourceWidth,
            int sourceHeight,
            int cropX,
            int cropY,
            int winLeft,
            int winBottom,
            int targetWidth,
            int targetHeight,
            float scaleX,
            float scaleY)
        {
            int localX = winLeft - cropX;
            int localY = winBottom - cropY;
            float opacity = CaptureOpacity * requestedOpacity;

            for (int y = 0; y < targetHeight; y++)
            {
                int sourceY = Mathf.Clamp(localY + y, 0, sourceHeight - 1);
                float guiY = windowRect.yMax - (y + 0.5f) / Mathf.Max(0.001f, scaleY);
                for (int x = 0; x < targetWidth; x++)
                {
                    int sourceX = Mathf.Clamp(localX + x, 0, sourceWidth - 1);
                    Color32 color = source[sourceY * sourceWidth + sourceX];

                    float guiX = windowRect.x + (x + 0.5f) / Mathf.Max(0.001f, scaleX);
                    float coverage = RoundedRectCoverage(
                        guiX, guiY, windowRect, configuredRadius);
                    color.a = (byte)Mathf.RoundToInt(Mathf.Clamp01(opacity * coverage) * 255f);
                    windowPixels[y * targetWidth + x] = color;
                }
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

        private static void BlurPass(Color32[] source, Color32[] destination, int width, int height, bool horizontal)
        {
            const float w0 = 0.0625f;
            const float w1 = 0.25f;
            const float w2 = 0.375f;
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i0, i1, i2, i3, i4;
                    if (horizontal)
                    {
                        i0 = row + Mathf.Max(0, x - 2);
                        i1 = row + Mathf.Max(0, x - 1);
                        i2 = row + x;
                        i3 = row + Mathf.Min(width - 1, x + 1);
                        i4 = row + Mathf.Min(width - 1, x + 2);
                    }
                    else
                    {
                        int y0 = Mathf.Max(0, y - 2) * width;
                        int y1 = Mathf.Max(0, y - 1) * width;
                        int y3 = Mathf.Min(height - 1, y + 1) * width;
                        int y4 = Mathf.Min(height - 1, y + 2) * width;
                        i0 = y0 + x;
                        i1 = y1 + x;
                        i2 = row + x;
                        i3 = y3 + x;
                        i4 = y4 + x;
                    }

                    Color32 a = source[i0];
                    Color32 b = source[i1];
                    Color32 c = source[i2];
                    Color32 d = source[i3];
                    Color32 e = source[i4];
                    destination[row + x] = new Color32(
                        (byte)(a.r * w0 + b.r * w1 + c.r * w2 + d.r * w1 + e.r * w0),
                        (byte)(a.g * w0 + b.g * w1 + c.g * w2 + d.g * w1 + e.g * w0),
                        (byte)(a.b * w0 + b.b * w1 + c.b * w2 + d.b * w1 + e.b * w0),
                        255);
                }
            }
        }

        private void OnDisable()
        {
            ReleaseResources();
        }

        private void OnDestroy()
        {
            ReleaseResources();
        }

        private void ReleaseResources()
        {
            DestroyTexture(ref captureTexture);
            DestroyTexture(ref windowTexture);
            capturePixels = null;
            workPixels = null;
            windowPixels = null;
            captureWidth = captureHeight = 0;
            windowWidth = windowHeight = 0;
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture == null)
                return;
            if (Application.isPlaying)
                Destroy(texture);
            else
                DestroyImmediate(texture);
            texture = null;
        }
    }
}
