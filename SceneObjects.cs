// SceneObjects.cs  —  partial class extension for MainController
//
// One place that knows which game objects exist. Every feature that used to walk the whole
// scene on a timer (items, carts, players, dead heads, flashlights, medkits) reads its list
// from here instead.
//
//   * The scene is searched ONCE per level, on first use, and once more when the level
//     generator reports that it has finished.
//   * Everything created later adds itself: a Harmony postfix on the object's own
//     Awake / Start puts it into the list the moment it appears.
//   * Destroyed objects are dropped while the list is read.
//   * If a game update renames one of those methods, only that list falls back to a slow
//     search (SceneFallbackSearchInterval); nothing else changes.
//
// The renderers of one object are also collected once (GetRootRenderers) and collected again
// only when something was added to or removed from that object's hierarchy.

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RepoInsighware
{
    public partial class MainController
    {
        private const string SceneObjectsHarmonyId = "repoinsightware.sceneobjects";
        private const float SceneFallbackSearchInterval = 5f;

        // Changes when a level is loaded and when its generation is finished.
        private static int sceneEpoch;
        private static int sceneLastHandle;
        private static int sceneLastGenerator;
        private static bool sceneLastGenerated;

        private static Harmony sceneHarmony;
        private static bool sceneHooksTried;

        private static readonly SceneSet<PhysGrabObject> sceneGrabObjects = new SceneSet<PhysGrabObject>();
        private static readonly SceneSet<PhysGrabCart> sceneCarts = new SceneSet<PhysGrabCart>();
        private static readonly SceneSet<PlayerAvatar> scenePlayers = new SceneSet<PlayerAvatar>();
        private static readonly SceneSet<PlayerDeathHead> sceneDeathHeads = new SceneSet<PlayerDeathHead>();
        private static readonly SceneSet<FlashlightController> sceneFlashlights = new SceneSet<FlashlightController>();
        private static readonly SceneSet<ItemHealthPack> sceneMedkits = new SceneSet<ItemHealthPack>();

        private sealed class SceneSet<T> where T : Component
        {
            private readonly List<T> items = new List<T>(64);
            private readonly HashSet<T> known = new HashSet<T>();
            private int searchedEpoch = -1;
            private float nextFallbackSearch;

            // True while new objects announce themselves, i.e. no repeated search is needed.
            public bool Hooked;

            public void Add(T item)
            {
                if (item != null && known.Add(item))
                    items.Add(item);
            }

            // The live list. It is reused: read it, do not keep it.
            public List<T> Get()
            {
                if (searchedEpoch != sceneEpoch ||
                    (!Hooked && Time.unscaledTime >= nextFallbackSearch))
                    Search();
                else
                    DropDestroyed();

                return items;
            }

            public void Clear()
            {
                items.Clear();
                known.Clear();
                searchedEpoch = -1;
            }

            private void Search()
            {
                searchedEpoch = sceneEpoch;
                nextFallbackSearch = Time.unscaledTime + SceneFallbackSearchInterval;

                // Inactive objects are included: they may be switched on later without
                // another Awake. Every user of the lists checks activeInHierarchy itself.
                T[] found;
                try { found = UnityEngine.Object.FindObjectsOfType<T>(true); }
                catch { return; }

                items.Clear();
                known.Clear();
                for (int i = 0; i < found.Length; i++)
                    Add(found[i]);
            }

            private void DropDestroyed()
            {
                int write = 0;
                for (int read = 0; read < items.Count; read++)
                {
                    T item = items[read];
                    if (item == null)
                    {
                        known.Remove(item);
                        continue;
                    }
                    items[write++] = item;
                }

                if (write < items.Count)
                    items.RemoveRange(write, items.Count - write);
            }
        }

        // ============================================================
        // LEVEL TRACKING  (called once per frame from Update)
        // ============================================================

        private void SceneObjectsTick()
        {
            if (!sceneHooksTried)
            {
                sceneHooksTried = true;
                InstallSceneHooks();
            }

            LevelGenerator generator = LevelGenerator.Instance;
            int handle = SceneManager.GetActiveScene().handle;
            int generatorId = generator != null ? generator.GetInstanceID() : 0;
            bool generated = generator != null && generator.Generated;

            if (handle == sceneLastHandle && generatorId == sceneLastGenerator && generated == sceneLastGenerated)
                return;

            sceneLastHandle = handle;
            sceneLastGenerator = generatorId;
            sceneLastGenerated = generated;
            sceneEpoch++;

            // Everything below is keyed by objects of the previous level.
            rootRenderers.Clear();
            ClearItemEspCaches();
            ClearEspMotion();
            itemEspScanTimer = 0f;
        }

        private static void InstallSceneHooks()
        {
            try { sceneHarmony = new Harmony(SceneObjectsHarmonyId); }
            catch { return; }

            HookScene(sceneGrabObjects, nameof(SceneGrabObjectPostfix), "Awake", "Start");
            HookScene(sceneCarts, nameof(SceneCartPostfix), "Awake", "Start");
            HookScene(scenePlayers, nameof(ScenePlayerPostfix), "Awake", "Start");
            HookScene(sceneDeathHeads, nameof(SceneDeathHeadPostfix), "Awake", "Start");
            HookScene(sceneFlashlights, nameof(SceneFlashlightPostfix), "Awake", "Start");
            HookScene(sceneMedkits, nameof(SceneMedkitPostfix), "Awake", "Start");
        }

        // Patches the first of the given methods the type really declares.
        private static void HookScene<T>(SceneSet<T> set, string postfix, params string[] methods) where T : Component
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            try
            {
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo original = typeof(T).GetMethod(methods[i], flags, null, Type.EmptyTypes, null);
                    if (original == null)
                        continue;

                    sceneHarmony.Patch(original, postfix: new HarmonyMethod(typeof(MainController), postfix));
                    set.Hooked = true;
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[IW] " + typeof(T).Name + " is searched every " +
                    SceneFallbackSearchInterval + " s: " + ex.Message);
            }
        }

        private static void SceneGrabObjectPostfix(PhysGrabObject __instance) { sceneGrabObjects.Add(__instance); }
        private static void SceneCartPostfix(PhysGrabCart __instance) { sceneCarts.Add(__instance); }
        private static void ScenePlayerPostfix(PlayerAvatar __instance) { scenePlayers.Add(__instance); }
        private static void SceneDeathHeadPostfix(PlayerDeathHead __instance) { sceneDeathHeads.Add(__instance); }
        private static void SceneFlashlightPostfix(FlashlightController __instance) { sceneFlashlights.Add(__instance); }
        private static void SceneMedkitPostfix(ItemHealthPack __instance) { sceneMedkits.Add(__instance); }

        private static void SceneObjectsRelease()
        {
            try
            {
                if (sceneHarmony != null)
                    sceneHarmony.UnpatchSelf();
            }
            catch { }

            sceneHarmony = null;
            sceneHooksTried = false;

            ReleaseSceneSet(sceneGrabObjects);
            ReleaseSceneSet(sceneCarts);
            ReleaseSceneSet(scenePlayers);
            ReleaseSceneSet(sceneDeathHeads);
            ReleaseSceneSet(sceneFlashlights);
            ReleaseSceneSet(sceneMedkits);
        }

        private static void ReleaseSceneSet<T>(SceneSet<T> set) where T : Component
        {
            set.Hooked = false;
            set.Clear();
        }

        // ============================================================
        // RENDERERS OF ONE OBJECT
        // ============================================================

        private const float RootRenderersCheckInterval = 2f;

        private sealed class RootRenderers
        {
            public Transform Root;
            public int HierarchyCount;
            public float NextCheck;
            public Renderer[] Renderers;
            public LODGroup[] LodGroups;
            public float Reach;                         // size of the object, 0 = not measured
        }

        private readonly Dictionary<int, RootRenderers> rootRenderers = new Dictionary<int, RootRenderers>(256);

        // Renderers and LOD groups below a transform, including inactive ones.
        private RootRenderers GetRootRenderers(Transform root)
        {
            int id = root.GetInstanceID();
            float now = Time.unscaledTime;

            RootRenderers entry;
            if (rootRenderers.TryGetValue(id, out entry) && entry.Root != null)
            {
                if (now < entry.NextCheck)
                    return entry;

                entry.NextCheck = now + RootRenderersCheckInterval;
                if (entry.HierarchyCount == root.hierarchyCount && !HasDestroyedRenderer(entry.Renderers))
                    return entry;
            }
            else
            {
                if (rootRenderers.Count > 1024)
                    rootRenderers.Clear();

                // Spread the cheap checks so that they never land in the same frame.
                entry = new RootRenderers { Root = root, NextCheck = now + RootRenderersCheckInterval + (id & 15) * 0.1f };
                rootRenderers[id] = entry;
            }

            entry.HierarchyCount = root.hierarchyCount;
            entry.Renderers = root.GetComponentsInChildren<Renderer>(true);
            entry.LodGroups = root.GetComponentsInChildren<LODGroup>(true);
            entry.Reach = 0f;
            return entry;
        }

        private static bool HasDestroyedRenderer(Renderer[] renderers)
        {
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] == null)
                    return true;
            return false;
        }
    }
}
