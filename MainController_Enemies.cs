using System;
using System.Collections.Generic;
using System.Reflection;
using Insightware.Styles;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

namespace RepoInsighware
{
    // Enemies tab: live map with clickable dots, per-enemy actions, spawn options
    // and crowd control. Every world-changing action is host / solo only.
    // Game members are read through reflection (the reflection helpers of this class),
    // so a renamed or non-public member degrades to "unknown" instead of breaking.
    public partial class MainController
    {
        private sealed class EnemyInfo
        {
            public EnemyParent Parent;
            public Enemy Enemy;
            public Transform Anchor;
            public string Name;
            public string State;
            public string Difficulty;
            public string Target;
            public int Health = -1;
            public int MaxHealth = -1;
            public bool Frozen;
            public bool Stunned;
            public bool Chasing;
        }

        private sealed class PendingEnemySpawn
        {
            public HashSet<EnemyParent> Known;
            public Vector3 Position;
            public int Count;
            public float Deadline;
            public readonly Dictionary<EnemyParent, float> Active = new Dictionary<EnemyParent, float>();
            public readonly HashSet<EnemyParent> Placed = new HashSet<EnemyParent>();
        }

        private static readonly string[] EnemySubTabs = { "Map", "Spawn", "Options" };
        private static readonly string[] EnemySpawnPlaces = { "In front", "Crosshair", "Far away" };
        private static readonly int[] EnemySpawnCounts = { 1, 3, 5 };

        private int enemySubTab;
        private int enemySpawnPlace;
        private int enemySpawnCountIndex;
        private bool enemyFreezeAll;
        private bool enemyStunAll;
        private bool enemyNoRespawn;
        private float enemyCrowdTimer;
        private float enemyKillConfirmUntil;

        private readonly List<EnemyInfo> enemyInfos = new List<EnemyInfo>(32);
        private readonly HashSet<EnemyParent> enemyRespawnBlocked = new HashSet<EnemyParent>();
        private readonly List<PendingEnemySpawn> enemyPendingSpawns = new List<PendingEnemySpawn>();
        private float enemyInfoTimer;
        private int enemyDespawnedCount;

        // ---- map ----
        private const int EnemyMapWidth = 1280;
        // The snapshot covers more than the visible area, so panning only moves the picture.
        private const float EnemyMapMargin = 1.6f;
        private Vector2 enemyMapRenderCenter;
        private float enemyMapRenderHalfHeight;  // visible half height the snapshot was made for
        private float enemyMapRenderAge;
        private bool enemyMapDragging;
        private const float EnemyMapViewHeight = 340f;
        private Camera enemyMapCamera;
        private Light enemyMapLight;
        private RenderTexture enemyMapRender;
        private Texture2D enemyMapPlan;
        private Color32[] enemyMapPixels;
        private bool enemyMapPlanMode;
        private bool enemyMapPlanDirty = true;
        private float enemyMapRenderTimer;
        private float enemyMapNavTimer;
        private float enemyMapAspect = 1.9f;
        private Vector2 enemyMapCenter;          // world x / z
        private float enemyMapHalfHeight = 18f;  // metres from centre to the top edge
        private bool enemyMapFollow = true;
        private Vector3[] enemyMapVertices;
        private int[] enemyMapIndices;
        private readonly List<int> enemyMapEdges = new List<int>();
        private float enemyMapSeenFrame;

        // ---- popup ----
        private const int EnemyPopupId = 4712;
        private EnemyParent enemyPopupTarget;
        private Rect enemyPopupRect = new Rect(0f, 0f, 270f, 262f);

        // ============================================================
        // TICK
        // ============================================================

        private void EnemyControlTick()
        {
            float dt = Time.unscaledDeltaTime;
            bool viewing = showMenu && activeTab == TAB_ENEMIES;

            if (!viewing)
                enemyPopupTarget = null;

            enemyInfoTimer -= dt;
            if (viewing && enemyInfoTimer <= 0f)
            {
                enemyInfoTimer = 0.2f;
                RefreshEnemyInfos();
            }

            if (viewing && enemySubTab == 0 && Time.unscaledTime - enemyMapSeenFrame < 0.5f)
                UpdateEnemyMap(dt);

            ApplyGrabTimeLimit();

            if (!cachedHostOrSolo)
                return;

            UpdatePendingEnemySpawns();

            enemyCrowdTimer -= dt;
            if (enemyCrowdTimer > 0f)
                return;
            enemyCrowdTimer = 0.4f;

            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            enemyRespawnBlocked.RemoveWhere(p => p == null);

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null)
                    continue;

                bool active = parent.EnableObject != null && parent.EnableObject.activeInHierarchy;

                if (enemyNoRespawn && !active && !IsEnemyPendingSpawn(parent))
                {
                    if (WriteEnemyMember(parent, "DespawnedTimer", 999999f))
                        enemyRespawnBlocked.Add(parent);
                }

                if (!active)
                    continue;

                Enemy enemy = GetEnemyFromParent(parent);
                if (enemy == null)
                    continue;

                if (enemyNoHoldTime)
                    KeepEnemyHeld(enemy);
                if (enemyFreezeAll)
                    CallEnemyMethod(enemy, "Freeze", 1f);
                if (enemyStunAll)
                    StunEnemy(enemy, 1.5f);
            }

