// MapLimit.cs  —  partial class extension for MainController
//
// How much of the map is drawn.
//
// Unity draws everything between the camera and its far clip plane, walls do not stop it. Chams
// need a far clip of hundreds of metres, and that used to pull the whole level into every frame.
//
//   Inside the map   Walls, floor and decor end at the map distance: the game's own range, or
//                    EnhancedVisionDistance with Enhanced Vision on. Fog closes that edge.
//                    Players and monsters keep the full far clip, Chams keep their full range.
//   Outside the map  (noclip or free camera only) Everything is drawn: no limit, no fog, no
//                    shadows, and a far clip that reaches the far end of the level.
//
// "Outside" is decided by the position the picture is rendered from, against the level's room
// volumes, which are collected once per level.

using System.Collections.Generic;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // RENDERED CAMERA POSE
        // ============================================================

        // Third person and free camera move the camera only while it renders, i.e. after
        // LateUpdate. Chams are recorded in LateUpdate and need the final position too.
        private Vector3 renderCameraPosition;
        private Quaternion renderCameraRotation = Quaternion.identity;

        private void RefreshRenderPose()
        {
            Camera camera = GetEspCamera();
            if (camera == null)
                return;

            Transform t = camera.transform;
            if (cameraOffsetApplied || !cameraHooked ||
                !TryGetCameraOffsetPose(t, out renderCameraPosition, out renderCameraRotation))
            {
                renderCameraPosition = t.position;
                renderCameraRotation = t.rotation;
            }
        }

        // ============================================================
        // INSIDE / OUTSIDE
        // ============================================================

        private const float MapViewCheckInterval = 0.1f;
        private const float MapViewSwitchDelay = 0.3f;
        private const float RoomMarginSide = 0.75f;
        private const float RoomMarginHeight = 2f;      // volumes often end below the ceiling
        private const float MapViewExtraRange = 20f;

        private struct RoomBox
        {
            public Matrix4x4 ToLocal;
            public Vector3 Center;
            public Vector3 Half;                        // local half size, margins included
        }

        private readonly List<RoomBox> roomBoxes = new List<RoomBox>(64);
        private Bounds roomBounds;
        private int roomBoxesEpoch = -1;

        private bool mapViewOutside;
        private float mapViewNextCheck;
        private float mapViewChangeSince = -1f;

        private void UpdateMapView()
        {
            bool leavesMap = noclipEnabled || freeCameraEnabled;
            if (!leavesMap && !mapViewOutside)
                return;

            float now = Time.unscaledTime;
            if (now < mapViewNextCheck)
                return;
            mapViewNextCheck = now + MapViewCheckInterval;

            bool outside = IsOutsideMap(renderCameraPosition);
            if (outside == mapViewOutside)
            {
                mapViewChangeSince = -1f;
                return;
            }

            // A short pause hides gaps between rooms and thin outer walls.
            if (mapViewChangeSince < 0f)
                mapViewChangeSince = now;
            if (now - mapViewChangeSince >= MapViewSwitchDelay)
            {
                mapViewOutside = outside;
                mapViewChangeSince = -1f;
            }
        }

        private void ResetMapView()
        {
            mapViewOutside = false;
            mapViewChangeSince = -1f;
            mapViewNextCheck = 0f;
        }

        private bool IsOutsideMap(Vector3 position)
        {
            LevelGenerator generator = LevelGenerator.Instance;
            if (generator == null || !generator.Generated)
                return false;

            if (roomBoxesEpoch != sceneEpoch)
                CollectRoomBoxes();

            // Menus and levels without rooms have no "outside".
            if (roomBoxes.Count == 0)
                return false;

            for (int i = 0; i < roomBoxes.Count; i++)
            {
                RoomBox box = roomBoxes[i];
                Vector3 local = box.ToLocal.MultiplyPoint3x4(position) - box.Center;
                if (Mathf.Abs(local.x) <= box.Half.x &&
                    Mathf.Abs(local.y) <= box.Half.y &&
                    Mathf.Abs(local.z) <= box.Half.z)
                    return false;
            }

            return true;
        }

        private void CollectRoomBoxes()
        {
            roomBoxesEpoch = sceneEpoch;
            roomBoxes.Clear();

            int roomLayer = LayerMask.NameToLayer("RoomVolume");
            RoomVolume[] rooms = UnityEngine.Object.FindObjectsOfType<RoomVolume>();
            for (int i = 0; i < rooms.Length; i++)
            {
                BoxCollider[] colliders = rooms[i].GetComponentsInChildren<BoxCollider>();
                for (int c = 0; c < colliders.Length; c++)
                {
                    BoxCollider collider = colliders[c];
                    if (roomLayer >= 0 && collider.gameObject.layer != roomLayer)
                        continue;

                    Transform t = collider.transform;
                    RoomBox box;
                    box.ToLocal = t.worldToLocalMatrix;
                    box.Center = collider.center;
                    box.Half = new Vector3(
                        RoomHalf(t, Vector3.right, collider.size.x),
                        RoomHalf(t, Vector3.up, collider.size.y),
                        RoomHalf(t, Vector3.forward, collider.size.z));

                    if (roomBoxes.Count == 0)
                        roomBounds = collider.bounds;
                    else
                        roomBounds.Encapsulate(collider.bounds);
                    roomBoxes.Add(box);
                }
            }
        }

        // Half size along one local axis plus the margin, converted from metres to that axis.
        private static float RoomHalf(Transform t, Vector3 axis, float size)
        {
            Vector3 world = t.TransformVector(axis);
            float length = Mathf.Max(world.magnitude, 0.0001f);
            float upright = Mathf.Abs(world.y) / length;
            return Mathf.Abs(size) * 0.5f + Mathf.Lerp(RoomMarginSide, RoomMarginHeight, upright) / length;
        }

        // Far enough to see the level from one end to the other.
        private float GetOutsideRange()
        {
            float range = (roomBounds.center - renderCameraPosition).magnitude + roomBounds.extents.magnitude;
            return Mathf.Clamp(range + MapViewExtraRange, 100f, 3000f);
        }

        // ============================================================
        // DISTANCE LIMIT
        // ============================================================

        private const int LayerCount = 32;

        private readonly float[] mapLayerDistances = new float[LayerCount];
        private Camera mapLimitCamera;
        private float[] mapLimitOriginal;
        private float mapLimitDistance;                 // 0 = the whole far clip range is drawn
        private static int mapFreeLayers = -1;          // bit mask of layers that are never limited

        // Players and monsters are always rendered: Unity stops updating the pose of a skinned
        // mesh that no camera sees, and Chams would then draw a frozen body.
        private static int GetMapFreeLayers()
        {
            if (mapFreeLayers >= 0)
                return mapFreeLayers;

            mapFreeLayers = 0;
            for (int i = 0; i < LayerCount - 1; i++)
            {
                string name = LayerMask.LayerToName(i);
                if (!string.IsNullOrEmpty(name) && (name.Contains("Player") || name.Contains("Enemy")))
                    mapFreeLayers |= 1 << i;
            }
            return mapFreeLayers;
        }

        // Limits every other layer to the given distance; 0 removes the limit.
        private void ApplyMapLimit(Camera camera, float distance)
        {
            if (distance <= 0f)
            {
                ReleaseMapLimit();
                return;
            }

            if (mapLimitCamera != camera)
            {
                ReleaseMapLimit();
                mapLimitCamera = camera;
                mapLimitOriginal = camera.layerCullDistances;
            }
            else if (Mathf.Abs(mapLimitDistance - distance) < 0.05f)
            {
                return;
            }

            int free = GetMapFreeLayers();
            for (int i = 0; i < LayerCount; i++)
                mapLayerDistances[i] = (free & (1 << i)) != 0 ? 0f : distance;

            camera.layerCullDistances = mapLayerDistances;
            mapLimitDistance = distance;
        }

        private void ReleaseMapLimit()
        {
            if (mapLimitCamera != null && mapLimitOriginal != null)
            {
                try { mapLimitCamera.layerCullDistances = mapLimitOriginal; }
                catch { }
            }

            mapLimitCamera = null;
            mapLimitOriginal = null;
            mapLimitDistance = 0f;
        }

        // ============================================================
        // CHAMS BEYOND THE LIMIT
        // ============================================================

        // True when a group reaches past the point where the walls end. There is no depth to
        // test "behind a wall" against, so Chams use a material without a depth test there.
        private bool IsBeyondMapLimit(Vector3 center, float radius)
        {
            if (mapLimitDistance <= 0f)
                return false;

            float reach = radius >= ChamsNoCullRadius ? 3f : Mathf.Min(radius, 6f);
            return Vector3.Dot(center - camBasisPos, camBasisFwd) + reach > mapLimitDistance;
        }

        // Objects on a limited layer (a modded monster on "Default", for example) are not seen by
        // the camera any more, and Unity stops animating what no camera sees. While Chams draw
        // such an object it is told to keep moving; the original settings are given back later.
        private sealed class ChamsAnimatorState
        {
            public Animator Animator;
            public AnimatorCullingMode Mode;
            public int Frame;
        }

        private sealed class ChamsRendererState
        {
            public SkinnedMeshRenderer Skin;
            public bool UpdateOffscreen;
            public ChamsAnimatorState Animator;
            public int Frame;
        }

        private const int ChamsAnimatedReleaseFrames = 60;

        private readonly Dictionary<int, ChamsRendererState> chamsAnimated = new Dictionary<int, ChamsRendererState>();
        private readonly Dictionary<int, ChamsAnimatorState> chamsAnimators = new Dictionary<int, ChamsAnimatorState>();
        private readonly List<int> chamsAnimatedStale = new List<int>();

        private void KeepChamsAnimated(Renderer renderer)
        {
            int frame = Time.frameCount;
            int id = renderer.GetInstanceID();
            ChamsRendererState state;
            if (!chamsAnimated.TryGetValue(id, out state))
            {
                state = new ChamsRendererState();
                chamsAnimated[id] = state;

                // Layers without a limit are rendered anyway and need no help.
                if ((GetMapFreeLayers() & (1 << renderer.gameObject.layer)) == 0)
                {
                    state.Skin = renderer as SkinnedMeshRenderer;
                    if (state.Skin != null)
                    {
                        state.UpdateOffscreen = state.Skin.updateWhenOffscreen;
                        state.Skin.updateWhenOffscreen = true;
                    }

                    Animator animator = renderer.GetComponentInParent<Animator>();
                    if (animator != null && !chamsAnimators.TryGetValue(animator.GetInstanceID(), out state.Animator))
                    {
                        state.Animator = new ChamsAnimatorState { Animator = animator, Mode = animator.cullingMode };
                        chamsAnimators[animator.GetInstanceID()] = state.Animator;
                        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    }
                }
            }

            state.Frame = frame;
            if (state.Animator != null)
                state.Animator.Frame = frame;
        }

        // Gives back everything Chams have not drawn past the limit recently.
        private void ReleaseChamsAnimated(bool all)
        {
            if (chamsAnimated.Count == 0)
                return;

            int oldest = Time.frameCount - ChamsAnimatedReleaseFrames;

            chamsAnimatedStale.Clear();
            foreach (KeyValuePair<int, ChamsRendererState> pair in chamsAnimated)
            {
                if (!all && pair.Value.Frame >= oldest)
                    continue;

                if (pair.Value.Skin != null)
                    pair.Value.Skin.updateWhenOffscreen = pair.Value.UpdateOffscreen;
                chamsAnimatedStale.Add(pair.Key);
            }
            for (int i = 0; i < chamsAnimatedStale.Count; i++)
                chamsAnimated.Remove(chamsAnimatedStale[i]);

            chamsAnimatedStale.Clear();
            foreach (KeyValuePair<int, ChamsAnimatorState> pair in chamsAnimators)
            {
                if (!all && pair.Value.Frame >= oldest)
                    continue;

                if (pair.Value.Animator != null)
                    pair.Value.Animator.cullingMode = pair.Value.Mode;
                chamsAnimatedStale.Add(pair.Key);
            }
            for (int i = 0; i < chamsAnimatedStale.Count; i++)
                chamsAnimators.Remove(chamsAnimatedStale[i]);
            chamsAnimatedStale.Clear();
        }
    }
}