            if (!enemyNoRespawn && enemyRespawnBlocked.Count > 0)
            {
                // Give blocked monsters a normal respawn delay again.
                foreach (EnemyParent parent in enemyRespawnBlocked)
                {
                    float min = ReadEnemyFloat(parent, "DespawnedTimeMin", 60f);
                    float max = ReadEnemyFloat(parent, "DespawnedTimeMax", 90f);
                    WriteEnemyMember(parent, "DespawnedTimer", UnityEngine.Random.Range(min, max));
                }
                enemyRespawnBlocked.Clear();
            }
        }

        private void RefreshEnemyInfos()
        {
            enemyInfos.Clear();
            enemyDespawnedCount = 0;

            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null)
                    continue;

                Enemy enemy = GetEnemyFromParent(parent);
                bool active = parent.EnableObject != null && parent.EnableObject.activeInHierarchy;
                int hpCurrent = 0;
                int hpMax = 0;
                bool dead = false;
                bool hasHealth = enemy != null &&
                                 TryReadEnemyHealth(enemy, parent, out hpCurrent, out hpMax, out dead);

                if (enemy == null || !active || dead)
                {
                    enemyDespawnedCount++;
                    continue;
                }

                EnemyInfo info = new EnemyInfo { Parent = parent, Enemy = enemy };
                Transform center = ReadMemberObject(enemy, "CenterTransform") as Transform;
                info.Anchor = center != null ? center : enemy.transform;

                string name = ReadMemberObject(parent, "enemyName") as string;
                info.Name = CleanMonsterName(string.IsNullOrEmpty(name) ? parent.name : name);

                object state = ReadMemberObject(enemy, "CurrentState");
                info.State = state != null ? state.ToString() : "Unknown";
                info.Frozen = ReadEnemyFloat(enemy, "FreezeTimer", 0f) > 0f;
                info.Stunned = info.State.IndexOf("Stun", StringComparison.OrdinalIgnoreCase) >= 0;
                info.Chasing = info.State.IndexOf("Chase", StringComparison.OrdinalIgnoreCase) >= 0;

                object difficulty = ReadMemberObject(parent, "difficulty");
                info.Difficulty = difficulty != null
                    ? difficulty.ToString().Replace("Difficulty", string.Empty)
                    : "-";

                PlayerAvatar target = info.Chasing
                    ? ReadMemberObject(enemy, "TargetPlayerAvatar") as PlayerAvatar
                    : null;
                info.Target = target != null ? GetPlayerDisplayName(target) : "-";

                if (hasHealth)
                {
                    info.Health = hpCurrent;
                    info.MaxHealth = hpMax;
                }

                enemyInfos.Add(info);
            }
        }

        // ============================================================
        // ENEMY ACTIONS
        // ============================================================

        private float ReadEnemyFloat(object instance, string member, float fallback)
        {
            return ReadMemberObject(instance, member) is float f ? f : fallback;
        }

        private static bool WriteEnemyMember(object instance, string member, object value)
        {
            if (instance == null)
                return false;

            // Compiled setter: same field, same value, no per-call reflection overhead.
            Action<object, object> setter = InsightwareReflectionCache.MemberSetter(instance.GetType(), member);
            if (setter == null)
                return false;

            try
            {
                setter(instance, value);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool CallEnemyMethod(object instance, string name, params object[] args)
        {
            if (instance == null)
                return false;

            MethodInfo method = FindMethod(instance.GetType(), name, args.Length);
            if (method == null)
                return false;

            try
            {
                method.Invoke(instance, args);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Enemies] " + name + ": " + (ex.InnerException ?? ex).Message);
                return false;
            }
        }

        private EnemyDirector enemyNoGrabLimitDirector;

        // The game has its own "no maximum grab time" switch: use it while the toggle is on
        // and put it back afterwards.
        private void ApplyGrabTimeLimit()
        {
            EnemyDirector director = EnemyDirector.instance;
            if (director == null)
                return;

            if (EnemyNoHoldTimeEnabled && cachedHostOrSolo)
            {
                if (enemyNoGrabLimitDirector != director &&
                    ReadMemberObject(director, "debugNoGrabMaxTime") is bool already && !already &&
                    WriteEnemyMember(director, "debugNoGrabMaxTime", true))
                    enemyNoGrabLimitDirector = director;
            }
            else if (enemyNoGrabLimitDirector != null)
            {
                WriteEnemyMember(enemyNoGrabLimitDirector, "debugNoGrabMaxTime", false);
                enemyNoGrabLimitDirector = null;
            }
        }

        // While somebody holds a monster, keep it stunned and impossible to knock loose.
        private void KeepEnemyHeld(Enemy enemy)
        {
            object body = ReadMemberObject(enemy, "Rigidbody");
            if ((body as UnityEngine.Object) == null ||
                !(ReadMemberObject(body, "grabbed") is bool grabbed && grabbed))
                return;

            StunEnemy(enemy, 1f);

            object grabObject = ReadMemberObject(body, "physGrabObject");
            if ((grabObject as UnityEngine.Object) != null)
            {
                CallEnemyMethod(grabObject, "OverrideKnockOutOfGrabDisable", 1f);

                if (ReadMemberObject(grabObject, "playerGrabbing") is System.Collections.IEnumerable holders)
                    foreach (object holder in holders)
                        CallEnemyMethod(holder, "OverrideOverchargeDisable", 1f);
            }
        }

        // Called from the Harmony patch: may the game force players to let go?
        public bool ShouldBlockEnemyRelease(EnemyRigidbody body)
        {
            if (!EnemyNoHoldTimeEnabled || !cachedHostOrSolo || body == null)
                return false;

            Enemy enemy = ReadMemberObject(body, "enemy") as Enemy;
            if (enemy == null)
                enemy = body.GetComponentInParent<Enemy>();
            if (enemy == null)
                return true;

            // Dying and despawning monsters must still be released.
            object health = ReadMemberObject(enemy, "Health");
            if (health != null && ReadMemberObject(health, "dead") is bool dead && dead)
                return false;
            object state = ReadMemberObject(enemy, "CurrentState");
            return state == null || state.ToString() != "Despawn";
        }

        // Called from the Harmony patch: "Disable Respawn" blocks the appearance itself,
        // because the game resets respawn timers at the end of a level.
        public bool ShouldBlockEnemyRespawn(EnemyParent parent)
        {
            return RuntimeGroupAuthorized(Sentinel_Cicada_Cerbe.SccFeatureGroup.Combat) && enemyNoRespawn && cachedHostOrSolo &&
                   parent != null && !IsEnemyPendingSpawn(parent);
        }

        private bool StunEnemy(Enemy enemy, float seconds)
        {
            object stunned = ReadMemberObject(enemy, "StateStunned");
            return (stunned as UnityEngine.Object) != null && CallEnemyMethod(stunned, "Set", seconds);
        }

        // Lethal damage goes through the game's own Hurt, so death is synced to every client.
        private bool KillEnemy(Enemy enemy)
        {
            object health = ReadMemberObject(enemy, "Health");
            return (health as UnityEngine.Object) != null &&
                   CallEnemyMethod(health, "Hurt", 100000, Vector3.up);
        }

        private void TeleportToEnemy(EnemyInfo info)
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null || localPlayer.playerTransform == null || info.Anchor == null)
            {
                featureStatus = "Local player or enemy not found.";
                return;
            }

            // Arrive a few metres short of the monster, on walkable floor.
            Vector3 enemyPos = info.Enemy.transform.position;
            Vector3 back = localPlayer.playerTransform.position - enemyPos;
            back.y = 0f;
            back = back.sqrMagnitude > 0.01f ? back.normalized : Vector3.forward;
            Vector3 target = enemyPos + back * 3f;
            if (NavMesh.SamplePosition(target, out NavMeshHit hit, 4f, NavMesh.AllAreas))
                target = hit.position;

            // The controller's physics body drives the avatar, so it has to move too.
            PlayerController controller = PlayerController.instance;
            if (controller != null)
            {
                controller.transform.position = target;
                Rigidbody physics = controller.GetComponent<Rigidbody>();
                if (physics != null)
                {
                    physics.position = target;
                    physics.velocity = Vector3.zero;
                }
            }
            localPlayer.playerTransform.position = target;
            featureStatus = "Teleported to: " + info.Name + ".";
        }

        private void RunEnemyAction(EnemyInfo info, int action)
        {
            if (info == null || info.Parent == null || info.Enemy == null)
                return;

            // Teleporting the local player to an enemy is purely client-side and
            // does not require host rights.
            if (action == 0)
            {
                TeleportToEnemy(info);
                return;
            }

            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Enemy actions are available only in host/solo.";
                return;
            }

            bool ok = true;
            switch (action)
            {
                case 1:
                    ok = CallEnemyMethod(info.Enemy, "Freeze", 10f);
                    featureStatus = info.Name + (ok ? " frozen for 10 s." : ": freeze failed.");
                    break;
                case 2:
                    ok = StunEnemy(info.Enemy, 10f);
                    featureStatus = info.Name + (ok ? " stunned for 10 s." : " cannot be stunned.");
                    break;
                case 3:
                    ok = CallEnemyMethod(info.Parent, "Despawn");
                    featureStatus = info.Name + (ok ? " removed." : ": remove failed.");
                    break;
                case 4:
                    ok = KillEnemy(info.Enemy);
                    if (!ok)
                        ok = CallEnemyMethod(info.Parent, "Despawn");
                    featureStatus = info.Name + (ok ? " killed." : ": kill failed.");
                    break;
            }

            if (ok && action >= 3)
                enemyPopupTarget = null;
            enemyInfoTimer = 0f;
        }

        // ============================================================
        // SPAWN
        // ============================================================

        private bool IsEnemyPendingSpawn(EnemyParent parent)
        {
            for (int i = 0; i < enemyPendingSpawns.Count; i++)
                if (!enemyPendingSpawns[i].Known.Contains(parent))
                    return true;
            return false;
        }

        private bool TryGetChosenSpawnPosition(LevelGenerator generator, out Vector3 result)
        {
            RefreshLocalPlayer(true);
            Camera cam = Camera.main;
            result = Vector3.zero;

            if (localPlayer == null || localPlayer.playerTransform == null)
                return TryGetEnemySpawnPosition(generator, out result);

            Vector3 player = localPlayer.playerTransform.position;
            NavMeshHit nav;

            if (enemySpawnPlace == 2)
            {
                FieldInfo field = FindInstanceFieldInHierarchy(generator.GetType(), "LevelPathPoints");
                System.Collections.IEnumerable points =
                    field != null ? field.GetValue(generator) as System.Collections.IEnumerable : null;
                float best = -1f;
                if (points != null)
                {
                    foreach (object point in points)
                    {
                        Component component = point as Component;
                        if (component == null)
                            continue;
                        float distance = (component.transform.position - player).sqrMagnitude;
                        if (distance > best)
                        {
                            best = distance;
                            result = component.transform.position;
                        }
                    }
                }
                return best >= 0f;
            }

            Vector3 wanted = player + localPlayer.playerTransform.forward * 4f;
            if (cam != null)
            {
                Vector3 flat = cam.transform.forward;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.01f)
                    wanted = player + flat.normalized * 4f;

                if (enemySpawnPlace == 1)
                {
                    RaycastHit[] hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward,
                        60f, ~0, QueryTriggerInteraction.Ignore);
                    float nearest = float.MaxValue;
                    for (int i = 0; i < hits.Length; i++)
                    {
                        if (hits[i].distance < 1.2f || hits[i].distance >= nearest ||
                            hits[i].transform.IsChildOf(localPlayer.transform))
                            continue;
                        nearest = hits[i].distance;
                        wanted = hits[i].point;
                    }
                }
            }

            result = NavMesh.SamplePosition(wanted, out nav, 5f, NavMesh.AllAreas) ? nav.position : wanted;
            return true;
        }

        private void SpawnEnemies(EnemySetup setup)
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Enemy spawning is available only in host or solo mode.";
                return;
            }

            LevelGenerator generator = LevelGenerator.Instance;
            if (generator == null)
                generator = UnityEngine.Object.FindObjectOfType<LevelGenerator>();
            EnemyDirector director = EnemyDirector.instance;
            if (generator == null || director == null || setup == null)
            {
                featureStatus = "Level is not ready for spawning.";
                return;
            }

            if (!TryGetChosenSpawnPosition(generator, out Vector3 position))
            {
                featureStatus = "No spawn position found.";
                return;
            }

            MethodInfo spawn = FindMethod(generator.GetType(), "EnemySpawn", 2);
            if (spawn == null)
            {
                featureStatus = "EnemySpawn method not found.";
                return;
            }

            int count = EnemySpawnCounts[enemySpawnCountIndex];
            PendingEnemySpawn pending = new PendingEnemySpawn
            {
                Known = new HashSet<EnemyParent>(director.enemiesSpawned),
                Position = position,
                Deadline = Time.unscaledTime + 20f
            };

            // Some setups are a group: one call then produces several monsters.
            System.Collections.ICollection group =
                ReadMemberObject(setup, "spawnObjects") as System.Collections.ICollection;
            int perCall = group != null ? Mathf.Max(1, group.Count) : 1;

            try
            {
                for (int i = 0; i < count; i++)
                    spawn.Invoke(generator, new object[] { setup, position });
                pending.Count = count * perCall;
                featureStatus = "Spawning " + CleanMonsterName(setup.name) + " x" + count +
                                " (" + EnemySpawnPlaces[enemySpawnPlace] + ").";
            }
            catch (Exception ex)
            {
                featureStatus = "Enemy spawn: " + (ex.InnerException ?? ex).Message;
            }

            enemyPendingSpawns.Add(pending);
        }

        // The game picks its own point when a monster appears, so new monsters are
        // woken up immediately and then moved to the chosen position.
        private void UpdatePendingEnemySpawns()
        {
            EnemyDirector director = EnemyDirector.instance;
            float now = Time.unscaledTime;

            for (int p = enemyPendingSpawns.Count - 1; p >= 0; p--)
            {
                PendingEnemySpawn pending = enemyPendingSpawns[p];
                if (director == null || now > pending.Deadline)
                {
                    enemyPendingSpawns.RemoveAt(p);
                    continue;
                }

                for (int i = 0; i < director.enemiesSpawned.Count; i++)
                {
                    EnemyParent parent = director.enemiesSpawned[i];
                    if (parent == null || pending.Known.Contains(parent) || pending.Placed.Contains(parent))
                        continue;

                    if (parent.EnableObject == null || !parent.EnableObject.activeInHierarchy)
                    {
                        if (ReadEnemyFloat(parent, "DespawnedTimer", 0f) > 0.5f)
                            WriteEnemyMember(parent, "DespawnedTimer", 0f);
                        continue;
                    }

                    if (!pending.Active.TryGetValue(parent, out float since))
                    {
                        pending.Active[parent] = now;
                        continue;
                    }

                    if (now - since < 0.6f)
                        continue;

                    Enemy enemy = GetEnemyFromParent(parent);
                    if (enemy == null)
                        continue;

                    float angle = pending.Placed.Count * 72f;
                    Vector3 offset = pending.Count > 1
                        ? Quaternion.Euler(0f, angle, 0f) * Vector3.forward * 1.2f
                        : Vector3.zero;
                    MoveEnemy(enemy, pending.Position + offset);
                    pending.Placed.Add(parent);
                }

                if (pending.Placed.Count >= pending.Count && pending.Count > 0)
                    enemyPendingSpawns.RemoveAt(p);
            }
        }

        private void MoveEnemy(Enemy enemy, Vector3 position)
        {
            if (NavMesh.SamplePosition(position, out NavMeshHit hit, 3f, NavMesh.AllAreas))
                position = hit.position;

            enemy.transform.position = position;

            Component body = ReadMemberObject(enemy, "Rigidbody") as Component;
            if (body != null)
            {
                body.transform.position = position;
                Rigidbody physics = body.GetComponent<Rigidbody>();
                if (physics != null)
                {
                    physics.position = position;
                    physics.velocity = Vector3.zero;
                }
            }

            object agent = ReadMemberObject(enemy, "NavMeshAgent");
            if ((agent as UnityEngine.Object) != null)
                CallEnemyMethod(agent, "Warp", position, false);

            CallEnemyMethod(enemy, "EnemyTeleported", position);
        }

        // ============================================================
        // MAP
        // ============================================================

        private void UpdateEnemyMap(float dt)
        {
            Transform player = localPlayer != null ? localPlayer.playerTransform : null;
            if (enemyMapFollow && player != null)
            {
                Vector2 center = new Vector2(player.position.x, player.position.z);
                if ((center - enemyMapCenter).sqrMagnitude > 0.04f)
                {
                    enemyMapCenter = center;
                    enemyMapPlanDirty = true;
                }
            }

            // The triangulation is only drawn by the plan view ("Whole level" requests its own).
            enemyMapNavTimer -= dt;
            if (enemyMapPlanMode && enemyMapNavTimer <= 0f)
            {
                enemyMapNavTimer = 4f;
                RefreshEnemyMapGeometry();
            }

            if (enemyMapPlanMode)
            {
                if (enemyMapPlanDirty)
                    RasterizeEnemyMapPlan();
                return;
            }

            enemyMapRenderTimer -= dt;
            enemyMapRenderAge += dt;
            if (enemyMapDragging && !Input.GetMouseButton(0))
                enemyMapDragging = false;

            // Rendering the level is expensive: only do it when the cached picture
            // no longer covers the view, or once in a while when nothing is moving.
            Vector2 offset = enemyMapCenter - enemyMapRenderCenter;
            float slack = (EnemyMapMargin - 1f) * enemyMapHalfHeight * 0.9f;
            float zoomRatio = enemyMapRenderHalfHeight / enemyMapHalfHeight;
            bool stale = enemyMapRender == null || !enemyMapRender.IsCreated() ||
                         Mathf.Abs(offset.x) > slack * enemyMapAspect || Mathf.Abs(offset.y) > slack ||
                         Mathf.Abs(zoomRatio - 1f) > 0.01f;
            bool refresh = !enemyMapDragging && enemyMapRenderAge > 3f;

            if ((!stale && !refresh) || enemyMapRenderTimer > 0f)
                return;
            enemyMapRenderTimer = 0.2f;
            RenderEnemyMap(player != null ? player.position.y : 0f);
        }

        private void RenderEnemyMap(float floorY)
        {
            int height = Mathf.Max(256, Mathf.RoundToInt(EnemyMapWidth / enemyMapAspect));
            if (enemyMapRender == null || enemyMapRender.height != height)
            {
                if (enemyMapRender != null)
                {
                    enemyMapRender.Release();
                    Destroy(enemyMapRender);
                }
                enemyMapRender = new RenderTexture(EnemyMapWidth, height, 24)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            if (enemyMapCamera == null)
            {
                GameObject root = new GameObject("IW Enemy Map Camera") { hideFlags = HideFlags.HideAndDontSave };
                enemyMapCamera = root.AddComponent<Camera>();
                enemyMapCamera.enabled = false;
                enemyMapCamera.orthographic = true;
                enemyMapCamera.clearFlags = CameraClearFlags.SolidColor;
                enemyMapCamera.backgroundColor = new Color(0.035f, 0.040f, 0.050f, 1f);
                enemyMapCamera.renderingPath = RenderingPath.Forward;
                enemyMapCamera.useOcclusionCulling = false;
                enemyMapCamera.cullingMask = ~(1 << SpawnPreviewLayer);
                root.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

                enemyMapLight = root.AddComponent<Light>();
                enemyMapLight.type = LightType.Directional;
                enemyMapLight.intensity = 0.55f;
                enemyMapLight.shadows = LightShadows.None;
                enemyMapLight.enabled = false;
            }

            // The camera sits just above head height: everything higher (ceilings,
            // roofs) is behind it, which gives a cut-away view of the rooms.
            enemyMapCamera.transform.position = new Vector3(enemyMapCenter.x, floorY + 2.6f, enemyMapCenter.y);
            enemyMapCamera.orthographicSize = enemyMapHalfHeight * EnemyMapMargin;
            enemyMapCamera.aspect = (float)EnemyMapWidth / height;
            enemyMapCamera.nearClipPlane = 0.05f;
            enemyMapCamera.farClipPlane = 14f;
            enemyMapCamera.targetTexture = enemyMapRender;

            // Levels are dark by design; brighten only for this one render.
            AmbientMode ambientMode = RenderSettings.ambientMode;
            Color ambient = RenderSettings.ambientLight;
            bool fog = RenderSettings.fog;
            ShadowQuality shadows = QualitySettings.shadows;
            int pixelLights = QualitySettings.pixelLightCount;
            try
            {
                QualitySettings.shadows = ShadowQuality.Disable;
                QualitySettings.pixelLightCount = 2;
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.55f, 0.57f, 0.62f, 1f);
                RenderSettings.fog = false;
                enemyMapLight.enabled = true;
                enemyMapCamera.Render();
                enemyMapRenderCenter = enemyMapCenter;
                enemyMapRenderHalfHeight = enemyMapHalfHeight;
                enemyMapRenderAge = 0f;
            }
            finally
            {
                enemyMapLight.enabled = false;
                RenderSettings.ambientMode = ambientMode;
                RenderSettings.ambientLight = ambient;
                RenderSettings.fog = fog;
                QualitySettings.shadows = shadows;
                QualitySettings.pixelLightCount = pixelLights;
            }
        }

        private void RefreshEnemyMapGeometry()
        {
            NavMeshTriangulation mesh = NavMesh.CalculateTriangulation();
            if (mesh.vertices == null || mesh.indices == null)
                return;

            if (enemyMapVertices != null && enemyMapVertices.Length == mesh.vertices.Length &&
                enemyMapIndices.Length == mesh.indices.Length &&
                (mesh.vertices.Length == 0 || enemyMapVertices[0] == mesh.vertices[0]))
                return;

            enemyMapVertices = mesh.vertices;
            enemyMapIndices = mesh.indices;
            enemyMapPlanDirty = true;

            // An edge used by a single triangle is an outline (wall or ledge).
            // Vertices are welded by position first because the triangulation duplicates them.
            Dictionary<Vector3Int, int> welded = new Dictionary<Vector3Int, int>();
            int[] remap = new int[enemyMapVertices.Length];
            for (int i = 0; i < enemyMapVertices.Length; i++)
            {
                Vector3Int key = Vector3Int.RoundToInt(enemyMapVertices[i] * 20f);
                if (!welded.TryGetValue(key, out remap[i]))
                    welded[key] = remap[i] = i;
            }

            Dictionary<long, int> uses = new Dictionary<long, int>();
            for (int i = 0; i + 2 < enemyMapIndices.Length; i += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = remap[enemyMapIndices[i + e]];
                    int b = remap[enemyMapIndices[i + (e + 1) % 3]];
                    long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                    uses.TryGetValue(key, out int n);
                    uses[key] = n + 1;
                }
            }

            enemyMapEdges.Clear();
            foreach (KeyValuePair<long, int> pair in uses)
            {
                if (pair.Value != 1)
                    continue;
                enemyMapEdges.Add((int)(pair.Key >> 32));
                enemyMapEdges.Add((int)pair.Key);
            }
        }

        private Color32[] enemyMapCellRow;
        private Color32[] enemyMapGridRow;

        private void RasterizeEnemyMapPlan()
        {
            enemyMapPlanDirty = false;
            const int width = 640;
            int height = Mathf.Max(160, Mathf.RoundToInt(width / enemyMapAspect));

            if (enemyMapPlan == null || enemyMapPlan.height != height)
            {
                if (enemyMapPlan != null)
                    Destroy(enemyMapPlan);
                enemyMapPlan = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Clamp
                };
                enemyMapPixels = new Color32[width * height];
            }

            Color32 back = new Color32(10, 12, 16, 255);
            Color32 grid = new Color32(24, 28, 35, 255);
            Color32 floor = new Color32(52, 60, 73, 255);
            Color32 wall = new Color32(196, 208, 228, 255);

            float scale = height / (2f * enemyMapHalfHeight); // pixels per metre
            float left = enemyMapCenter.x - width * 0.5f / scale;
            float bottom = enemyMapCenter.y - height * 0.5f / scale;

            // Only two different background rows exist: a grid line and a row of cells.
            if (enemyMapCellRow == null || enemyMapCellRow.Length != width)
            {
                enemyMapCellRow = new Color32[width];
                enemyMapGridRow = new Color32[width];
            }

            for (int x = 0; x < width; x++)
            {
                bool column = Mathf.FloorToInt((left + x / scale) / 5f) != Mathf.FloorToInt((left + (x - 1) / scale) / 5f);
                enemyMapCellRow[x] = column ? grid : back;
                enemyMapGridRow[x] = grid;
            }

            for (int y = 0; y < height; y++)
            {
                bool row = Mathf.FloorToInt((bottom + y / scale) / 5f) != Mathf.FloorToInt((bottom + (y - 1) / scale) / 5f);
                Array.Copy(row ? enemyMapGridRow : enemyMapCellRow, 0, enemyMapPixels, y * width, width);
            }

            if (enemyMapVertices != null)
            {
                for (int i = 0; i + 2 < enemyMapIndices.Length; i += 3)
                {
                    Vector3 a = enemyMapVertices[enemyMapIndices[i]];
                    Vector3 b = enemyMapVertices[enemyMapIndices[i + 1]];
                    Vector3 c = enemyMapVertices[enemyMapIndices[i + 2]];
                    FillMapTriangle(
                        new Vector2((a.x - left) * scale, (a.z - bottom) * scale),
                        new Vector2((b.x - left) * scale, (b.z - bottom) * scale),
                        new Vector2((c.x - left) * scale, (c.z - bottom) * scale),
                        floor, width, height);
                }

                for (int i = 0; i + 1 < enemyMapEdges.Count; i += 2)
                {
                    Vector3 a = enemyMapVertices[enemyMapEdges[i]];
                    Vector3 b = enemyMapVertices[enemyMapEdges[i + 1]];
                    Vector2 from = new Vector2((a.x - left) * scale, (a.z - bottom) * scale);
                    Vector2 to = new Vector2((b.x - left) * scale, (b.z - bottom) * scale);
                    if (Mathf.Max(from.x, to.x) < 0f || Mathf.Min(from.x, to.x) > width ||
                        Mathf.Max(from.y, to.y) < 0f || Mathf.Min(from.y, to.y) > height)
                        continue;

                    int steps = Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(from, to)), 1, 4000);
                    for (int s = 0; s <= steps; s++)
                    {
                        Vector2 point = Vector2.Lerp(from, to, s / (float)steps);
                        int px = (int)point.x, py = (int)point.y;
                        if (px < 0 || py < 0 || px >= width - 1 || py >= height - 1)
                            continue;
                        enemyMapPixels[py * width + px] = wall;
                        enemyMapPixels[py * width + px + 1] = wall;
                        enemyMapPixels[(py + 1) * width + px] = wall;
                    }
                }
            }

            enemyMapPlan.SetPixels32(enemyMapPixels);
            enemyMapPlan.Apply(false, false);
        }

        private void FillMapTriangle(Vector2 a, Vector2 b, Vector2 c, Color32 color, int width, int height)
        {
            int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
            int maxX = Mathf.Min(width - 1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
            int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
            int maxY = Mathf.Min(height - 1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
            float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            if (minX > maxX || minY > maxY || Mathf.Abs(area) < 0.0001f)
                return;

            float sign = area > 0f ? 1f : -1f;
            float abX = b.x - a.x, abY = b.y - a.y;
            float bcX = c.x - b.x, bcY = c.y - b.y;
            float caX = a.x - c.x, caY = a.y - c.y;
            Color32[] pixels = enemyMapPixels;
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                float abRow = abX * (py - a.y);
                float bcRow = bcX * (py - b.y);
                float caRow = caX * (py - c.y);
                int row = y * width;
                for (int x = minX; x <= maxX; x++)
                {
                    float px = x + 0.5f;
                    if (sign * (abRow - abY * (px - a.x)) >= 0f &&
                        sign * (bcRow - bcY * (px - b.x)) >= 0f &&
                        sign * (caRow - caY * (px - c.x)) >= 0f)
                        pixels[row + x] = color;
                }
            }
        }

        private Vector2 WorldToEnemyMap(Vector3 world, Rect view)
        {
            float scale = view.height / (2f * enemyMapHalfHeight);
            return new Vector2(
                view.width * 0.5f + (world.x - enemyMapCenter.x) * scale,
                view.height * 0.5f - (world.z - enemyMapCenter.y) * scale);
        }

        private void ShowWholeEnemyMap()
        {
            RefreshEnemyMapGeometry();
            if (enemyMapVertices == null || enemyMapVertices.Length == 0)
                return;

            Vector3 min = enemyMapVertices[0], max = enemyMapVertices[0];
            for (int i = 1; i < enemyMapVertices.Length; i++)
            {
                min = Vector3.Min(min, enemyMapVertices[i]);
                max = Vector3.Max(max, enemyMapVertices[i]);
            }

            enemyMapFollow = false;
            enemyMapCenter = new Vector2((min.x + max.x) * 0.5f, (min.z + max.z) * 0.5f);
            enemyMapHalfHeight = Mathf.Clamp(
                Mathf.Max(max.z - min.z, (max.x - min.x) / enemyMapAspect) * 0.54f, 8f, 150f);
            enemyMapPlanDirty = true;
        }

        private void ZoomEnemyMap(float factor)
        {
            enemyMapHalfHeight = Mathf.Clamp(enemyMapHalfHeight * factor, 6f, 150f);
            enemyMapPlanDirty = true;
            enemyMapRenderTimer = 0f;
        }

        private static Color EnemyDotColor(EnemyInfo info)
        {
            if (info.Frozen) return new Color(0.40f, 0.85f, 1.00f);
            if (info.Stunned) return new Color(1.00f, 0.84f, 0.25f);
            if (info.Chasing) return new Color(1.00f, 0.28f, 0.32f);
            return new Color(1.00f, 0.56f, 0.22f);
        }

        private void DrawMapDot(Vector2 at, float size, Color color)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(new Rect(at.x - size * 0.5f - 2f, at.y - size * 0.5f - 2f, size + 4f, size + 4f), schemeDotTexture);
            GUI.color = color;
            GUI.DrawTexture(new Rect(at.x - size * 0.5f, at.y - size * 0.5f, size, size), schemeDotTexture);
        }

        private readonly GUIContent mapTagContent = new GUIContent();

        private void DrawMapTag(Rect view, Vector2 at, string text)
        {
            mapTagContent.text = text;
            float width = keyStyle.CalcSize(mapTagContent).x + 10f;
            float y = at.y + 8f + 15f > view.height ? at.y - 23f : at.y + 8f;
            Rect tag = new Rect(Mathf.Clamp(at.x - width * 0.5f, 0f, view.width - width), y, width, 14f);
            GUI.color = Color.white;
            DrawRoundedSurface(tag, popupBackground);
            GUI.color = UIThemeStyleRender.TextHeader;
            GUI.Label(tag, text, keyStyle);
        }

        private void DrawEnemyMapView(Rect view)
        {
            Event e = Event.current;
            float aspect = view.width / view.height;
            if (Mathf.Abs(aspect - enemyMapAspect) > 0.01f)
            {
                enemyMapAspect = aspect;
                enemyMapPlanDirty = true;
            }

            int id = GUIUtility.GetControlID(FocusType.Passive);
            bool inside = view.Contains(e.mousePosition);

            // Dot clicks are resolved first, so they never start a drag.
            if (e.type == EventType.MouseDown && e.button == 0 && inside)
            {
                EnemyInfo hit = null;
                float best = 14f;
                for (int i = 0; i < enemyInfos.Count; i++)
                {
                    if (enemyInfos[i].Anchor == null)
                        continue;
                    float distance = Vector2.Distance(
                        WorldToEnemyMap(enemyInfos[i].Anchor.position, view) + view.position, e.mousePosition);
                    if (distance < best)
                    {
                        best = distance;
                        hit = enemyInfos[i];
                    }
                }

                if (hit != null)
                    OpenEnemyPopup(hit, GUIUtility.GUIToScreenPoint(e.mousePosition));
                else
                {
                    GUIUtility.hotControl = id;
                    enemyMapDragging = true;
                }
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && GUIUtility.hotControl == id)
            {
                float metres = 2f * enemyMapHalfHeight / view.height;
                enemyMapCenter += new Vector2(-e.delta.x, e.delta.y) * metres;
                enemyMapFollow = false;
                enemyMapPlanDirty = true;
                e.Use();
            }
            else if (e.type == EventType.MouseUp && GUIUtility.hotControl == id)
            {
                GUIUtility.hotControl = 0;
                enemyMapDragging = false;
                e.Use();
            }
            else if (e.type == EventType.ScrollWheel && inside)
            {
                ZoomEnemyMap(e.delta.y > 0f ? 1.18f : 0.85f);
                e.Use();
            }

            if (e.type != EventType.Repaint)
                return;

            enemyMapSeenFrame = Time.unscaledTime;
            Color previous = GUI.color;

            GUI.color = Color.white;
            DrawRoundedSurface(view, panelBackground);

            GUI.BeginGroup(view);
            Rect local = new Rect(0f, 0f, view.width, view.height);
            if (enemyMapPlanMode)
            {
                if (enemyMapPlan != null)
                    GUI.DrawTexture(local, enemyMapPlan, ScaleMode.StretchToFill, false);
            }
            else if (enemyMapRender != null && enemyMapRenderHalfHeight > 0f)
            {
                // Place the snapshot by its own world position, with the same
                // projection as the dots, so both always move together.
                float pixelsPerMetre = local.height / (2f * enemyMapHalfHeight);
                float height = 2f * enemyMapRenderHalfHeight * EnemyMapMargin * pixelsPerMetre;
                float width = height * enemyMapRender.width / enemyMapRender.height;
                Vector2 middle = WorldToEnemyMap(
                    new Vector3(enemyMapRenderCenter.x, 0f, enemyMapRenderCenter.y), local);
                GUI.DrawTexture(new Rect(middle.x - width * 0.5f, middle.y - height * 0.5f, width, height),
                    enemyMapRender, ScaleMode.StretchToFill, false);
            }

            Transform truck = TruckSafetySpawnPoint.instance != null
                ? TruckSafetySpawnPoint.instance.transform
                : null;
            if (truck != null)
            {
                Vector2 at = WorldToEnemyMap(truck.position, local);
                if (local.Contains(at))
                {
                    DrawMapDot(at, 9f, new Color(0.45f, 0.90f, 0.55f));
                    DrawMapTag(local, at, "Truck");
                }
            }

            for (int i = 0; i < enemyInfos.Count; i++)
            {
                EnemyInfo info = enemyInfos[i];
                if (info.Anchor == null)
                    continue;
                Vector2 at = WorldToEnemyMap(info.Anchor.position, local);
                if (!local.Contains(at))
                    continue;

                if (info.Parent == enemyPopupTarget)
                    DrawMapDot(at, 17f, Color.white);
                DrawMapDot(at, 11f, EnemyDotColor(info));
                DrawMapTag(local, at, info.Name);
            }

            Transform player = localPlayer != null ? localPlayer.playerTransform : null;
            if (player != null)
            {
                Vector2 at = WorldToEnemyMap(player.position, local);
                Camera mainCamera = Camera.main;
                Vector3 look = mainCamera != null ? mainCamera.transform.forward : player.forward;
                Vector2 direction = new Vector2(look.x, -look.z).normalized;
                if (local.Contains(at))
                {
                    for (int s = 1; s <= 3; s++)
                        DrawMapDot(at + direction * (5f + s * 5f), 5f - s, Color.white);
                    DrawMapDot(at, 11f, new Color(0.30f, 0.62f, 1.00f));
                    DrawMapTag(local, at, "You");
                }
            }
            GUI.EndGroup();

            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            DrawRoundedSurface(view, surfaceRingCard);
            GUI.color = previous;
        }

        // ============================================================
        // TAB
        // ============================================================

        private float GetEnemiesContentHeight()
        {
            const float top = 49f + 42f;
            const float status = 48f;

            if (enemySubTab == 0)
                return top + 440f + 10f + EnemyListHeight() + status;

            if (enemySubTab == 1)
            {
                int rows = Mathf.Max(1, Mathf.CeilToInt(enemySpawnEntries.Count / 3f));
                return top + 112f + 10f + 30f + 35f + 28f + rows * 29f + 8f + status;
            }

            return top + 232f + status;
        }

        private float EnemyListHeight()
        {
            return 40f + Mathf.Max(1, enemyInfos.Count) * 30f + 8f;
        }

        private void DrawEnemiesTab(Rect area)
        {
            DrawPageHeader(area, "Enemies", "Live map, monster control and spawning.");
            RefreshHostState(false);

            if (enemySpawnEntries.Count == 0)
                RefreshEnemySpawnCatalog();

            float y = area.y + 49f;
            enemySubTab = DrawEnemyChoice(new Rect(area.x, y, area.width, 30f), EnemySubTabs, enemySubTab);
            y += 42f;

            if (enemySubTab == 0)
                DrawEnemyMapPage(area, ref y);
            else if (enemySubTab == 1)
                DrawEnemySpawnPage(area, ref y);
            else
                DrawEnemyOptionsPage(area, ref y);

            DrawStatus(area, y - area.y + 8f);
        }

        private int DrawEnemyChoice(Rect rect, string[] labels, int selected)
        {
            const float gap = 6f;
            float width = (rect.width - gap * (labels.Length - 1)) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
            {
                Rect button = new Rect(rect.x + i * (width + gap), rect.y, width, rect.height);
                if (DrawLevelSubTabButton(button, labels[i], i == selected))
                    selected = i;

                if (i == selected && Event.current.type == EventType.Repaint)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.75f);
                    DrawRoundedSurface(button, surfaceRingControl);
                    GUI.color = Color.white;
                }
            }
            return selected;
        }

        private void DrawEnemyMapPage(Rect area, ref float y)
        {
            Rect card = new Rect(area.x, y, area.width, 440f);
            DrawCard(card, "LEVEL MAP  ·  " + enemyInfos.Count + " ACTIVE  ·  " + enemyDespawnedCount + " WAITING");

            float x = card.x + 12f;
            float inner = card.width - 24f;
            float buttonWidth = (inner - 6f * 4f) / 5f;
            float toolY = card.y + 36f;

            if (DrawActionButton(new Rect(x, toolY, buttonWidth, 24f),
                    enemyMapPlanMode ? "View: Plan" : "View: Live", UIThemeStyleRender.Accent))
            {
                enemyMapPlanMode = !enemyMapPlanMode;
                enemyMapPlanDirty = true;
                enemyMapRenderTimer = 0f;
            }
            if (DrawActionButton(new Rect(x + (buttonWidth + 6f), toolY, buttonWidth, 24f), "Zoom +", UIThemeStyleRender.Accent))
                ZoomEnemyMap(0.75f);
            if (DrawActionButton(new Rect(x + (buttonWidth + 6f) * 2f, toolY, buttonWidth, 24f), "Zoom -", UIThemeStyleRender.Accent))
                ZoomEnemyMap(1.33f);
            if (DrawActionButton(new Rect(x + (buttonWidth + 6f) * 3f, toolY, buttonWidth, 24f), "Find me", UIThemeStyleRender.Accent))
            {
                enemyMapFollow = true;
                enemyMapHalfHeight = 18f;
                enemyMapPlanDirty = true;
            }
            if (DrawActionButton(new Rect(x + (buttonWidth + 6f) * 4f, toolY, buttonWidth, 24f), "Whole level", UIThemeStyleRender.Accent))
                ShowWholeEnemyMap();

            DrawEnemyMapView(new Rect(x, toolY + 32f, inner, EnemyMapViewHeight));
            GUI.Label(new Rect(x, card.yMax - 24f, inner, 16f),
                Loc.T("Click a dot for actions. Drag to move, wheel to zoom. Red: chasing · Yellow: stunned · Blue: frozen."),
                featureStatusStyle);

            y += card.height + 10f;

            Rect list = new Rect(area.x, y, area.width, EnemyListHeight());
            DrawCard(list, "MONSTERS ON THE MAP");

            if (enemyInfos.Count == 0)
                GUI.Label(new Rect(list.x + 12f, list.y + 38f, list.width - 24f, 24f), Loc.T("No active monsters right now."), bodyStyle);

            for (int i = 0; i < enemyInfos.Count; i++)
            {
                EnemyInfo info = enemyInfos[i];
                Rect row = new Rect(list.x + 12f, list.y + 38f + i * 30f, list.width - 24f, 26f);

                GUI.color = Color.white;
                if (Event.current.type == EventType.Repaint)
                    DrawRoundedSurface(row, info.Parent == enemyPopupTarget ? buttonActiveBackground : buttonBackground);
                GUI.color = EnemyDotColor(info);
                GUI.DrawTexture(new Rect(row.x + 8f, row.y + 9f, 8f, 8f), schemeDotTexture);
                GUI.color = Color.white;

                const float actionGap = 4f;
                float hostActionW = HostSlotWidth(60f);
                float actions = 60f + 2f * (actionGap + hostActionW) + 4f;
                float textWidth = row.width - actions - 24f;
                Rect nameRect = new Rect(row.x + 22f, row.y, textWidth * 0.38f, row.height);
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.Label(nameRect, info.Name, bodyStyle);
                    GUI.Label(new Rect(nameRect.xMax, row.y, textWidth * 0.62f, row.height),
                        (info.Health >= 0 ? info.Health + Loc.T(" HP · ") : string.Empty) +
                        EnemyDistanceText(info) + Loc.T(" · ") + info.State,
                        featureStatusStyle);
                }

                float bx = row.xMax - actions;
                if (DrawActionButton(new Rect(bx, row.y + 2f, 60f, 22f), "TP", UIThemeStyleRender.Accent))
                    RunEnemyAction(info, 0);
                Rect enemyRemoveBtn = HostSlot(new Rect(bx + 60f + actionGap, row.y + 2f, hostActionW, 22f));
                if (DrawActionButton(enemyRemoveBtn, "Remove", UIThemeStyleRender.Accent))
                    RunEnemyAction(info, 3);
                DrawHostBadge(enemyRemoveBtn);
                Rect enemyKillBtn = HostSlot(new Rect(bx + 60f + actionGap * 2f + hostActionW, row.y + 2f, hostActionW, 22f));
                if (DrawActionButton(enemyKillBtn, "Kill", new Color(0.78f, 0.20f, 0.24f)))
                    RunEnemyAction(info, 4);
                DrawHostBadge(enemyKillBtn);

                Event e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 &&
                    new Rect(row.x, row.y, row.width - actions, row.height).Contains(e.mousePosition))
                {
                    OpenEnemyPopup(info, GUIUtility.GUIToScreenPoint(e.mousePosition));
                    e.Use();
                }
            }

            y += list.height;
        }

        private string EnemyDistanceText(EnemyInfo info)
        {
            if (info.Anchor == null || localPlayer == null || localPlayer.playerTransform == null)
                return "? m";
            return Mathf.RoundToInt(Vector3.Distance(localPlayer.playerTransform.position, info.Anchor.position)) + " m";
        }

        private static readonly string[] EnemySpawnCountLabels = { "x1", "x3", "x5" };

        private void DrawEnemySpawnPage(Rect area, ref float y)
        {
            Rect options = new Rect(area.x, y, area.width, 112f);
            DrawCard(options, "WHERE AND HOW MANY");
            enemySpawnPlace = DrawEnemyChoice(
                new Rect(options.x + 12f, options.y + 37f, options.width - 24f, 26f), EnemySpawnPlaces, enemySpawnPlace);
            enemySpawnCountIndex = DrawEnemyChoice(
                new Rect(options.x + 12f, options.y + 73f, options.width - 24f, 26f),
                EnemySpawnCountLabels, enemySpawnCountIndex);
            y += options.height + 10f;

            spawnFilterBuffer.Clear();
            for (int i = 0; i < enemySpawnEntries.Count; i++)
            {
                EnemySetup candidate = enemySpawnEntries[i];
                if (candidate != null && MatchesSpawnSearch(enemySpawnNames[i], enemySpawnSearch))
                    spawnFilterBuffer.Add(i);
            }

            int rows = Mathf.Max(1, Mathf.CeilToInt(spawnFilterBuffer.Count / 3f));
            Rect card = new Rect(area.x, y, area.width, 30f + 35f + 28f + rows * 29f + 8f);
            DrawCard(card, "SPAWN ENEMY");

            enemySpawnSearch = DrawSpawnSearchField(
                new Rect(card.x + 12f, card.y + 35f, card.width - 24f, 22f),
                enemySpawnSearch, spawnFilterBuffer.Count, enemySpawnEntries.Count);

            float listTop = card.y + 63f;
            float buttonWidth = (card.width - 24f - 9f * 2f) / 3f;

            if (spawnFilterBuffer.Count == 0)
                GUI.Label(new Rect(card.x + 12f, listTop, card.width - 24f, 24f),
                    enemySpawnEntries.Count == 0 ? Loc.T("EnemySetup not found.") : Loc.T("Nothing found."), bodyStyle);

            for (int v = 0; v < spawnFilterBuffer.Count; v++)
            {
                EnemySetup setup = enemySpawnEntries[spawnFilterBuffer[v]];
                Rect button = HostSlot(new Rect(card.x + 12f + (v % 3) * (buttonWidth + 9f), listTop + (v / 3) * 29f, buttonWidth, 24f));
                if (DrawActionButton(button, enemySpawnNames[spawnFilterBuffer[v]], UIThemeStyleRender.Accent))
                {
                    selectedEnemySetupIndex = spawnFilterBuffer[v];
                    SpawnEnemies(setup);
                    break;
                }
                DrawHostBadge(button);
            }

            DrawRestrictionNote(new Rect(card.x + 12f, card.yMax - 17f, card.width - 24f, 11f), "Enemy spawning: host / solo only.");
            y += card.height;
        }

        private void DrawEnemyOptionsPage(Rect area, ref float y)
        {
            Rect card = new Rect(area.x, y, area.width, 232f);
            DrawCard(card, "OPTIONS");

            Rect row = HostSlot(new Rect(card.x + 12f, card.y + 36f, card.width - 24f, 22f));
            DrawToggle(row, "Unlimited Hold Duration", ref enemyNoHoldTime);
            DrawHostBadge(row);
            row.y += 26f;
            DrawToggle(row, "No Aggro", ref enemyNoAggro);
            DrawHostBadge(row);
            row.y += 26f;
            DrawToggle(row, "Freeze All", ref enemyFreezeAll);
            DrawHostBadge(row);
            row.y += 26f;
            DrawToggle(row, "Stun All", ref enemyStunAll);
            DrawHostBadge(row);
            row.y += 26f;
            DrawToggle(row, "Disable Respawn", ref enemyNoRespawn);
            DrawHostBadge(row);
            row.y += 30f;

            bool confirming = Time.unscaledTime < enemyKillConfirmUntil;
            // row already leaves room for the badge.
            Rect killAllBtn = new Rect(row.x, row.y, row.width, 24f);
            if (DrawActionButton(killAllBtn,
                    confirming ? "PRESS AGAIN TO KILL ALL" : "KILL ALL",
                    new Color(0.78f, 0.20f, 0.24f)))
            {
                if (confirming)
                {
                    enemyKillConfirmUntil = 0f;
                    RefreshHostState(true);
                    KillAllMonsters();
                }
                else
                {
                    enemyKillConfirmUntil = Time.unscaledTime + 3f;
                }
            }
            DrawHostBadge(killAllBtn);

            DrawRestrictionNote(new Rect(card.x + 12f, card.yMax - 17f, card.width - 24f, 11f), "All options: host / solo only.");
            y += card.height;
        }

        // ============================================================
        // POPUP WINDOW
        // ============================================================

        private void OpenEnemyPopup(EnemyInfo info, Vector2 screenPoint)
        {
            bool wasClosed = enemyPopupTarget == null;
            enemyPopupTarget = info.Parent;
            if (!wasClosed)
                return;

            float x = screenPoint.x + 18f;
            if (x + enemyPopupRect.width > Screen.width - 8f)
                x = screenPoint.x - enemyPopupRect.width - 18f;
            enemyPopupRect.x = Mathf.Max(8f, x);
            enemyPopupRect.y = Mathf.Clamp(screenPoint.y - 60f, 8f, Mathf.Max(8f, Screen.height - enemyPopupRect.height - 8f));
        }

        private EnemyInfo FindEnemyInfo(EnemyParent parent)
        {
            for (int i = 0; i < enemyInfos.Count; i++)
                if (enemyInfos[i].Parent == parent)
                    return enemyInfos[i];
            return null;
        }

        private void DrawEnemyPopup()
        {
            if (!menuTargetVisible || activeTab != TAB_ENEMIES || enemyPopupTarget == null || !stylesInitialized)
                return;

            if (FindEnemyInfo(enemyPopupTarget) == null)
            {
                enemyPopupTarget = null;
                return;
            }

            enemyPopupRect = GUI.Window(EnemyPopupId, enemyPopupRect, EnemyPopupWindow, GUIContent.none, modernWindowStyle);
            GUI.BringWindowToFront(EnemyPopupId);
        }

        private void EnemyPopupWindow(int id)
        {
            EnemyInfo info = FindEnemyInfo(enemyPopupTarget);
            if (info == null)
                return;

            float width = enemyPopupRect.width;
            Color previous = GUI.color;
            BeginHostBadges(enemyPopupHostTip, new Rect(0f, 0f, width, enemyPopupRect.height));

            GUI.color = Color.white;
            DrawRoundedSurface(new Rect(0f, 0f, width, enemyPopupRect.height), popupBackground);

            GUI.color = EnemyDotColor(info);
            GUI.DrawTexture(new Rect(14f, 16f, 10f, 10f), schemeDotTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(32f, 10f, width - 74f, 22f), info.Name, brandStyle);

            if (DrawActionButton(new Rect(width - 36f, 9f, 24f, 24f), "×", UIThemeStyleRender.Accent))
                enemyPopupTarget = null;

            DrawDivider(new Rect(12f, 40f, width - 24f, 1f));

            float y = 46f;
            DrawEnemyFact("Health", info.Health >= 0 ? info.Health + " / " + info.MaxHealth : "-", ref y);
            if (info.MaxHealth > 0)
            {
                Rect bar = new Rect(14f, y, width - 28f, 5f);
                GUI.color = new Color(1f, 1f, 1f, 0.14f);
                GUI.DrawTexture(bar, Texture2D.whiteTexture);
                GUI.color = new Color(0.45f, 0.90f, 0.55f);
                bar.width *= Mathf.Clamp01(info.Health / (float)info.MaxHealth);
                GUI.DrawTexture(bar, Texture2D.whiteTexture);
                GUI.color = Color.white;
                y += 10f;
            }
            DrawEnemyFact("State", info.Frozen ? info.State + " (frozen)" : info.State, ref y);
            DrawEnemyFact("Distance", EnemyDistanceText(info), ref y);
            DrawEnemyFact("Difficulty", info.Difficulty, ref y);
            DrawEnemyFact("Target", info.Target, ref y);

            y = enemyPopupRect.height - 92f;
            float half = (width - 30f) / 2f;
            if (DrawActionButton(new Rect(12f, y, width - 24f, 24f), "Teleport to it", UIThemeStyleRender.Accent))
                RunEnemyAction(info, 0);
            Rect freezeBtn = HostSlot(new Rect(12f, y + 28f, half, 24f));
            if (DrawActionButton(freezeBtn, "Freeze 10 s", UIThemeStyleRender.Accent))
                RunEnemyAction(info, 1);
            DrawHostBadge(freezeBtn);
            Rect stunBtn = HostSlot(new Rect(18f + half, y + 28f, half, 24f));
            if (DrawActionButton(stunBtn, "Stun 10 s", UIThemeStyleRender.Accent))
                RunEnemyAction(info, 2);
            DrawHostBadge(stunBtn);
            Rect popupRemoveBtn = HostSlot(new Rect(12f, y + 56f, half, 24f));
            if (DrawActionButton(popupRemoveBtn, "Remove", UIThemeStyleRender.Accent))
                RunEnemyAction(info, 3);
            DrawHostBadge(popupRemoveBtn);
            Rect popupKillBtn = HostSlot(new Rect(18f + half, y + 56f, half, 24f));
            if (DrawActionButton(popupKillBtn, "Kill", new Color(0.78f, 0.20f, 0.24f)))
                RunEnemyAction(info, 4);
            DrawHostBadge(popupKillBtn);

            DrawHostBadgeTooltip(enemyPopupRect.size, 1f);

            GUI.color = previous;
            GUI.DragWindow(new Rect(0f, 0f, width - 42f, 40f));
        }

        private void DrawEnemyFact(string label, string value, ref float y)
        {
            GUI.Label(new Rect(14f, y, 80f, 17f), Loc.T(label), featureStatusStyle);
            GUI.Label(new Rect(94f, y, enemyPopupRect.width - 108f, 17f), Loc.T(value), bodyStyle);
            y += 17f;
        }

        // ============================================================
        // CLEANUP
        // ============================================================

        private void ReleaseEnemyMap()
        {
            enemyPopupTarget = null;
            enemyPendingSpawns.Clear();

            if (enemyMapCamera != null)
                Destroy(enemyMapCamera.gameObject);
            if (enemyMapRender != null)
            {
                enemyMapRender.Release();
                Destroy(enemyMapRender);
            }
            if (enemyMapPlan != null)
                Destroy(enemyMapPlan);

            enemyMapCamera = null;
            enemyMapLight = null;
            enemyMapRender = null;
            enemyMapPlan = null;
        }
    }
}
