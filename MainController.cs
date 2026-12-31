using HarmonyLib;
using Photon.Pun;
using Insightware;
using SccGroup = Sentinel_Cicada_Cerbe.SccFeatureGroup;
using RepoInsighware.Design;
using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Insightware.Styles;

namespace RepoInsighware
{
    public partial class MainController : MonoBehaviour
    {
        // ============================================================
        // GLOBAL / UI
        // ============================================================
        // Singleton instance for global access. The controller is created by the Trydyagaaaa
        public static MainController Instance { get; private set; }

        // Revalidate ownership in case another assembly creates a controller after Awake.
        private bool guiDuplicateScanDone;
        private bool guiDuplicateFound;

        // License authorization shared with the timed/lifetime Insightware runtime.
        private AutentifGIT authorization;

        private bool showMenu;
        private Rect mainWindowRect = new Rect(220f, 95f, 900f, 610f);
        private int activeTab;
        private bool windowPositionInitialized;
        private Vector2 contentScroll;

        // Animation targets stay here as UI state; all animation math and tween caches live in Anim.cs.
        private bool menuTargetVisible;

        // Close quickly but keep a short fade so the menu does not pop out.
        private const float MenuCloseDuration = 0.12f;
        private float menuCloseProgress = 1f;

        private GUIStyle brandStyle;
        private GUIStyle keyStyle;
        private GUIStyle buttonStyle;
        private GUIStyle versionStyle;
        private GUIStyle featureStatusStyle;
        private GUIStyle bodyStyle;
        private GUIStyle sectionStyle;
        private GUIStyle sidebarStyle;
        private GUIStyle sidebarSelectedStyle;
        private Texture2D categorySelfIcon;
        private Texture2D categoryPlayersIcon;
        private Texture2D categoryVisualIcon;
        private Texture2D categoryWorldIcon;
        private Texture2D categoryMiscIcon;
        private GUIStyle espLabelStyle;
        private GUIStyle espItemLabelStyle;
        private GUIStyle watermarkLiveStyle;
        private GUIStyle watermarkIconStyle;
        private GUIStyle watermarkBrandStyle;
        private GUIStyle watermarkRepoStyle;

        private Texture2D sidebarBg;
        private Texture2D sidebarSelectedBg;

        // Professional compact design system. Kept local to MainController so
        // feature logic and external patch/accessor code remain untouched.
        private Texture2D windowBackground;
        private Texture2D panelBackground;
        private Texture2D panelHoverBackground;
        private Texture2D fieldBackground;
        private Texture2D fieldFocusBackground;
        private Texture2D buttonBackground;
        private Texture2D buttonHoverBackground;
        private Texture2D buttonActiveBackground;
        private Texture2D toggleBackground;
        private Texture2D toggleOnBackground;
        private Texture2D toggleTrackOffBackground;
        private Texture2D toggleTrackOnBackground;
        private Texture2D toggleThumbBackground;
        private Texture2D sliderTrack;
        private Texture2D sliderThumb;
        private Texture2D sliderThumbHover;
        private Texture2D sliderThumbActive;
        private Texture2D statusBackground;

        private GUIStyle modernWindowStyle;
        private GUIStyle modernFieldStyle;
        private GUIStyle modernSliderStyle;
        private GUIStyle modernSliderThumbStyle;
        private GUIStyle expiryStyle;
        private GUIStyle sliderValueStyle;

        // Single camera-level backdrop capture for the liquid-glass window.
        private LiquidGlassBlur liquidGlassBlur;
        private Camera liquidGlassCamera;
        private float liquidGlassRequestedAt = -1f;
        private bool liquidGlassWarningLogged;
        private bool ownsLiquidGlassComponent;

        // Separate liquid-glass captures for the in-game Island HUD and the
        // watermark pill, so each surface frosts its own backdrop independently
        // of the menu window (and of each other).
        private LiquidGlassBlur islandGlassBlur;
        private Camera islandGlassCamera;
        private bool ownsIslandGlass;
        private LiquidGlassBlur watermarkGlassBlur;
        private Camera watermarkGlassCamera;
        private bool ownsWatermarkGlass;
        // The Rapid Fire settings popup gets its own glass surface while open.

        // Corner radius of the Island pill, mirrored from IslandWindow each frame
        // so the glass mask matches the panel's rounded corners.
        private float islandGlassRadius = 24f;

        private Texture2D selfCardBackground;
        private Texture2D popupBackground;

        private bool stylesInitialized;


        // ============================================================
        // UI SETTINGS
        // ============================================================

        private bool showWatermark = true;
        private float watermarkOpacity = 0.74f;
        private float menuOpacity = 0.96f;

        // ============================================================
        // EXTRACTION / COLLECTOR SETTINGS
        // ============================================================

        private int collectorRequiredCount = 4;

        public int CollectorRequiredCount => Mathf.Max(1, collectorRequiredCount);

        // The required count always follows the game's real number of collection
        // points, so the ExtractionCompletedAllCheck patch behaves like vanilla.
        internal static int GetCollectorRequiredCount(MainController controller)
        {
            RoundDirector director = RoundDirector.instance;
            if (director != null)
            {
                try
                {
                    FieldInfo totalField = GetCachedField(typeof(RoundDirector), "extractionPoints");
                    if (totalField != null)
                        return Mathf.Max(1, Convert.ToInt32(totalField.GetValue(director)));
                }
                catch { }
            }

            return controller != null ? controller.CollectorRequiredCount : 4;
        }

        // ============================================================
        // HEALTH
        // ============================================================

        private bool invincible;

        // ============================================================
        // MOVEMENT
        // ============================================================

        private bool infiniteStamina;
        private bool infiniteJumps;
        private bool antiKnockback;
        private bool noTumble;
        private bool noFallDamage;
        private float walkSpeedMultiplier = 1f;
        private float crouchSpeedMultiplier = 1f;
        private float sprintSpeedMultiplier = 1f;
        private float jumpForceMultiplier = 1f;
        private float gravityMultiplier = 1f;
        private static KeyCode ManualTumbleKey { get { return keybindCapturing ? KeyCode.None : bindTumbleKey; } }

        // ============================================================
        // GRAB
        // ============================================================

        private bool unlimitedGrabDistance;
        private bool unlimitedCosmeticBoxes;
        private bool highStrength;
        private bool noOverload;

        // ============================================================
        // UPGRADES / MEDKITS
        // ============================================================

        private readonly Dictionary<string, MethodInfo> cachedUpgradeMethods =
            new Dictionary<string, MethodInfo>(StringComparer.Ordinal);

        // Medkit picker (Self tab): every unused medkit currently in the level,
        // nearest first, refreshed while the Self tab is open.
        private sealed class MedkitEntry
        {
            public ItemHealthPack Pack;
            public string Name;
            public float HealAmount;
            public float Distance;
        }

        private readonly List<MedkitEntry> medkitEntries = new List<MedkitEntry>();
        private ItemHealthPack selectedMedkit;
        private Vector2 medkitListScroll;
        private float medkitRefreshTimer;
        private GUIStyle medkitNameStyle;
        private GUIStyle medkitDetailStyle;
        private GUIStyle medkitHintStyle;

        // ============================================================
        // ENEMIES
        // ============================================================

        private bool espMonsters;
        private bool enemyNoHoldTime;
        private bool enemyNoAggro;
        private int selectedEnemySetupIndex;
        private float enemyCatalogTimer;
        private readonly List<EnemySetup> enemySpawnEntries = new List<EnemySetup>(32);
        // Display names of enemySpawnEntries (same indexes). Object.name allocates a new
        // string on every read, so it is read once per catalog refresh.
        private readonly List<string> enemySpawnNames = new List<string>(32);
        private static FieldInfo enemyParentEnemyField;

        // ============================================================
        // PLAYERS
        // ============================================================

        private bool espPlayers;
        // Player label elements are chosen independently: names, distance and the
        // soft bracket box each get their own toggle in the ESP subtab.
        private bool espPlayerShowName;
        private bool espPlayerShowDistance;
        private bool espPlayerShowBox;
        private bool playerChams;
        private int selectedPlayerIndex;
        private float playerRefreshTimer;
        private readonly List<PlayerAvatar> playerEntries = new List<PlayerAvatar>(8);
        private Vector2 playerListScroll;

        // Chams settings (logic lives in RepoFunctions.cs -> CHAMS).
        private bool playerChamsShowVisible;
        private float playerChamsOpacity = 0.55f;
        // Maximum world-space distance for remote-player chams. Kept independent
        // from monster/item ESP ranges so their controls never affect one another.
        private float playerChamsMaxDistance = 2000f;
        // Player chams stay cold as well: hidden is a dark shade of the
        // visible cold blue rather than the former warm red.
        private Color playerChamsHiddenColor = new Color(0.10f, 0.32f, 0.45f, 1f);
        private Color playerChamsVisibleColor = new Color(0.22f, 0.72f, 1f, 1f);

        // Independent world chams. Defaults are deliberately disabled so existing
        // users retain the same visuals and performance until they enable the features.
        private bool monsterChams;
        private bool monsterChamsShowVisible;
        private float monsterChamsOpacity = 0.72f;
        private float monsterChamsMaxDistance = 1500f;
        private Color monsterChamsHiddenColor = new Color(0.46f, 0.20f, 0.78f, 1f);
        private Color monsterChamsVisibleColor = new Color(0.84f, 0.46f, 0.98f, 1f);

        private bool itemChams;
        private bool itemChamsShowVisible;
        private float itemChamsOpacity = 0.68f;
        private float itemChamsMaxDistance = 1000f;
        private Color itemChamsHiddenColor = new Color(0.70f, 0.25f, 1f, 1f);
        private Color itemChamsVisibleColor = new Color(0.18f, 1f, 0.66f, 1f);

        private CommandBuffer playerChamsCommandBuffer;
        private Camera playerChamsCamera;
        private Material playerChamsHiddenMaterial;
        private Material playerChamsVisibleMaterial;
        private Material playerChamsFarMaterial;        // no depth test: past the map distance

        // ============================================================
        // VISUAL / ESP
        // ============================================================

        private bool espShowName;
        private bool espShowDistance;
        private float espMaxDistance = 250f;
        // Fixed label metrics: no longer user-adjustable (the Text Size and Height
        // sliders were removed from the ESP tab).
        private const float EspLabelHeightOffset = 0.3f;
        private const int EspLabelFontSize = 14;

        private bool espItems;
        private bool espItemShowName;
        private bool espItemShowValue;
        private bool espItemShowDistance;
        // Item categories are filtered independently so both, either or neither
        // can be highlighted (two toggles instead of a single valuables-only mode).
        private bool espItemShowRegular;
        private bool espItemShowValuables;
        private bool espItemRing;
        private bool espPlayerRing;
        private float espItemMaxDistance = 25f;
        private int espItemFontSize = 12;
        private int espItemMaxLabels = 35;
        private float itemEspScanTimer;

        private static FieldInfo itemNameField;
        private static FieldInfo itemInstanceNameField;
        private static FieldInfo itemValueField;
        private static MethodInfo itemGetValueMethod;
        private static FieldInfo itemValueMinField;
        private static FieldInfo itemValueMaxField;
        private static FieldInfo valuableDollarValueCurrentField;
        private static FieldInfo valuableDollarValueOriginalField;
        private static FieldInfo valuableDollarValueOverrideField;
        private static FieldInfo valuableDollarValueSetField;
        private static FieldInfo valuableValuePresetField;

        private sealed class ItemEspTarget
        {
            public GameObject Root;
            public Transform Anchor;
            public Rigidbody Body;
            public Renderer[] Renderers;
            public ValuableObject Valuable;
            public ItemAttributes Attributes;
            public string Name;
            public float NameFinalAt;
            public float Value;
            public float Distance;
            public int Stamp;                   // refresh that listed it last
            public ItemEspCluster Cluster;
        }

        private readonly List<ItemEspTarget> itemEspTargets = new List<ItemEspTarget>(64);

        // ============================================================
        // OVERVIEW
        // ============================================================

        private bool betterVision;
        private bool customFov;
        private float customFovValue = 75f;
        // Gear drawers (Overview -> CAMERA): every gear sits at the END of its
        // function row, exactly like the Rapid Fire gear - next to the function,
        // never on it - and its settings slide out right under the row in the
        // same liquid-glass language. The drawer *T values are animated in
        // Update so the motion is frame-rate independent, and each gear turns
        // an eased half rotation while open (never an endless spin).
        private bool fovDrawerOpen;
        private float fovDrawerT;
        private float fovGearHover;
        private bool infiniteDeadHeadBattery;
        private Camera trackedCamera;
        private float trackedCameraOriginalFov;
        private float trackedCameraOriginalFarClip;
        private bool trackedCameraOriginalFog;
        private bool cameraStateCaptured;

        // Enhanced Vision gear settings: free contrast / saturation instead of
        // fixed values, a "remove darkness fully" mode and protection against
        // blinding bright effects.
        private float visionContrast = 22f;
        private float visionSaturation = 28f;
        private bool visionRemoveDarkness;
        private bool visionNoBlindBright;
        private bool visionDrawerOpen;
        private float visionDrawerT;
        private float visionGearHover;

        // Fullbright: original ambient state captured on first apply, restored
        // the moment the toggle goes off (or features are disabled). The gear
        // adds a brightness slider and "only in dark zones" mode.
        private bool fullbright;
        private bool fullbrightCaptured;
        private UnityEngine.Rendering.AmbientMode fullbrightOriginalMode;
        private Color fullbrightOriginalLight;
        private float fullbrightBrightness = 1f;
        private bool fullbrightOnlyDark;
        private bool fullbrightZoneDark = true;
        private bool fullbrightWroteLastFrame;
        private Color fullbrightWrittenColor;
        // Keep the last ambient value written by the game separately from the
        // value written by Fullbright. Otherwise our own Flat color looks like
        // a bright zone and "Only In Dark Zones" can never switch itself off.
        private Color fullbrightGameLight;
        private UnityEngine.Rendering.AmbientMode fullbrightGameMode;
        private bool fullbrightGameStateValid;
        private bool fullbrightDrawerOpen;
        private float fullbrightDrawerT;
        private float fullbrightGearHover;

        // ============================================================
        // FLASHLIGHT
        // ============================================================

        private bool flashlightIntensityEnabled;
        private bool flashlightAngleEnabled;
        private bool flashlightCrawl;
        private float flashlightIntensityMultiplier = 2f;
        private float flashlightAngle = 70f;

        // Every flashlight function carries its own gear drawer with the value
        // slider of THAT function - no shared sliders, no extra cards.
        private bool flashlightIntensityDrawerOpen;
        private float flashlightIntensityDrawerT;
        private float flashlightIntensityGearHover;
        private bool flashlightAngleDrawerOpen;
        private float flashlightAngleDrawerT;
        private float flashlightAngleGearHover;

        // Works While Crawling gear settings: which movement states are
        // allowed to switch the light off (none by default - it stays on
        // through all of them).
        private bool flashlightKeepCrouch;
        private bool flashlightKeepCrawl;
        private bool flashlightKeepFall;
        private bool flashlightKeepSlide;
        private bool flashlightCrawlDrawerOpen;
        private float flashlightCrawlDrawerT;
        private float flashlightCrawlGearHover;

        // What we owe each flashlight. The game rewrites spotlight.intensity in
        // its own Update every frame but never touches spotAngle, so only the
        // angle needs a remembered original: the game's own value is captured
        // immediately before our very first write and handed back exactly once
        // when the switch is turned off.
        private sealed class FlashlightState
        {
            public float RestAngle;          // the game's own spotAngle
            public bool WroteAngle;          // we changed spotAngle, restore owed
        }

        private readonly Dictionary<FlashlightController, FlashlightState> flashlightStates =
            new Dictionary<FlashlightController, FlashlightState>();

        // ============================================================
        // VALUABLES
        // ============================================================

        private bool valuableNoDamage;
        private float valuablePriceMultiplier = 1f;

        // Price x gear settings: limit the multiplier to items that lie in a
        // cart, and skip cheap items below a value threshold.
        private bool priceOnlyCart;
        private float priceMinValue;
        private bool priceDrawerOpen;
        private float priceDrawerT;
        private float priceGearHover;

        // ============================================================
        // COLLECTION / TRUCK / COSMETICS ESP
        // ============================================================

        private bool espExtractionPoints;
        private bool espTruck;
        private bool espCosmeticBoxes;
        private bool espShopKeycard;

        // Snaplines: soft gradient lines from the bottom centre of the screen
        // to the target. ItemSnaplines lives with the ESP design state.
        private bool espPlayerSnaplines;
        private bool espMonsterSnaplines;
        private bool espMonsterBox;
        private bool espMonsterRing;
        private bool espMonsterHealth;
        private bool espPlayerHealth;

        private static FieldInfo extractionPointListField;
        private static FieldInfo cosmeticWorldObjectsField;
        private static FieldInfo roundDirectorExtractionField;

        // ============================================================
        // EXTRACTION POINTS AUTO
        // ============================================================

        private bool autoDiscoverExtractionPoints;
        private bool autoCompleteExtractionPoints;
        private float extractionAutoTimer;
        private readonly List<ExtractionPoint> discoveredExtractionPoints = new List<ExtractionPoint>(16);
        private int lastExtractionPointCount = -1;

        // ============================================================
        // WEAPONS
        // ============================================================

        private bool maxWeaponBattery;
        private bool weaponLaser;
        private bool gunRapidFire;
        private float gunRapidFireCooldown = 0.05f;
        private bool gunHoldFire;
        private bool gunExtraBullets;
        private int gunBulletCount = 3;
        private bool gunSilentShots;
        private bool gunNoMisfire;
        private bool gunNoRecoil;
        private bool gunNoEffects;

        // Rapid Fire gear drawer (SELF -> WEAPONS): the same sliding in-menu
        // drawer every other gear uses. Holds "Hold to Fire" and the fire-rate
        // slider that used to live in a separate popup window.
        private bool rapidFireDrawerOpen;
        private float rapidFireDrawerT;
        private float rapidGearHover;

        // ============================================================
        // DAMAGE MULTIPLIER
        // ============================================================

        private bool damageMultiplierEnabled;
        private float damageMultiplierValue = 2f;

        // ============================================================
        // ITEM SPAWN
        // ============================================================

        private int selectedItemSpawnIndex;
        private sealed class ItemSpawnCatalogRecord
        {
            public Item Item;
            public string Label;
            public string ResourcePath;
            public string SearchText;
            public bool HasLocalPrefab;
        }

        private readonly List<object> itemSpawnEntries = new List<object>(256);
        private readonly List<string> itemSpawnLabels = new List<string>(256);
        private readonly List<ItemSpawnCatalogRecord> itemSpawnCatalogRecords =
            new List<ItemSpawnCatalogRecord>(256);
        private static FieldInfo statsItemDictionaryField;
        private Vector2 itemSpawnScroll;
        private bool itemCatalogInitialized;
        private bool itemSpawnSortDescending;
        private GUIStyle itemSpawnPathStyle;

        // ============================================================
        // VALUABLE SPAWNER
        // ============================================================

        private int selectedValuableIndex;
        private bool valuableCatalogInitialized;
        private readonly List<PrefabRef> valuableSpawnEntries = new List<PrefabRef>(64);
        private readonly List<string> valuableSpawnLabels = new List<string>(64);
        private Vector2 valuableSpawnScroll;
        private string itemSpawnSearch = "";
        private string valuableSpawnSearch = "";
        private string enemySpawnSearch = "";
        private readonly List<int> spawnFilterBuffer = new List<int>(128);
        private GUIStyle spawnSearchHintStyle;
        private GUIStyle spawnSearchCountStyle;
        private Texture2D spawnSearchIcon;

        // Live 3D preview rendered from the game's own item / valuable / cosmetic prefabs.
        // It is isolated on a private layer and never used by the real spawn path.
        //
        // Centering: the cloned prefab hangs under spawnPreviewPivot and the model is
        // shifted inside that pivot until its combined renderer bounds are centred on
        // SpawnPreviewWorldOrigin. Rotation and fit-scaling are applied to the pivot
        // alone, so the pivot origin (the bounds centre) stays exactly on the camera
        // axis at every rotation angle. Previously the model was rotated around its
        // own prefab pivot, which is rarely the mesh centre, so items visibly orbited
        // away from the middle of the frame while spinning.
        private const int SpawnPreviewLayer = 31;
        private const int SpawnPreviewTextureWidth = 512;
        private const int SpawnPreviewTextureHeight = 384;
        private const float SpawnPreviewCameraFov = 30f;
        private const float SpawnPreviewCameraDistance = 3.4f;
        // Bounding-sphere diameter may occupy at most this share of the limiting
        // frame dimension. A sphere bound fits from every rotation angle, so the
        // item never clips while turning and never overflows after a 90-degree turn.
        private const float SpawnPreviewFrameOccupancy = 0.78f;
        // Silhouette calibration (see CalibrateSpawnPreviewSilhouette): the 3D
        // bounds centre is only an approximation of the visible centre, because
        // bounds include invisible/helper renderers and the perspective camera
        // magnifies the far/near extents unevenly. The rendered picture itself
        // is measured and centred, with a hard cap on how far it may shift a model.
        private static readonly float[] SpawnPreviewCalibrationYaws = { 0f, 90f, 180f, 270f };
        private const float SpawnPreviewSilhouetteMaxOccupancy = 0.86f;
        private const float SpawnPreviewSilhouetteTargetOccupancy = 0.84f;
        private const float SpawnPreviewMaxCenterShiftWorld = 0.75f;
        private static readonly Vector3 SpawnPreviewWorldOrigin = new Vector3(50000f, 50000f, 50000f);
        private static readonly Vector3 SpawnPreviewCameraDirection =
            new Vector3(0.45f, 0.32f, 1f).normalized;
        private static readonly Color SpawnPreviewBackgroundColor = new Color(0.045f, 0.058f, 0.075f, 1f);
        private GameObject spawnPreviewRoot;
        private GameObject spawnPreviewModelObject;
        private Transform spawnPreviewModel;
        private Transform spawnPreviewPivot;
        private Camera spawnPreviewCamera;
        private Light spawnPreviewKeyLight;
        private Light spawnPreviewFillLight;
        private RenderTexture spawnPreviewTexture;
        private object spawnPreviewSelectionSource;
        private int spawnPreviewSelectionSection = -1;
        private bool spawnPreviewSelectionDirty = true;
        private float spawnPreviewRotation;
        private float spawnPreviewReadyTime;
        private string spawnPreviewName = "Select an entry";
        private string spawnPreviewKind = "GAME ASSET";
        private string spawnPreviewStatus = "Select an entry to see its in-game model.";
        private string spawnPreviewUnavailableReason = "Select an entry to see its live preview.";
        private GUIStyle spawnPreviewUnavailableTitleStyle;
        private GUIStyle spawnPreviewUnavailableReasonStyle;
        private bool spawnPreviewHasModel;

        // Spawn browser state: one compact catalog view with stable source indices.
        private const int SpawnSectionItems = 0;
        private const int SpawnSectionValuables = 1;
        private const int SpawnSectionCosmeticBoxes = 2;
        private int spawnActiveSection = SpawnSectionItems;
        private bool spawnSortDescending;
        // Filtered and sorted rows of one spawn catalog. Rebuilt only when the catalog,
        // the search text or the sort order changes, not on every GUI event.
        private sealed class SpawnRowIndex
        {
            public readonly List<int> Rows = new List<int>(256);
            private int version = -1;
            private string filter;
            private bool descending;

            // Hovered row: once it is scrolled out of view it is no longer drawn, so its
            // highlight has to be told to fade out.
            public int HoverRow = -1;
            public int HoverId;
            public Rect HoverRect;

            /// <summary>Returns true when the rows have to be collected again.</summary>
            public bool Begin(int catalogVersion, string search, bool sortDescending)
            {
                if (version == catalogVersion && descending == sortDescending &&
                    string.Equals(filter, search, StringComparison.Ordinal))
                    return false;

                version = catalogVersion;
                filter = search;
                descending = sortDescending;
                Rows.Clear();
                return true;
            }
        }

        private readonly SpawnRowIndex itemRecordRows = new SpawnRowIndex();
        private readonly SpawnRowIndex itemLabelRows = new SpawnRowIndex();
        private readonly SpawnRowIndex valuableRows = new SpawnRowIndex();

        // Incremented whenever the item or valuable catalog is rebuilt.
        private int spawnCatalogVersion;

        // ============================================================
        // COSMETIC BOX SPAWNER
        // ============================================================

        private int selectedCosmeticBoxIndex;
        private static readonly string[] cosmeticBoxLabels =
        {
            "Common",
            "Uncommon",
            "Rare",
            "Ultra Rare"
        };

        // ============================================================
        // COSMETIC CATALOG / MANAGER
        // ============================================================

        private sealed class CosmeticCatalogEntry
        {
            public int Id;
            public object Asset;
            public string Name;
            public string Category;
            public string Type;
            public int TypeValue;
            public int Rarity;
        }

        private readonly List<CosmeticCatalogEntry> cosmeticCatalogEntries =
            new List<CosmeticCatalogEntry>(640);

        private readonly List<CosmeticCatalogEntry> cosmeticAllCatalogEntries =
            new List<CosmeticCatalogEntry>(640);

        // Render only one rarity by default so opening Cosmetics does not
        // instantiate hundreds of textures at once. ALL is still available
        // as an explicit filter when the user really wants the full catalog.
        private int cosmeticRarityFilter = 1;

        private static readonly string[] cosmeticRarityFilterLabels =
        {
            "ALL",
            "COMMON",
            "UNCOMMON",
            "RARE",
            "ULTRA RARE"
        };

        private readonly Dictionary<int, Texture2D> cosmeticIconCache =
            new Dictionary<int, Texture2D>();

        private readonly HashSet<int> cosmeticIconMissing =
            new HashSet<int>();

        private float cosmeticCatalogTimer;

        // ============================================================
        // MONEY CONTROLS
        // ============================================================

        private string addMoneyInput = "1000";
        private string removeMoneyInput = "1000";

        // Economy Command Deck state (unified balance input + Add / Remove / Set mode).
        private const int EconomyMoneyModeAdd = 0;
        private const int EconomyMoneyModeRemove = 1;
        private const int EconomyMoneyModeSet = 2;
        private static readonly string[] economyMoneyModeLabels = { "Add", "Remove", "Set" };
        private int economyMoneyMode = EconomyMoneyModeAdd;
        private string economyMoneyInput = "1000";

        private GUIStyle economyHeroStyle;
        private GUIStyle economyRightValueStyle;
        private GUIStyle economyCaptionStyle;
        private GUIStyle economySegmentStyle;
        private GUIStyle economyCenteredFieldStyle;
        private readonly GUIContent economyTempContent = new GUIContent();

        // ============================================================
        // TAX TOKEN CONTROLS
        // ============================================================

        private string taxTokenAmountInput = "1";
        private static readonly string[] taxTokenLabels =
        {
            "Common",
            "Uncommon",
            "Rare",
            "Ultra Rare"
        };


        // ============================================================
        // FREE SHOP
        // ============================================================

        private bool freeShop;
        private bool shopBuyWithoutFunds;
        private bool fastTokenSpend;

        // "Spend All Tokens" (gear of Fast Token Spend): every Tax Token is
        // spent through the machine's own reward logic, split into three small
        // batches over 1.7 seconds so a large pile never freezes the game.
        private bool tokenDrawerOpen;
        private float tokenDrawerT;
        private float tokenGearHover;
        private bool tokenSpendAllActive;
        private int tokenSpendAllTotal;
        private int tokenSpendAllDone;
        private float tokenSpendAllNextAt;


        // ============================================================
        // LEVEL / MAP FILTER
        // ============================================================
        // Inline editor for the "Levels Completed" value (click the number to edit).
        private bool completedLevelsEditing;
        private string completedLevelsEditText = "";
        private const string CompletedLevelsFieldName = "iwLevelCompletedField";
        // R.E.P.O. has no fixed final level. Keep a high practical UI cap and avoid int.MaxValue overflow.
        private const int MaxCompletedLevels = 250;
        private int requestedCompletedLevels;
        private bool completedLevelsInitialized;
        private int requestedMoonLevel;
        private bool moonLevelInitialized;
        private bool mapFilterEnabled;
        private int selectedMapIndex;
        private readonly HashSet<int> bannedMapIndexes = new HashSet<int>();
        private readonly List<object> levelEntries = new List<object>(64);
        private readonly List<string> levelLabels = new List<string>(64);
        private float levelCatalogTimer;
        private Vector2 levelHorizontalScroll;
        // Widths are measured once per distinct label to keep IMGUI allocation-light.
        private readonly List<float> levelButtonWidths = new List<float>(64);
        private readonly Dictionary<string, float> levelButtonWidthCache =
            new Dictionary<string, float>(StringComparer.Ordinal);

        // ============================================================
        // SPAWN / HOST CACHE
        // ============================================================

        private float featureTickTimer;
        private float hostRefreshTimer;
        private float upgradeAutoTimer;
        private bool cachedHostOrSolo;
        private bool hostCacheReady;
        private PlayerAvatar localPlayer;
        private string localSteamId = string.Empty;
        private static FieldInfo playerIsLocalField;
        private static readonly Dictionary<string, FieldInfo> InternalFieldCache =
            new Dictionary<string, FieldInfo>(StringComparer.Ordinal);

        internal static FieldInfo GetCachedField(Type type, string name)
        {
            if (type == null || string.IsNullOrEmpty(name))
                return null;

            string key = type.FullName + "::" + name;
            FieldInfo f;

            if (InternalFieldCache.TryGetValue(key, out f))
                return f;

            f = FindInstanceFieldInHierarchy(type, name);
            InternalFieldCache[key] = f;
            return f;
        }

        // ============================================================
        // TAB DEFINITIONS
        // ============================================================

        private const int TAB_SELF = 0;
        private const int TAB_UPGRADES = 1;
        private const int TAB_MOVEMENT = 2;
        private const int TAB_PLAYER = 3;
        private const int TAB_ESP = 4;
        private const int TAB_OVERVIEW = 5;
        // Id 6 is intentionally unused: the former World tab now lives inside the Level tab.
        private const int TAB_SPAWN = 7;
        private const int TAB_ENEMIES = 8;
        private const int TAB_ECONOMY = 9;
        private const int TAB_LEVEL = 10;
        private const int TAB_COSMETICS = 11;
        private const int TAB_SETTINGS = 12;
        private const int TAB_COLLECTORS = 13;
        private const int TAB_SPOOFING = 14;
        private const int TAB_LOBBY = 15;
        private const int TAB_VISUALIZER = 16;

        private struct TabDefinition
        {
            public int Id;
            public string Category;
            public string Title;

            public TabDefinition(int id, string category, string title)
            {
                Id = id;
                Category = category;
                Title = title;
            }
        }

        private static readonly TabDefinition[] sidebarTabs =
        {
            new TabDefinition(TAB_SELF,     "SELF",    "Self"),
            new TabDefinition(TAB_UPGRADES, "SELF",    "Upgrades"),
            new TabDefinition(TAB_MOVEMENT, "SELF",    "Movement"),

            new TabDefinition(TAB_PLAYER,   "LOBBY",   "Players"),
            new TabDefinition(TAB_SPOOFING, "LOBBY",   "Spoofing"),
            new TabDefinition(TAB_LOBBY,    "LOBBY",   "Lobby"),

            new TabDefinition(TAB_ESP,      "VISUAL",  "ESP"),
            new TabDefinition(TAB_VISUALIZER, "VISUAL",  "Visualizer"),
            new TabDefinition(TAB_OVERVIEW, "VISUAL",  "Overview"),

            new TabDefinition(TAB_SPAWN,    "WORLD",   "Spawn"),
            new TabDefinition(TAB_ENEMIES,  "WORLD",   "Enemies"),
            new TabDefinition(TAB_ECONOMY,  "WORLD",   "Economy"),
            new TabDefinition(TAB_COLLECTORS, "WORLD", "Collectors"),
            new TabDefinition(TAB_LEVEL,    "WORLD",   "Level"),

            new TabDefinition(TAB_COSMETICS, "MISC",   "Cosmetics"),
            new TabDefinition(TAB_SETTINGS, "MISC",    "Settings")
        };

        private sealed class UpgradeEntry
        {
            public readonly string Label;
            public readonly string ButtonLabel;
            public readonly int Id;

            public UpgradeEntry(int id, string label)
            {
                Id = id;
                Label = label;
                ButtonLabel = "+1 " + label;
            }
        }

        private static readonly UpgradeEntry[] upgradeEntries =
        {
            new UpgradeEntry(0, "Health"),
            new UpgradeEntry(1, "Energy"),
            new UpgradeEntry(2, "Extra Jump"),
            new UpgradeEntry(3, "Map Player Count"),
            new UpgradeEntry(4, "Tumble Launch"),
            new UpgradeEntry(5, "Tumble Climb"),
            new UpgradeEntry(6, "Death Head Battery"),
            new UpgradeEntry(7, "Tumble Wings"),
            new UpgradeEntry(8, "Sprint Speed"),
            new UpgradeEntry(9, "Crouch Rest"),
            new UpgradeEntry(10, "Grab Strength"),
            new UpgradeEntry(11, "Throw Strength"),
            new UpgradeEntry(12, "Grab Range")
        };

        // ============================================================
        // LIFECYCLE
        // ============================================================

        // Logs once at startup which reflected game members no longer exist. Members that the
        // code reads by name fail silently after a game update; this makes it visible at once.
        private static void LogGameCompatReport()
        {
            try
            {
                System.Text.StringBuilder missing = new System.Text.StringBuilder();
                Action<Type, string[]> check = (type, names) =>
                {
                    if (type == null) return;
                    for (int i = 0; i < names.Length; i++)
                    {
                        if (InsightwareReflectionCache.MemberDeclaredWalk(type, names[i]) == null)
                            missing.Append("\n  ").Append(type.Name).Append('.').Append(names[i]);
                    }
                };

                check(typeof(EnemyParent), new[] { "Enemy", "enemyName" });
                check(typeof(PlayerAvatar), new[] { "deadSet", "tumble", "playerName" });
                check(typeof(FlashlightController), new[] { "baseIntensity" });
                check(typeof(SpectateCamera), new[] { "headEnergy", "headEnergyEnough" });
                check(typeof(MetaManager), new[] { "cosmeticAssets", "cosmeticTypeAssets", "cosmeticUnlocks", "cosmeticEquipped", "cosmeticHistory" });
                check(typeof(RoundDirector), new[] { "extractionPointList" });
                check(typeof(ValuableObject), new[] { "dollarValueCurrent", "dollarValueOriginal" });
                check(typeof(ItemUpgrade), new[] { "itemToggle", "itemAttributes", "isPlayerUpgrade", "upgradeDone" });

                if (missing.Length > 0)
                    UnityEngine.Debug.LogWarning("[GameCompat] members not found (game update?):" + missing);
                else
                    UnityEngine.Debug.Log("[GameCompat] all reflected members found.");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[GameCompat] check failed: " + ex.Message);
            }
        }

        // A second copy of this component can exist even when it was loaded from
        // another assembly: static Instance fields are not shared between DLLs.
        // Keep the first active scene instance and prevent every other copy from
        // running its own OnGUI pass.
        private bool TryFindEarlierMainController(out MonoBehaviour existingController)
        {
            existingController = null;

            MonoBehaviour[] allBehaviours = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            int thisId = GetInstanceID();
            string controllerTypeName = typeof(MainController).FullName;

            for (int i = 0; i < allBehaviours.Length; i++)
            {
                MonoBehaviour candidate = allBehaviours[i];
                if (candidate == null || candidate == this)
                    continue;

                Type candidateType = candidate.GetType();
                if (candidateType == null || candidateType.FullName != controllerTypeName)
                    continue;

                GameObject candidateObject = candidate.gameObject;
                if (candidateObject == null || !candidateObject.activeInHierarchy || !candidate.enabled)
                    continue;

                // Ignore prefab/assets outside a loaded scene.
                if (!candidateObject.scene.IsValid())
                    continue;

                // Pick a stable winner independently of Awake invocation order.
                if (candidate.GetInstanceID() < thisId)
                {
                    existingController = candidate;
                    return true;
                }
            }

            return false;
        }

        // ============================================================
        // STARTUP LOADING SCREEN (liquid) + MENU WARM-UP
        // ============================================================
        // Opening the menu used to build every surface texture, icon set and
        // the glass capture path on the spot, which showed up as a
        // micro-freeze on the first menu / tab open. The card below runs that
        // work as labelled steps at startup so the UI is already warm.
        private bool loadingScreenStarted;
        private bool loadingStepsFinished;
        private bool loadingGlassPrimed;
        private int loadingStepIndex;
        private int loadingLastStepFrame = -1;
        private float loadingAlpha = 1f;
        private float loadingStartReal;
        private float loadingGlassWarmupStart;
        private string loadingCurrentLabel = "";
        private string[] loadingStepLabels;
        private Action[] loadingStepActions;
        private Texture2D loadingCardTexture;
        private Texture2D loadingTrackTexture;
        private Texture2D loadingFillTexture;
        private GUIStyle loadingTitleStyle;
        private GUIStyle loadingCaptionStyle;
        private GUIStyle loadingPercentStyle;

        // The card stays at 100% long enough to be read, then fades out.
        private const float LoadingMinDuration = 1.8f;
        private const float LoadingFadeDuration = 0.45f;

        // Bounded wait for the first liquid-glass capture at boot.
        private const float GlassWarmupTimeout = 12f;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning(
                    "[IW] Duplicate MainController disabled. ID: " + GetInstanceID()
                );
                enabled = false;
                return;
            }

            MonoBehaviour existingController;
            if (TryFindEarlierMainController(out existingController))
            {
                Debug.LogWarning(
                    "[IW] Cross-assembly duplicate MainController disabled. ID: " +
                    GetInstanceID() + "; existing ID: " + existingController.GetInstanceID() +
                    "; existing assembly: " + existingController.GetType().Assembly.FullName
                );
                enabled = false;
                return;
            }

            LogGameCompatReport();
            Instance = this;
            authorization = AutentifGIT.Attach(gameObject);
            authorization.Initialize();
            showMenu = false;
            menuTargetVisible = false;
            Anim.Reset();
            Anim.SetMenuTarget(false);
            activeTab = TAB_SELF;

            // Before anything saved is read: the values are still the defaults here.
            RegisterConfigSettings();

            // Saved colour scheme and sidebar collapse state (SidebarRail.cs).
            UIThemeStyleRender.LoadSavedScheme();
            LoadRailPref();
            featureTickTimer = 0f;
            hostRefreshTimer = 0f;
            playerRefreshTimer = 0f;
            enemyCatalogTimer = 0f;
            levelCatalogTimer = 0f;
            extractionAutoTimer = 0f;

            InitializeNoclipPatches();

            StartLoadingScreen();
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            UpdateLiquidGlassBlur();
            Anim.Tick(dt);
            ExtrasTick(dt);

            // Startup loading card: feature updates stay blocked until the
            // warm-up steps finish, the card holds at 100% and fades out.
            // Steps themselves advance from OnGUI (GUI.skin context).
            if (TickLoadingScreen(dt))
                return;


            if (!menuTargetVisible && showMenu)
            {
                // Use a dedicated, short closing timer instead of the slower
                // general-purpose menu tween from Anim.cs.
                menuCloseProgress = Mathf.MoveTowards(
                    menuCloseProgress,
                    0f,
                    dt / MenuCloseDuration
                );

                if (menuCloseProgress <= 0.001f)
                {
                    showMenu = false;
                    UIThemeStyleRender.NotifyWindowClosed();
                    RestoreCursorState();
                }
            }

            // Before the license check, so the island can fade out when access is revoked.
            IslandTick(dt);

            // Gear drawers: same eased approach as the Island gear, so every
            // expansion and every gear turn stays smooth and frame-rate
            // independent.
            float fovDt = Mathf.Clamp(dt, 0f, 0.05f);
            fovDrawerT = Approach(fovDrawerT, fovDrawerOpen ? 1f : 0f, 11f, fovDt);
            visionDrawerT = Approach(visionDrawerT, visionDrawerOpen ? 1f : 0f, 11f, fovDt);
            fullbrightDrawerT = Approach(fullbrightDrawerT, fullbrightDrawerOpen ? 1f : 0f, 11f, fovDt);
            flashlightIntensityDrawerT = Approach(flashlightIntensityDrawerT, flashlightIntensityDrawerOpen ? 1f : 0f, 11f, fovDt);
            flashlightAngleDrawerT = Approach(flashlightAngleDrawerT, flashlightAngleDrawerOpen ? 1f : 0f, 11f, fovDt);
            flashlightCrawlDrawerT = Approach(flashlightCrawlDrawerT, flashlightCrawlDrawerOpen ? 1f : 0f, 11f, fovDt);
            priceDrawerT = Approach(priceDrawerT, priceDrawerOpen ? 1f : 0f, 11f, fovDt);
            tokenDrawerT = Approach(tokenDrawerT, tokenDrawerOpen ? 1f : 0f, 11f, fovDt);
            rapidFireDrawerT = Approach(rapidFireDrawerT, rapidFireDrawerOpen ? 1f : 0f, 11f, fovDt);

            if (HotkeyAllowed(bindMenuKey) && Input.GetKeyDown(bindMenuKey))
            {
                SetMenuVisible(!menuTargetVisible);
                return;
            }

            // Do not run menu-controlled features until the license is authorized,
            // the mandatory loader nickname is present, and SCC latched the Core
            // capability (admin bans deny it separately).
            bool missingNickname = authorization == null || !authorization.HasValidNickname;
            if (missingNickname && authorization != null)
                authorization.EnforceNicknameBlock("controller_missing_nickname");

            if (authorization == null || !authorization.IsAuthorized || missingNickname ||
                !Sentinel_Cicada_Cerbe.SCC.GroupAllowed(SccGroup.Core))
            {
                if (showMenu || menuTargetVisible)
                    SetMenuVisible(false);

                CleanupSpawnPreview();
                SceneObjectsRelease();
                ReleaseVisionVolumes();
                ReleaseChamsAnimated(true);
                ResetMapView();

                // Revocation must stop all active and Harmony-driven features, not just hide the menu.
                DisableLicensedFeatures();
                DisableNoclip(false);
                RestoreContinuousFeatures();
                espMonsters = false;
                espItems = false;
                espPlayers = false;
                espExtractionPoints = false;
                espTruck = false;
                espCosmeticBoxes = false;
                espShopKeycard = false;
                espDeadHeads = false;
                thirdPersonEnabled = false;
                freeCameraEnabled = false;
                ReleaseCameraModes();
                visualizerCartHud = false;
                sessionStatsEnabled = false;
                return;
            }

            ConfigsTick();
            SceneObjectsTick();

            if (showMenu && activeTab == TAB_SPAWN)
                UpdateSpawnPreview(dt);
            else if (spawnPreviewRoot != null || spawnPreviewCamera != null || spawnPreviewTexture != null)
                CleanupSpawnPreview();

            NameSpoofTick();
            TickSpendAllTokens();
            ShopKeycardTick();
            UpdateVisualizerTracking(dt);
            MenuBrandTick();

            if (HotkeyAllowed(bindNoclipKey) && Input.GetKeyDown(bindNoclipKey))
                SetNoclipEnabled(!noclipEnabled);

            if (noclipEnabled)
                NoclipUpdate();

            CameraModesTick();

            if (showMenu)
            {
                // The native cursor stays hidden while the menu is visible;
                // DrawCustomCursor renders the replacement from Cursor.cs.
                Cursor.visible = false;
                Cursor.lockState = CursorLockMode.None;
            }

            RefreshLocalPlayer(false);
            RefreshHostState(false);

            EnemyControlTick();

            if (espItems)
            {
                itemEspScanTimer -= Time.unscaledDeltaTime;

                if (itemEspScanTimer <= 0f)
                {
                    itemEspScanTimer = 0.50f;
                    RefreshItemEspTargets();
                }
            }
            else if (itemEspTargets.Count > 0)
            {
                itemEspScanTimer = 0f;
                ClearItemEspCaches();
            }

            if (espPlayers || playerChams ||
                (showMenu && (activeTab == TAB_OVERVIEW ||
                              activeTab == TAB_PLAYER ||
                              activeTab == TAB_ESP ||
                              activeTab == TAB_ECONOMY)))
            {
                playerRefreshTimer -= Time.unscaledDeltaTime;

                if (playerRefreshTimer <= 0f)
                {
                    playerRefreshTimer = 0.50f;
                    RefreshPlayers();
                }
            }

            if (showMenu && activeTab == TAB_SELF)
            {
                medkitRefreshTimer -= Time.unscaledDeltaTime;

                if (medkitRefreshTimer <= 0f)
                {
                    medkitRefreshTimer = 0.75f;
                    RefreshMedkitList();
                }
            }

            if (activeTab == TAB_ENEMIES)
            {
                enemyCatalogTimer -= Time.unscaledDeltaTime;

                if (enemyCatalogTimer <= 0f)
                {
                    enemyCatalogTimer = 1.0f;
                    RefreshEnemySpawnCatalog();
                }
            }


            if (activeTab == TAB_LEVEL)
            {
                levelCatalogTimer -= Time.unscaledDeltaTime;

                if (levelCatalogTimer <= 0f)
                {
                    levelCatalogTimer = 1.5f;
                    RefreshLevelCatalog();
                }
            }

            if (autoDiscoverExtractionPoints || autoCompleteExtractionPoints)
            {
                extractionAutoTimer -= Time.unscaledDeltaTime;

                if (extractionAutoTimer <= 0f)
                {
                    extractionAutoTimer = 2.0f;
                    ProcessExtractionPoints();
                }
            }

            bool continuous =
                invincible ||
                unlimitedGrabDistance ||
                highStrength ||
                noOverload ||
                enemyNoAggro ||
                infiniteDeadHeadBattery ||
                betterVision ||
                fullbright ||
                customFov ||
                playerChams ||
                monsterChams ||
                itemChams ||
                mapViewOutside ||
                flashlightIntensityEnabled ||
                flashlightAngleEnabled ||
                flashlightCrawl;

            if (!continuous)
            {
                if (cameraStateCaptured)
                    RestoreCameraState();

                if (flashlightStates.Count > 0)
                    CleanupFlashlights();

                return;
            }

            featureTickTimer -= Time.unscaledDeltaTime;

            if (featureTickTimer > 0f)
                return;

            featureTickTimer = 0.05f;

            RefreshLocalPlayer(false);
            RefreshHostState(false);
            ApplyContinuousFeatures();
        }

        private void DisableLicensedFeatures()
        {
            // Clear feature flags read by Harmony patches. Without this, toggles
            // that were enabled before revocation can keep running after the UI closes.
            invincible = false;
            infiniteStamina = false;
            infiniteJumps = false;
            antiKnockback = false;
            noTumble = false;
            noFallDamage = false;
            walkSpeedMultiplier = 1f;
            crouchSpeedMultiplier = 1f;
            sprintSpeedMultiplier = 1f;
            jumpForceMultiplier = 1f;
            gravityMultiplier = 1f;

            unlimitedGrabDistance = false;
            highStrength = false;
            noOverload = false;
            enemyNoHoldTime = false;
            enemyNoAggro = false;
            enemyFreezeAll = false;
            enemyStunAll = false;
            enemyNoRespawn = false;

            espMonsters = false;
            espPlayers = false;
            espItems = false;
            espExtractionPoints = false;
            espTruck = false;
            espCosmeticBoxes = false;
            espShopKeycard = false;
            espDeadHeads = false;
            thirdPersonEnabled = false;
            freeCameraEnabled = false;
            ReleaseCameraModes();
            DisableWorldVisuals();
            DisableLevelGeneration();
            playerChams = false;
            monsterChams = false;
            itemChams = false;

            betterVision = false;
            fullbright = false;
            RestoreFullbright();
            customFov = false;
            infiniteDeadHeadBattery = false;
            flashlightIntensityEnabled = false;
            flashlightAngleEnabled = false;
            flashlightCrawl = false;

            valuableNoDamage = false;
            valuablePriceMultiplier = 1f;
            autoDiscoverExtractionPoints = false;
            autoCompleteExtractionPoints = false;
            maxWeaponBattery = false;
            weaponLaser = false;
            gunRapidFire = false;
            gunHoldFire = false;
            gunExtraBullets = false;
            gunSilentShots = false;
            gunNoMisfire = false;
            gunNoRecoil = false;
            gunNoEffects = false;
            damageMultiplierEnabled = false;
            freeShop = false;
            shopBuyWithoutFunds = false;
            fastTokenSpend = false;
            mapFilterEnabled = false;

            CleanupPlayerChams();
            CleanupWorldChams();
            if (cameraStateCaptured)
                RestoreCameraState();
            if (flashlightStates.Count > 0)
                CleanupFlashlights();
        }

        private void LateUpdate()
        {
            if (noclipEnabled)
                NoclipLateUpdate();

            // Outside the map everything is drawn, inside it the distance is limited.
            RefreshRenderPose();
            UpdateMapView();

            // The game camera can overwrite fieldOfView during its own Update/LateUpdate.
            // Re-apply our camera settings immediately before rendering so the Overview
            // FOV control remains effective every frame.
            if (customFov || betterVision || fullbright || playerChams ||
                monsterChams || itemChams || mapViewOutside)
                ApplyCameraFeatures();

            // Flashlight intensity / angle: the game's FlashlightController.Update
            // rewrites spotlight.intensity EVERY frame, so these settings must be
            // applied here, in LateUpdate - after every Update - or they are
            // overwritten again before the frame renders (the reason Adjust
            // Intensity appeared to do nothing at all).
            ApplyFlashlightSettings();

            // Re-record chams after the game has animated characters this frame.
            if (playerChams || monsterChams || itemChams)
            {
                Camera camera = GetEspCamera();
                if (camera != null)
                    SetCameraBasis(camera, renderCameraPosition, renderCameraRotation);
            }
            UpdatePlayerChams();
            UpdateWorldChams();

            if (Time.frameCount % 30 == 0)
                ReleaseChamsAnimated(false);
        }

        // The license label changes at most once a minute, but the header asks for it on
        // every GUI event: keep the last translation instead of repeating 28 replacements.
        private static string expiryLabelSource;
        private static string expiryLabelTranslated;
        private static readonly GUIContent expiryChipContent = new GUIContent();
        private static string expiryChipMeasuredText;
        private static float expiryChipMeasuredWidth;
        private static int expiryChipMeasuredTheme = -1;

        private static float MeasureExpiryChipWidth(string text, GUIStyle style)
        {
            if (style == null || string.IsNullOrEmpty(text))
                return 260f;

            int tv = UIThemeStyleRender.ThemeVersion;
            if (expiryChipMeasuredTheme != tv ||
                !string.Equals(text, expiryChipMeasuredText, StringComparison.Ordinal))
            {
                expiryChipContent.text = text;
                expiryChipMeasuredWidth = Mathf.Ceil(style.CalcSize(expiryChipContent).x);
                expiryChipMeasuredText = text;
                expiryChipMeasuredTheme = tv;
            }

            return expiryChipMeasuredWidth;
        }

        private static string TranslateExpiryLabel(string label)
        {
            if (string.IsNullOrEmpty(label))
                return label;

            if (expiryLabelTranslated == null ||
                !string.Equals(label, expiryLabelSource, StringComparison.Ordinal))
            {
                expiryLabelTranslated = TranslateExpiryLabelUncached(label);
                expiryLabelSource = label;
            }

            return expiryLabelTranslated;
        }

        // Known Russian license-expiry wording and its English counterpart, in replacement order.
        private static readonly string[,] ExpiryLabelReplacements =
            {
                { "Срок действия ключа", "Key validity" },
                { "Действительность ключа", "Key validity" },
                { "Ключ действителен до", "Key valid until" },
                { "Ключ действителен", "Key valid" },
                { "Действителен до", "Valid until" },
                { "Действительна до", "Valid until" },
                { "Истекает через", "Expires in" },
                { "Осталось", "Remaining" },
                { "Бессрочный", "Lifetime" },
                { "бессрочный", "Lifetime" },
                { "Неограниченно", "Unlimited" },
                { "неограниченно", "Unlimited" },
                { "дней", "days" },
                { "Дней", "days" },
                { "день", "day" },
                { "День", "day" },
                { "дня", "days" },
                { "Дня", "days" },
                { "часов", "hours" },
                { "Часов", "hours" },
                { "час", "hour" },
                { "Час", "hour" },
                { "минут", "minutes" },
                { "Минут", "minutes" },
                { "минуты", "minutes" },
                { "Минуты", "minutes" },
                { "минута", "minute" },
                { "Минута", "minute" }
            };

        private static string TranslateExpiryLabelUncached(string label)
        {
            // Translate the wording while preserving the actual date, duration,
            // and values returned by authorization.
            string translated = label;
            for (int i = 0; i < ExpiryLabelReplacements.GetLength(0); i++)
                translated = translated.Replace(ExpiryLabelReplacements[i, 0], ExpiryLabelReplacements[i, 1]);

            return translated;
        }

        private void OnGUI()
        {
            // This gate also covers duplicates created by a second assembly copy.
            if (Instance != this)
                return;

            // A controller can be injected after another assembly's controller has
            // completed Awake. Validate once on the first GUI event, then let the
            // lowest instance ID own the single IMGUI window without per-frame scans.
            if (!guiDuplicateScanDone)
            {
                guiDuplicateScanDone = true;
                MonoBehaviour earlierController;
                guiDuplicateFound = TryFindEarlierMainController(out earlierController);
                if (guiDuplicateFound)
                {
                    Debug.LogWarning(
                        "[IW] Duplicate MainController detected during OnGUI; this menu pass was suppressed. ID: " +
                        GetInstanceID() + "; existing ID: " + earlierController.GetInstanceID() +
                        "; assembly: " + earlierController.GetType().Assembly.FullName
                    );
                    enabled = false;
                }
            }

            if (guiDuplicateFound)
                return;

            GUI.depth = -10000;
            Event current = Event.current;

            // Colour-scheme changes are applied here, before any style is touched in this event.
            ApplyPendingTheme();

            // Warm-up steps build GUIStyles, which need the GUI.skin context
            // that only OnGUI provides; they run one step per frame.
            RunLoadingSteps();

            if (showMenu ||
                espMonsters ||
                espItems ||
                espPlayers ||
                espExtractionPoints ||
                espTruck ||
                espCosmeticBoxes ||
                espShopKeycard ||
                espDeadHeads ||
                visualizerCartHud ||
                sessionStatsEnabled)
            {
                EnsureStyles();
            }

            if (current != null && current.type == EventType.Repaint)
            {
                InvalidateCameraBasis();

                // Nothing below may appear inside the menu windows.
                OpenEspMask();

                if (showWatermark)
                {
                    Rect box = Watermarkss.WmBox;
                    box.width += 2f;
                    box.height += 3f;
                    box.x -= 1f;
                    for (int i = 0, parts = EspMask.Split(box); i < parts; i++)
                    {
                        EspMask.Enter(i);
                        Watermarkss.DrawProfessionalWatermark(watermarkOpacity);
                        EspMask.Leave();
                    }
                }

                if (espMonsters)
                {
                    EnsureEspLabelStyle(false);
                    DrawMonsterEspOverlay();
                }

                if (espItems)
                {
                    EnsureEspItemLabelStyle(false);

                    if (espItemLabelStyle != null &&
                        espItemLabelStyle.fontSize != espItemFontSize)
                    {
                        EnsureEspItemLabelStyle(true);
                    }

                    DrawItemEspOverlay();
                }

                if (espItems && espItemRing)
                    DrawItemEspRingOverlay();

                if (espPlayers)
                    DrawPlayerEspOverlay();

                if (espPlayers && espPlayerRing)
                    DrawPlayerEspRingOverlay();

                if (espExtractionPoints)
                    DrawExtractionEspOverlay();

                if (espTruck)
                    DrawTruckEspOverlay();

                if (espCosmeticBoxes)
                    DrawCosmeticBoxEspOverlay();

                if (espShopKeycard)
                    DrawShopKeycardEspOverlay();

                if (espDeadHeads)
                    DrawDeadHeadEspOverlay();

                DrawVisualWorldOverlay();

                if (visualizerCartHud)
                    DrawCartHudOverlay();

                if (sessionStatsEnabled)
                    DrawSessionStatsPlaque();

                // The ESP tab draws its previews with the same functions, inside the menu.
                EspMask.Close();
            }

            HandlePlaqueDrag();

            if (!showMenu)
            {
                DrawToasts();
                DrawIsland();
                if (loadingScreenStarted && loadingAlpha > 0f)
                    DrawLoadingScreen();
                return;
            }

            float alpha;
            Rect animatedRect = GetAnimatedMenuRect(out alpha);
            Color previousGuiColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, menuOpacity * alpha);

            if (liquidGlassBlur != null)
            {
                // Supply the current screen-space bounds; the capture is cropped
                // to this window and drawn from MainWindow before its controls.
                // The blur runs on its own slightly delayed reveal curve, so the
                // glass backdrop materialises just after the window surface.
                liquidGlassBlur.Configure(animatedRect, true, menuOpacity * Anim.GlassRevealEase());

                if (!liquidGlassWarningLogged &&
                    liquidGlassRequestedAt >= 0f &&
                    Time.unscaledTime - liquidGlassRequestedAt > 2f &&
                    !liquidGlassBlur.HasRecentCapture)
                {
                    liquidGlassWarningLogged = true;
                    Debug.LogWarning(
                        "[IW] Liquid Glass blur is unavailable on the active render path. " +
                        "The menu remains usable; no simulated blur is being substituted.");
                }
            }

            animatedRect = GUI.Window(
                4711,
                animatedRect,
                MainWindow,
                GUIContent.none,
                modernWindowStyle != null ? modernWindowStyle : UIThemeStyleRender.Window()
            );

            GUI.color = previousGuiColor;

            // The custom drag handler updates mainWindowRect directly and already
            // clamps its target. Do not copy the stale GUI.Window return value back;
            // doing so caused the old edge snap/jitter.
            ClampWindowToScreen();

            DrawEnemyPopup();
            DrawIsland();

            // Toasts stay above the menu; the custom cursor is the final overlay.
            DrawToasts();
            if (loadingScreenStarted && loadingAlpha > 0f)
                DrawLoadingScreen();
            DrawCustomCursor();
        }

        // ============================================================
        // OPENING CASCADE (Glass Rise)
        // ============================================================
        // While the menu opens, its content appears in tiers right after the
        // glass surface: the brand header, then the navigation rail, then the
        // page itself. Each tier rises a few pixels and fades in. The fade is
        // applied through GUI.contentColor (text) and GUI.backgroundColor
        // (plates), so it also reaches controls that assign their own absolute
        // GUI.color internally; GUI.color itself carries the tier alpha for
        // everything drawn without an explicit override.

        private const float CascadeHeaderDelay = 0.08f;
        private const float CascadeSidebarDelay = 0.13f;
        private const float CascadeContentDelay = 0.18f;
        private const float CascadeTierDuration = 0.26f;

        private bool cascadeTierActive;
        private Color cascadePrevColor;
        private Color cascadePrevContentColor;
        private Color cascadePrevBackgroundColor;

        private void BeginCascadeTier(float ease, float rise, float width, float height)
        {
            cascadePrevColor = GUI.color;
            cascadePrevContentColor = GUI.contentColor;
            cascadePrevBackgroundColor = GUI.backgroundColor;

            cascadeTierActive = ease < 0.999f;
            if (!cascadeTierActive)
                return;

            float a = Mathf.Clamp01(ease);
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(cascadePrevColor.a * a));
            GUI.contentColor = new Color(1f, 1f, 1f, a);
            GUI.backgroundColor = new Color(1f, 1f, 1f, a);
            GUI.BeginGroup(new Rect(0f, (1f - a) * rise, width, height));
        }

        private void EndCascadeTier()
        {
            if (!cascadeTierActive)
                return;

            GUI.EndGroup();
            GUI.color = cascadePrevColor;
            GUI.contentColor = cascadePrevContentColor;
            GUI.backgroundColor = cascadePrevBackgroundColor;
        }

        // ============================================================
        // STARTUP LOADING SCREEN (liquid card + progress bar)
        // ============================================================

        // Starts the card once from Awake. Steps advance from OnGUI because
        // several of them build GUIStyles and GUI.skin only exists in OnGUI.
        private void StartLoadingScreen()
        {
            loadingScreenStarted = true;
            loadingStepsFinished = false;
            loadingGlassPrimed = false;
            loadingStepIndex = 0;
            loadingLastStepFrame = -1;
            loadingAlpha = 1f;
            loadingStartReal = Time.realtimeSinceStartup;
            loadingCurrentLabel = "Starting";

            loadingStepLabels = new[]
            {
                "Interface theme",
                "Menu surfaces",
                "Player tab",
                "Spawn tab",
                "Navigation icons",
                "ESP preview",
                "Cosmetics"
            };

            loadingStepActions = new Action[]
            {
                () => UIThemeStyleRender.EnsureInitialized(),
                () => EnsureStyles(),
                () => EnsurePlayerTabStyles(),
                () => EnsureSpawnPreviewPlaceholderStyles(),
                PrewarmNavIcons,
                PrewarmEspPreview,
                PrewarmCosmetics
            };
        }

        // Returns true while feature updates must stay blocked.
        private bool TickLoadingScreen(float dt)
        {
            if (!loadingScreenStarted)
                return false;

            if (!loadingStepsFinished)
                return true;

            if (Time.realtimeSinceStartup - loadingStartReal < LoadingMinDuration)
                return true;

            loadingAlpha = Mathf.MoveTowards(loadingAlpha, 0f, dt / LoadingFadeDuration);
            if (loadingAlpha <= 0f)
                loadingScreenStarted = false;

            return loadingScreenStarted;
        }

        // One step per frame keeps the progress bar readable instead of the
        // whole warm-up landing inside a single OnGUI burst. The liquid-glass
        // capture warms up in parallel and gates the finish, so the card shows
        // its blurred backdrop as soon as the camera exists.
        private void RunLoadingSteps()
        {
            if (!loadingScreenStarted || loadingStepsFinished)
                return;

            if (!loadingGlassPrimed)
            {
                loadingGlassPrimed = true;
                loadingGlassWarmupStart = Time.realtimeSinceStartup;
            }

            if (loadingStepIndex < loadingStepActions.Length)
            {
                // Keep trying to attach while the style steps run; the camera
                // may only appear a moment after the game boots.
                try { LiquidGlassWarmupReady(); } catch { }

                if (Time.frameCount == loadingLastStepFrame)
                    return;

                loadingCurrentLabel = loadingStepLabels[loadingStepIndex];
                try
                {
                    loadingStepActions[loadingStepIndex]();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning(
                        "[IW] Loading step \"" + loadingCurrentLabel + "\" failed: " + ex.Message);
                }

                loadingStepIndex++;
                loadingLastStepFrame = Time.frameCount;
                if (loadingStepIndex >= loadingStepActions.Length)
                    loadingCurrentLabel = "Liquid glass";
                return;
            }

            // Style steps done: wait (bounded) for the first glass capture.
            bool glassReady;
            try
            {
                glassReady = LiquidGlassWarmupReady();
            }
            catch
            {
                glassReady = false;
            }

            if (!glassReady)
                return;

            loadingStepsFinished = true;
        }

        private static void PrewarmNavIcons()
        {
            for (int i = 0; i < NavIcons.Count; i++)
                NavIcons.Get(i);
        }

        // Attaches the glass surface to the loading-card rect and waits for its
        // first capture: that warms the shader probes and render textures that
        // used to build on the first menu open (the visible hitch).
        private bool LiquidGlassWarmupReady()
        {
            if (liquidGlassBlur != null && liquidGlassBlur.HasRecentCapture)
                return true;

            if (Time.realtimeSinceStartup - loadingGlassWarmupStart > GlassWarmupTimeout)
                return true;

            Camera camera = GetGlassCamera();
            if (camera == null)
                return false;

            if (liquidGlassBlur == null || liquidGlassCamera != camera)
            {
                if (liquidGlassBlur != null)
                    ReleaseLiquidGlassBlur();

                liquidGlassCamera = camera;
                try
                {
                    liquidGlassBlur = camera.gameObject.AddComponent<LiquidGlassBlur>();
                    ownsLiquidGlassComponent = true;
                }
                catch (Exception ex)
                {
                    liquidGlassBlur = null;
                    liquidGlassCamera = null;
                    ownsLiquidGlassComponent = false;
                    Debug.LogWarning("[IW] Liquid Glass warm-up failed: " + ex.Message);
                    return true;
                }
            }

            liquidGlassBlur.Configure(GetLoadingCardRect(), true, 0.92f);
            return liquidGlassBlur.HasRecentCapture;
        }

        // The card rect is shared by the capture (Configure) and the draw, so
        // the blurred backdrop lines up with the card exactly.
        private Rect GetLoadingCardRect()
        {
            const float cardWidth = 400f;
            const float cardHeight = 156f;
            return new Rect(
                Mathf.Round((Screen.width - cardWidth) * 0.5f),
                Mathf.Round((Screen.height - cardHeight) * 0.5f),
                cardWidth,
                cardHeight);
        }

        // ESP tab: the four distance-field figures plus track/shadow are
        // size-independent; the corridor backdrop is baked at the size the
        // stage will have on first open (the resting window size is fixed by
        // CenterWindowOnce before any tab can be reached).
        private void PrewarmEspPreview()
        {
            EnsureEspTabStyles();

            EspPreviewArt.Figure(EspPreviewArt.Monster);
            EspPreviewArt.Figure(EspPreviewArt.Player);
            EspPreviewArt.Figure(EspPreviewArt.Valuable);
            EspPreviewArt.Figure(EspPreviewArt.Item);

            Texture2D track = EspPreviewArt.Track;
            Texture2D shadow = EspPreviewArt.Shadow;
            if (track == null || shadow == null)
                return;

            int stageWidth;
            int stageHeight;
            if (TryGetEspStageSize(out stageWidth, out stageHeight))
            {
                EspPreviewArt.Backdrop(stageWidth, stageHeight, false);
                EspPreviewArt.Backdrop(stageWidth, stageHeight, true);
            }
        }

        // Replicates CenterWindowOnce + the MainWindow content layout + the
        // DrawEspTab stage math for the resting window. A mismatch (window
        // dragged/resized, rail toggled later) falls back to the existing
        // settle-and-rebake path, so a wrong guess costs nothing extra.
        private bool TryGetEspStageSize(out int stageWidth, out int stageHeight)
        {
            stageWidth = 0;
            stageHeight = 0;

            float preferredWidth = Mathf.Clamp(Screen.width * 0.54f, 840f, 1000f);
            float preferredHeight = Mathf.Clamp(Screen.height * 0.70f, 570f, 700f);
            float windowWidth = Mathf.Min(preferredWidth, Mathf.Max(1f, Screen.width - 20f));
            float windowHeight = Mathf.Min(preferredHeight, Mathf.Max(1f, Screen.height - 20f));

            float sidebarWidth = railCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;
            float contentX = 16f + sidebarWidth + 18f;
            float contentWidth = Mathf.Max(300f, windowWidth - contentX - 18f);

            // GetEspTabContentHeight: Max(minimum, window height - chrome).
            float contentHeight = Mathf.Max(497f, windowHeight - 72f);
            bool needsVerticalScroll = contentHeight > windowHeight - 72f;
            float pageWidth = Mathf.Max(1f, contentWidth - (needsVerticalScroll ? 8f : 0f));

            float previewWidth = Mathf.Floor(Mathf.Clamp(pageWidth * 0.39f, 220f, 352f));
            float panelHeight = contentHeight - 145f;
            stageWidth = Mathf.FloorToInt(previewWidth - 2f);
            stageHeight = Mathf.FloorToInt(panelHeight - 1f - 36f);

            return stageWidth >= 16 && stageHeight >= 16 &&
                   stageWidth <= 1024 && stageHeight <= 1024;
        }

        // Cosmetics tab: the disk icon index (recursive directory scan) and
        // the reflection-built catalog are the first-open freeze; both run
        // here, where a slow frame is invisible behind the card.
        private void PrewarmCosmetics()
        {
            RebuildCosmeticIconIndex();
            RefreshCosmeticCatalogIfNeeded();
        }

        private void EnsureLoadingTextures()
        {
            if (loadingCardTexture == null)
            {
                // Translucent on purpose: the liquid-glass backdrop shows
                // through, exactly like the menu surface.
                Color fill = new Color(0.055f, 0.070f, 0.095f, 0.80f);
                Color border = new Color(0.42f, 0.55f, 0.78f, 0.38f);
                loadingCardTexture = UIThemeStyleRender.CreateRoundedTexture(
                    96, 96, 16, fill, border);
            }

            if (loadingTrackTexture == null)
            {
                loadingTrackTexture = UIThemeStyleRender.CreateRoundedTexture(
                    24, 16, 8,
                    new Color(0.10f, 0.12f, 0.16f, 0.95f),
                    new Color(0.17f, 0.20f, 0.26f, 1f));
            }

            if (loadingFillTexture == null)
            {
                loadingFillTexture = UIThemeStyleRender.CreateRoundedTexture(
                    24, 16, 8,
                    UIThemeStyleRender.Accent,
                    UIThemeStyleRender.AccentGlow);
            }
        }

        private void EnsureLoadingStyles()
        {
            if (loadingTitleStyle != null)
                return;

            loadingTitleStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 16,
                fontStyle = FontStyle.Bold
            };
            loadingTitleStyle.normal.textColor = Color.white;

            loadingCaptionStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 11
            };

            loadingPercentStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 10,
                fontStyle = FontStyle.Bold
            };
        }

        private void DrawLoadingScreen()
        {
            // Lower depth = closer to the camera: the card stays above every
            // other IMGUI surface while it fades out.
            GUI.depth = -20000;

            float alpha = Mathf.Clamp01(loadingAlpha);
            Color previousColor = GUI.color;

            // Deliberately light: the screen reads as a hint, not a wall.
            GUI.color = new Color(0.016f, 0.024f, 0.040f, 0.30f * alpha);
            GUI.DrawTexture(
                new Rect(0f, 0f, Screen.width, Screen.height),
                Texture2D.whiteTexture);

            EnsureLoadingTextures();
            EnsureLoadingStyles();

            Rect card = GetLoadingCardRect();

            // Liquid glass, same recipe as the menu: blurred camera feed under
            // the card, then the translucent surface, specular, keyline.
            bool glass = liquidGlassBlur != null && liquidGlassBlur.HasRecentCapture;
            if (glass)
                liquidGlassBlur.DrawWindow(card, alpha);

            GUI.color = new Color(1f, 1f, 1f, alpha * (glass ? 0.82f : 1f));
            UIThemeStyleRender.DrawNineSliceAuto(card, loadingCardTexture);

            GUI.color = new Color(1f, 1f, 1f, 0.16f * alpha);
            GUI.DrawTexture(
                new Rect(card.x + 14f, card.y + 1f, card.width - 28f, 2f),
                Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.05f * alpha);
            GUI.DrawTexture(
                new Rect(card.x + 10f, card.yMax - 2f, card.width - 20f, 1f),
                Texture2D.whiteTexture);

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(
                new Rect(card.x, card.y + 22f, card.width, 24f),
                Loc.T("INSIGHTWARE"),
                loadingTitleStyle);

            GUI.color = new Color(0.72f, 0.78f, 0.88f, 0.92f * alpha);
            GUI.Label(
                new Rect(card.x, card.y + 50f, card.width, 18f),
                loadingStepsFinished ? Loc.T("Ready") : loadingCurrentLabel,
                loadingCaptionStyle);

            float trackWidth = card.width - 76f;
            Rect track = new Rect(card.x + 38f, card.y + 84f, trackWidth, 10f);
            float progress = loadingStepsFinished
                ? 1f
                : Mathf.Clamp01(loadingStepIndex / (float)loadingStepLabels.Length);

            GUI.color = new Color(1f, 1f, 1f, alpha);
            UIThemeStyleRender.DrawNineSliceAuto(track, loadingTrackTexture);

            Rect fill = new Rect(
                track.x, track.y, Mathf.Max(12f, trackWidth * progress), track.height);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            UIThemeStyleRender.DrawNineSliceAuto(fill, loadingFillTexture);

            // A soft highlight travels along the filled part of the bar.
            float sweep = Mathf.Repeat(Time.realtimeSinceStartup * 0.85f, 1f);
            GUI.color = new Color(
                1f, 1f, 1f, 0.22f * alpha * (1f - Mathf.Abs(sweep * 2f - 1f)));
            GUI.DrawTexture(
                new Rect(fill.x + fill.width * sweep - 14f, fill.y, 28f, fill.height),
                Texture2D.whiteTexture);

            GUI.color = new Color(0.62f, 0.70f, 0.82f, 0.85f * alpha);
            GUI.Label(
                new Rect(card.x, card.y + 106f, card.width, 18f),
                Mathf.RoundToInt(progress * 100f) + Loc.T("%"),
                loadingPercentStyle);

            GUI.color = previousColor;
        }

        private void UpdateLiquidGlassBlur()
        {
            if (!showMenu)
            {
                // The startup loading screen owns the glass surface while it
                // warms the capture path; releasing here would destroy it
                // before the first frame renders and the warm-up would loop.
                if (!loadingScreenStarted)
                {
                    // Remove the image-effect hook while closed so the game camera
                    // pays no ongoing blit/readback cost for an invisible menu.
                    ReleaseLiquidGlassBlur();
                    liquidGlassRequestedAt = -1f;
                    liquidGlassWarningLogged = false;
                }
            }
            else
            {
                if (liquidGlassRequestedAt < 0f)
                    liquidGlassRequestedAt = Time.unscaledTime;

                Camera activeCamera = GetGlassCamera();
                if (activeCamera == null)
                {
                    ReleaseLiquidGlassBlur();
                    if (!liquidGlassWarningLogged && Time.unscaledTime - liquidGlassRequestedAt > 2f)
                    {
                        liquidGlassWarningLogged = true;
                        Debug.LogWarning("[IW] Liquid Glass blur is unavailable: no active main camera was found.");
                    }
                }
                else
                {
                    // Own a dedicated instance on the active camera. We deliberately
                    // AddComponent a fresh one rather than GetComponent, so the menu
                    // never reuses (and collides with) the Island/Watermark surfaces
                    // that also attach a LiquidGlassBlur to the same main camera.
                    if (liquidGlassCamera != activeCamera)
                    {
                        if (liquidGlassCamera == null)
                        {
                            liquidGlassWarningLogged = false;
                            liquidGlassRequestedAt = Time.unscaledTime;
                        }
                        ReleaseLiquidGlassBlur();
                        liquidGlassCamera = activeCamera;
                        ownsLiquidGlassComponent = false;
                        try
                        {
                            liquidGlassBlur = activeCamera.gameObject.AddComponent<LiquidGlassBlur>();
                            ownsLiquidGlassComponent = true;
                        }
                        catch (Exception ex)
                        {
                            ownsLiquidGlassComponent = false;
                            liquidGlassBlur = null;
                            if (!liquidGlassWarningLogged)
                            {
                                liquidGlassWarningLogged = true;
                                Debug.LogWarning("[IW] Could not attach Liquid Glass camera capture: " + ex.Message);
                            }
                        }
                    }

                    if (liquidGlassBlur != null)
                        liquidGlassBlur.Configure(mainWindowRect, true, menuOpacity);
                }
            }

            // Island + Watermark liquid-glass surfaces, each on its own instance.
            UpdateIslandGlass();
            UpdateWatermarkGlass();
        }

        // The menu, the Island and the watermark share one Camera.main lookup per frame.
        private Camera glassMainCamera;
        private int glassMainCameraFrame = -1;

        private Camera GetGlassCamera()
        {
            int frame = Time.frameCount;
            if (frame != glassMainCameraFrame)
            {
                glassMainCameraFrame = frame;
                glassMainCamera = Camera.main;
            }

            return glassMainCamera;
        }

        // Attach (or keep) a dedicated LiquidGlassBlur on the main camera for one
        // surface. Returns the instance, or null if no camera / attach failed.
        private LiquidGlassBlur EnsureGlass(ref LiquidGlassBlur blur, ref Camera cam, ref bool owns)
        {
            Camera active = GetGlassCamera();
            if (active == null)
            {
                ReleaseGlass(ref blur, ref cam, ref owns);
                return null;
            }
            if (cam != active)
            {
                ReleaseGlass(ref blur, ref cam, ref owns);
                cam = active;
                owns = false;
                try
                {
                    blur = active.gameObject.AddComponent<LiquidGlassBlur>();
                    owns = true;
                }
                catch (System.Exception)
                {
                    blur = null;
                    cam = null;
                    owns = false;
                }
            }
            return blur;
        }

        private void ReleaseGlass(ref LiquidGlassBlur blur, ref Camera cam, ref bool owns)
        {
            if (blur != null && owns)
            {
                if (Application.isPlaying)
                    Destroy(blur);
                else
                    DestroyImmediate(blur);
            }
            blur = null;
            cam = null;
            owns = false;
        }

        private void UpdateIslandGlass()
        {
            if (islandVisible <= 0.004f || islandRect.width < 1f)
            {
                ReleaseGlass(ref islandGlassBlur, ref islandGlassCamera, ref ownsIslandGlass);
                return;
            }
            LiquidGlassBlur g = EnsureGlass(ref islandGlassBlur, ref islandGlassCamera, ref ownsIslandGlass);
            if (g != null)
                g.Configure(islandRect, true, islandVisible, islandGlassRadius);
        }

        private void UpdateWatermarkGlass()
        {
            if (!showWatermark || watermarkOpacity <= 0.004f || Watermarkss.WmBox.width < 1f)
            {
                ReleaseGlass(ref watermarkGlassBlur, ref watermarkGlassCamera, ref ownsWatermarkGlass);
                Watermarkss.WmGlassBlur = null;
                return;
            }
            LiquidGlassBlur g = EnsureGlass(ref watermarkGlassBlur, ref watermarkGlassCamera, ref ownsWatermarkGlass);
            if (g != null)
            {
                g.Configure(Watermarkss.WmBox, true, watermarkOpacity, 10f);
                Watermarkss.WmGlassBlur = g;
            }
        }

        private void ReleaseLiquidGlassBlur()
        {
            if (liquidGlassBlur != null)
            {
                liquidGlassBlur.Configure(mainWindowRect, false, 0f);
                if (ownsLiquidGlassComponent)
                {
                    if (Application.isPlaying)
                        Destroy(liquidGlassBlur);
                    else
                        DestroyImmediate(liquidGlassBlur);
                }
            }

            liquidGlassBlur = null;
            liquidGlassCamera = null;
            ownsLiquidGlassComponent = false;
        }

        private void OnDestroy()
        {
            ReleaseLiquidGlassBlur();
            FlushUiCfg();
            DisableNoclip(false);
            RestoreContinuousFeatures();

            espMonsters = false;
            espItems = false;
            espPlayers = false;
            espExtractionPoints = false;
            espTruck = false;
            espCosmeticBoxes = false;
            espShopKeycard = false;
            espDeadHeads = false;
            ReleaseCameraModes();
            SceneObjectsRelease();
            ReleaseVisionVolumes();
            ReleaseChamsAnimated(true);
            ResetMapView();
            VisualWorldRelease();
            LevelGenerationRelease();

            itemEspTargets.Clear();

            RestoreCursorState();
            CleanupSpawnPreview();
            ReleaseEnemyMap();
            CleanupPlayerChams();
            CleanupWorldChams();
            CleanupFlashlights();
            RestoreCameraState();
            CleanupOwnedUiTextures();
            ReleaseGlass(ref islandGlassBlur, ref islandGlassCamera, ref ownsIslandGlass);
            ReleaseGlass(ref watermarkGlassBlur, ref watermarkGlassCamera, ref ownsWatermarkGlass);
            Watermarkss.WmGlassBlur = null;
            GlassGpu.Release();
            MenuBrandRelease();

            if (Instance == this)
            {
                Anim.Reset();
                Instance = null;
            }

            UIThemeStyleRender.NotifyWindowClosed();
        }

        private void CleanupOwnedUiTextures()
        {
            // All textures in this list are created by MainController; shared
            // textures owned by UIThemeStyleRender are intentionally not touched.
            ReleaseOwnedTexture(ref windowBackground);
            ReleaseOwnedTexture(ref panelBackground);
            ReleaseOwnedTexture(ref panelHoverBackground);
            ReleaseOwnedTexture(ref fieldBackground);
            ReleaseOwnedTexture(ref fieldFocusBackground);
            ReleaseOwnedTexture(ref buttonBackground);
            ReleaseOwnedTexture(ref buttonHoverBackground);
            ReleaseOwnedTexture(ref buttonActiveBackground);
            ReleaseOwnedTexture(ref toggleBackground);
            ReleaseOwnedTexture(ref toggleOnBackground);
            ReleaseOwnedTexture(ref toggleTrackOffBackground);
            ReleaseOwnedTexture(ref toggleTrackOnBackground);
            ReleaseOwnedTexture(ref toggleThumbBackground);
            ReleaseOwnedTexture(ref sliderTrack);
            ReleaseOwnedTexture(ref sliderThumb);
            ReleaseOwnedTexture(ref sliderThumbHover);
            ReleaseOwnedTexture(ref sliderThumbActive);
            ReleaseOwnedTexture(ref statusBackground);
            ReleaseOwnedTexture(ref popupBackground);
            ReleaseOwnedTexture(ref categorySelfIcon);
            ReleaseOwnedTexture(ref categoryPlayersIcon);
            ReleaseOwnedTexture(ref categoryVisualIcon);
            ReleaseOwnedTexture(ref categoryWorldIcon);
            ReleaseOwnedTexture(ref categoryMiscIcon);
            ReleaseOwnedTexture(ref toggleThumbOnBackground);
            ReleaseCustomCursor();
            ReleaseIsland();
            ReleaseThemeSurfaceExtras();
            NavIcons.Release();
            EspWorldIcons.Release();
            EspPreviewArt.Release();
            CollectorArt.Release();
            ESPStyle.Release();
            Watermarkss.WmReleaseResources();
            ProductIconAsset.Release();
            medkitNameStyle = null;
            medkitDetailStyle = null;
            medkitHintStyle = null;

            // selfCardBackground aliases panelBackground and must not be destroyed twice.
            selfCardBackground = null;
            stylesInitialized = false;
        }

        private void ReleaseOwnedTexture(ref Texture2D texture)
        {
            if (texture == null)
                return;

            // Nine-slice draw styles hold a reference to the texture; drop them first.
            UIThemeStyleRender.ForgetNineSliceTexture(texture);

            if (Application.isPlaying)
                Destroy(texture);
            else
                DestroyImmediate(texture);

            texture = null;
        }

        // ============================================================
        // MAIN WINDOW / SIDEBAR
        // ============================================================

        // Brand wordmark: palette gradient letter by letter. Rich-text colour tags do not reliably
        // follow GUI.color, so the fade alpha is baked into the tags (quantised, rebuilt rarely).
        private string headerBrandRich;
        private int headerBrandStep = -1;
        private int headerBrandTheme = -1;

        private string GetHeaderBrandRich(float alpha)
        {
            int step = Mathf.RoundToInt(Mathf.Clamp01(alpha) * 24f);
            int theme = UIThemeStyleRender.ThemeVersion;

            if (headerBrandRich != null && headerBrandStep == step && headerBrandTheme == theme)
                return headerBrandRich;

            const string brand = "INSIGHTWARE";
            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;
            System.Text.StringBuilder sb = new System.Text.StringBuilder(brand.Length * 26);

            for (int i = 0; i < brand.Length; i++)
            {
                float t = brand.Length > 1 ? i / (float)(brand.Length - 1) : 0f;
                Color c = Color.Lerp(pal.BrandFrom, pal.BrandTo, t);
                c.a = step / 24f;
                sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(c)).Append('>')
                  .Append(brand[i]).Append("</color>");
            }

            headerBrandRich = sb.ToString();
            headerBrandStep = step;
            headerBrandTheme = theme;
            return headerBrandRich;
        }

        private void MainWindow(int id)
        {
            EnsureStyles();

            float width = mainWindowRect.width;
            float height = mainWindowRect.height;
            BeginHostBadges(mainHostTip, new Rect(0f, 0f, width, height));
            Color inheritedWindowColor = GUI.color;
            float inheritedWindowAlpha = Mathf.Clamp01(inheritedWindowColor.a);
            Color inheritedUiTint = new Color(1f, 1f, 1f, inheritedWindowAlpha);

            // Draw the crop of the blurred camera underlay first, inside this
            // window callback. Controls and labels are then rendered above it.
            if (liquidGlassBlur != null)
                liquidGlassBlur.DrawWindow(
                    new Rect(0f, 0f, width, height),
                    inheritedWindowAlpha * Anim.GlassRevealEase());

            // Window surface: rounded, 9-sliced, tinted by the active colour scheme. The
            // GUI.Window style background is disabled, so Menu Opacity controls this surface.
            if (windowBackground != null)
            {
                float surfaceAlpha = Mathf.Clamp01(menuOpacity / 0.96f) * inheritedWindowAlpha;
                GUI.color = new Color(1f, 1f, 1f, surfaceAlpha);
                DrawRoundedSurface(new Rect(0f, 0f, width, height), windowBackground);

                // A restrained upper specular edge and inner keyline provide the
                // liquid-glass read without a neon outline.
                GUI.color = new Color(1f, 1f, 1f, 0.12f * inheritedWindowAlpha);
                GUI.DrawTexture(
                    new Rect(16f, 1f, Mathf.Max(0f, width - 32f), 1f),
                    Texture2D.whiteTexture,
                    ScaleMode.StretchToFill,
                    true);
                GUI.color = new Color(1f, 1f, 1f, 0.035f * inheritedWindowAlpha);
                GUI.DrawTexture(
                    new Rect(1f, 12f, 1f, Mathf.Max(0f, height - 24f)),
                    Texture2D.whiteTexture,
                    ScaleMode.StretchToFill,
                    true);
            }

            GUI.color = inheritedUiTint;

            // Opening cascade, tier 1: the brand header rises into place just
            // after the glass surface appears.
            float headerEase = Anim.MenuCascadeEase(CascadeHeaderDelay, CascadeTierDuration);
            BeginCascadeTier(headerEase, 8f, width, height);

            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;

            // Header: transparent iOS-style product mark, gradient wordmark and
            // an unobtrusive license chip. No bright tile is placed behind the
            // transparent corner mask, so the menu surface shows through cleanly.
            ProductBrandStyle.DrawIcon(
                new Rect(16f, 9f, 28f, 28f),
                "IW",
                UIThemeStyleRender.TextHeader
            );

            GUI.color = Color.white;
            GUI.Label(
                new Rect(53f, 7f, 235f, 20f),
                GetHeaderBrandRich(inheritedWindowAlpha * headerEase),
                brandStyle
            );
            GUI.color = inheritedUiTint;

            GUI.Label(
                new Rect(54f, 25f, 300f, 12f),
                Loc.T("R.E.P.O."),
                sectionStyle
            );

            if (authorization != null && authorization.IsAuthorized && authorization.HasValidNickname)
            {
                GUIStyle chipStyle = expiryStyle != null ? expiryStyle : keyStyle;
                // Only the loader's username + license term; never let it wrap to a
                // second line (the old "User: ... Key Valid: ..." text did on narrow menus).
                if (chipStyle != null) chipStyle.wordWrap = false;
                string plaqueText = authorization.GetIdentityLabel();
                float textW = MeasureExpiryChipWidth(plaqueText, chipStyle);
                // Keep the chip right of the brand block (icon + wordmark + subtitle).
                float maxChipW = Mathf.Max(190f, width - 320f);
                float chipW = Mathf.Clamp(textW + 24f, 190f, maxChipW);
                Rect expiryChip = new Rect(width - 18f - chipW, 9f, chipW, 27f);
                Color previousExpiryColor = GUI.color;

                if (statusBackground != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.72f * inheritedWindowAlpha);
                    DrawRoundedSurface(expiryChip, statusBackground);
                }

                GUI.color = new Color(1f, 1f, 1f, 0.86f * inheritedWindowAlpha);
                GUI.Label(
                    new Rect(expiryChip.x + 12f, expiryChip.y + 1f, expiryChip.width - 24f, expiryChip.height - 2f),
                    plaqueText,
                    chipStyle
                );

                GUI.color = previousExpiryColor;
            }

            DrawDivider(new Rect(16f, 43f, width - 32f, 1f));

            // Static accent rail under the brand: quiet, follows the scheme accent.
            GUI.color = new Color(pal.Accent.r, pal.Accent.g, pal.Accent.b, 0.72f * inheritedWindowAlpha);
            GUI.DrawTexture(
                new Rect(16f, 42f, 76f, 2f),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true
            );
            EndCascadeTier();
            GUI.color = inheritedUiTint;

            // Collapsible navigation rail (SidebarRail.cs): its width is animated by Anim.Rail().
            // Opening cascade, tier 2: the rail fades and rises in right after the header.
            // The rail applies the window alpha to every one of its own draws, so
            // passing the scaled value fades it perfectly, icons included.
            float railEase = Anim.MenuCascadeEase(CascadeSidebarDelay, CascadeTierDuration);
            bool railTier = railEase < 0.999f;
            Color railTierPrevColor = GUI.color;
            if (railTier)
                GUI.BeginGroup(new Rect(0f, (1f - railEase) * 10f, width, height));

            float sidebarX = 16f;
            float sidebarW = DrawNavigationRail(height, inheritedWindowAlpha * railEase);

            if (railTier)
            {
                GUI.EndGroup();
                GUI.color = railTierPrevColor;
            }
            GUI.color = inheritedUiTint;

            float contentX = sidebarX + sidebarW + 18f;
            float contentY = 56f;
            float contentW = Mathf.Max(300f, width - contentX - 18f);

            Rect contentArea = new Rect(
                contentX,
                contentY,
                contentW,
                height - 72f
            );

            float contentHeight = GetContentHeight(activeTab, contentArea.width);
            bool needsVerticalScroll = contentHeight > contentArea.height;

            float pageWidth = Mathf.Max(
                1f,
                contentArea.width - (needsVerticalScroll ? 8f : 0f)
            );

            float scrollContentHeight = Mathf.Max(
                contentHeight,
                contentArea.height
            );

            // Badges scrolled out of the page must not react under the header.
            SetHostBadgeClip(contentArea);

            // Opening cascade, tier 3: the page content rises into place last.
            float contentEase = Anim.MenuCascadeEase(CascadeContentDelay, CascadeTierDuration);
            BeginCascadeTier(contentEase, 12f, width, height);

            UIThemeStyleRender.BeginRectScrollView(
                contentArea,
                ref contentScroll,
                new Rect(0f, 0f, pageWidth, scrollContentHeight),
                false,
                needsVerticalScroll,
                false
            );

            float tabEase = Anim.EaseOutCubic(Anim.TabProgress);
            float tabOffset = Mathf.Lerp(12f, 0f, tabEase);
            // Directional slide: from the side the tab was opened from.
            float tabOffsetX = Anim.TabDirection * Mathf.Lerp(18f, 0f, tabEase);

            Color previousContentColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, Mathf.Lerp(0.82f, 1f, tabEase) * contentEase);

            GUI.BeginGroup(new Rect(tabOffsetX, tabOffset, pageWidth, contentHeight + 12f));
            Rect page = new Rect(0f, 0f, pageWidth, contentHeight);

            // Visible slice of the page (page coordinates) so long tabs can skip off-screen work.
            contentViewTop = contentScroll.y - 80f;
            contentViewBottom = contentScroll.y + contentArea.height + 80f;

            long perfDraw = System.Diagnostics.Stopwatch.GetTimestamp();

            try
            {
                switch (activeTab)
                {
                    case TAB_SELF: DrawSelfTab(page); break;
                    case TAB_UPGRADES: DrawUpgradesTab(page); break;
                    case TAB_MOVEMENT: DrawMovementTab(page); break;
                    case TAB_PLAYER: DrawPlayerTab(page); break;
                    case TAB_SPOOFING: DrawSpoofingTab(page); break;
                    case TAB_LOBBY: DrawLobbyTab(page); break;
                    case TAB_ESP: DrawEspTab(page); break;
                    case TAB_VISUALIZER: DrawVisualizerTab(page); break;
                    case TAB_OVERVIEW: DrawOverviewTab(page); break;
                    case TAB_SPAWN: DrawSpawnTab(page); break;
                    case TAB_ENEMIES: DrawEnemiesTab(page); break;
                    case TAB_ECONOMY: DrawEconomyTab(page); break;
                    case TAB_COLLECTORS: DrawCollectorsTab(page); break;
                    case TAB_LEVEL: DrawLevelTab(page); break;
                    case TAB_COSMETICS: DrawCosmeticsTab(page); break;
                    case TAB_SETTINGS: DrawSettingsTab(page); break;
                }
            }
            finally
            {
                GUI.EndGroup();
                GUI.color = previousContentColor;
                GUI.EndScrollView();
            }

            EndCascadeTier();

            // Perf probe: always report very slow frames, and report any slow draw during
            // the first frames after a tab switch.
            PerfLog("draw tab " + activeTab, perfDraw, perfWatchFrames > 0 && perfWatchTab == activeTab ? 12.0 : 60.0);
            if (perfWatchFrames > 0 && Event.current != null && Event.current.type == EventType.Repaint)
                perfWatchFrames--;

            // Rail tooltip (collapsed mode) is drawn last so it sits above the page content.
            GUI.color = inheritedUiTint;
            DrawRailTooltip();
            DrawHostBadgeTooltip(new Vector2(width, height), inheritedWindowAlpha);
            GUI.color = inheritedWindowColor;

            DragMainWindow(new Rect(0f, 0f, width, 43f));
        }

        // ------------------------------------------------------------
        // Perf probe (writes "[Perf] ..." lines to the Unity/BepInEx log)
        // ------------------------------------------------------------

        private float contentViewTop;
        private float contentViewBottom;
        private int perfWatchTab = -1;
        private int perfWatchFrames;
        private float perfLastLogTime = -10f;

        private void PerfLog(string label, long startTimestamp, double thresholdMs)
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 /
                        System.Diagnostics.Stopwatch.Frequency;
            if (ms < thresholdMs)
                return;

            // Do not flood the log: at most ~4 lines per second.
            if (Time.realtimeSinceStartup - perfLastLogTime < 0.25f)
                return;
            perfLastLogTime = Time.realtimeSinceStartup;

            UnityEngine.Debug.LogWarning("[Perf] " + label + ": " + ms.ToString("0.0") + " ms");
        }

        private Texture2D GetCategoryIcon(string category)
        {
            switch (category)
            {
                case "SELF": return categorySelfIcon;
                case "LOBBY": return categoryPlayersIcon;
                case "VISUAL": return categoryVisualIcon;
                case "WORLD": return categoryWorldIcon;
                case "MISC": return categoryMiscIcon;
                default: return null;
            }
        }

        private Texture2D CreateCategoryIconTexture(int kind)
        {
            // Detailed duotone vector icons (64px, anti-aliased, mipmapped).
            // 0 SELF, 1 PLAYERS, 2 VISUAL, 3 WORLD, 4 MISC - same mapping as before.
            return global::Insightware.Styles.InsightwareIconFactory.Create(kind, 64);
        }

        private float GetContentHeight(int tab, float width)
        {
            switch (tab)
            {
                case TAB_SELF:
                    return GetSelfContentHeight();

                case TAB_UPGRADES:
                    return GetUpgradesContentHeight(width);

                case TAB_MOVEMENT:
                    return 442f;

                case TAB_PLAYER:
                    return GetPlayerTabContentHeight();

                case TAB_SPOOFING:
                    return GetSpoofingContentHeight();

                case TAB_LOBBY:
                    return GetLobbyContentHeight();

                case TAB_ENEMIES:
                    return GetEnemiesContentHeight();

                case TAB_ESP:
                    return GetEspTabContentHeight();

                case TAB_OVERVIEW:
                    return GetOverviewContentHeight();

                case TAB_VISUALIZER:
                    return GetVisualizerContentHeight();

                case TAB_COLLECTORS:
                    return GetCollectorsTabContentHeight();

                case TAB_COSMETICS:
                    RefreshCosmeticCatalogIfNeeded();
                    return GetCosmeticsContentHeight();

                case TAB_SETTINGS:
                    return GetSettingsContentHeight();

                case TAB_SPAWN:
                    return 567f;

                case TAB_ECONOMY:
                    return GetEconomyContentHeight();

                case TAB_LEVEL:
                    return GetLevelTabContentHeight();

                default:
                    return 430f;
            }
        }

        private void DrawPageHeader(
            Rect area,
            string title,
            string subtitle)
        {
            if (!IsRepaintEvent())
                return;

            GUI.Label(
                new Rect(area.x, area.y, area.width - 10f, 24f),
                Loc.T(title).ToUpperInvariant(),
                UIThemeStyleRender.Header
            );

            GUI.Label(
                new Rect(area.x, area.y + 25f, area.width - 10f, 18f),
                Loc.T(subtitle),
                bodyStyle
            );

            DrawDivider(new Rect(area.x, area.y + 45f, area.width, 1f));
        }

        // ============================================================
        // SELF TAB
        // ============================================================

        private void DrawSelfTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Self",
                "Local player: stats, grabbing, medkits, and weapons."
            );

            const float gap = 12f;

            float cardTop = area.y + 49f;

            float columnWidth =
                (area.width - gap) * 0.5f;

            // STATS
            Rect statsCard = new Rect(
                area.x,
                cardTop,
                columnWidth,
                178f
            );

            DrawCard(statsCard, "STATS");

            DrawToggle(
                new Rect(
                    statsCard.x + 12f,
                    statsCard.y + 35f,
                    statsCard.width - 24f,
                    20f
                ),
                "Immortality",
                ref invincible
            );

            DrawToggle(
                new Rect(
                    statsCard.x + 12f,
                    statsCard.y + 58f,
                    statsCard.width - 24f,
                    20f
                ),
                "Infinite Stamina",
                ref infiniteStamina
            );

            DrawToggle(
                new Rect(
                    statsCard.x + 12f,
                    statsCard.y + 81f,
                    statsCard.width - 24f,
                    20f
                ),
                "No Fall Damage",
                ref noFallDamage
            );

            DrawToggle(
                new Rect(
                    statsCard.x + 12f,
                    statsCard.y + 104f,
                    statsCard.width - 24f,
                    20f
                ),
                "No Tumble",
                ref noTumble
            );

            DrawToggle(
                new Rect(
                    statsCard.x + 12f,
                    statsCard.y + 127f,
                    statsCard.width - 24f,
                    20f
                ),
                "Anti-Knockback",
                ref antiKnockback
            );

            DrawToggle(
                new Rect(
                    statsCard.x + 12f,
                    statsCard.y + 150f,
                    statsCard.width - 24f,
                    20f
                ),
                "Infinite Dead Head",
                ref infiniteDeadHeadBattery
            );

            // GRAB
            Rect grabCard = new Rect(
                area.x + columnWidth + gap,
                cardTop,
                columnWidth,
                132f
            );

            DrawCard(grabCard, "GRAB");

            Rect highStrengthRow = HostSlot(new Rect(
                grabCard.x + 12f,
                grabCard.y + 35f,
                grabCard.width - 24f,
                20f));
            DrawToggle(
                highStrengthRow,
                "High Strength",
                ref highStrength
            );
            DrawHostBadge(highStrengthRow);

            DrawToggle(
                new Rect(
                    grabCard.x + 12f,
                    grabCard.y + 58f,
                    grabCard.width - 24f,
                    20f
                ),
                "Unlimited Range",
                ref unlimitedGrabDistance
            );

            DrawToggle(
                new Rect(
                    grabCard.x + 12f,
                    grabCard.y + 81f,
                    grabCard.width - 24f,
                    20f
                ),
                "No Overload",
                ref noOverload
            );

            DrawRestrictionNote(
                new Rect(grabCard.x + 12f, grabCard.y + 105f, grabCard.width - 24f, 12f),
                "High Strength: host / solo only."
            );

            // SECOND ROW
            float rapidT = Anim.Smooth01(rapidFireDrawerT);
            float rapidExtra = RapidFireDrawerHeight * rapidT;
            float secondRowY = cardTop + 190f;

            // MEDKITS - picker list; the use button is disabled when none exist.
            // Grows with the Rapid Fire drawer so both columns stay level.
            Rect medkitCard = new Rect(
                area.x,
                secondRowY,
                columnWidth,
                328f + rapidExtra
            );

            DrawMedkitCard(medkitCard);

            // WEAPONS
            Rect weaponCard = new Rect(
                area.x + columnWidth + gap,
                secondRowY,
                columnWidth,
                328f + rapidExtra
            );

            DrawCard(weaponCard, "WEAPONS");

            DrawToggle(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 35f,
                    weaponCard.width - 24f,
                    20f
                ),
                "Max Battery",
                ref maxWeaponBattery
            );

            DrawToggle(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 58f,
                    weaponCard.width - 24f,
                    20f
                ),
                "Laser Sight",
                ref weaponLaser
            );

            DrawToggle(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 81f,
                    weaponCard.width - 24f,
                    20f
                ),
                "Damage Multiplier",
                ref damageMultiplierEnabled
            );

            Rect damageInner = new Rect(
                weaponCard.x + 12f,
                weaponCard.y + 106f,
                weaponCard.width - 24f,
                22f
            );

            DrawSlider(
                damageInner,
                0f,
                "Damage x",
                ref damageMultiplierValue,
                0.5f,
                10f,
                "0.0x"
            );

            Rect rapidFireRow = HostSlot(new Rect(
                weaponCard.x + 12f,
                weaponCard.y + 134f,
                weaponCard.width - 24f,
                20f));
            DrawToggle(
                new Rect(
                    rapidFireRow.x,
                    rapidFireRow.y,
                    rapidFireRow.width - 26f,
                    rapidFireRow.height
                ),
                "Rapid Fire",
                ref gunRapidFire
            );
            DrawHostBadge(rapidFireRow);
            DrawRapidFireGear(rapidFireRow, rapidT);

            if (rapidT > 0.004f)
                DrawRapidFireDrawer(weaponCard, rapidFireRow.y + 20f, rapidT);

            Rect extraBulletsRow = HostSlot(new Rect(
                weaponCard.x + 12f,
                weaponCard.y + 160f + rapidExtra,
                weaponCard.width - 24f,
                20f));
            DrawToggle(
                extraBulletsRow,
                "Extra Bullets",
                ref gunExtraBullets
            );
            DrawHostBadge(extraBulletsRow);

            DrawSliderInt(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 184f + rapidExtra,
                    weaponCard.width - 24f,
                    22f
                ),
                0f,
                "Bullets",
                ref gunBulletCount,
                1,
                10
            );

            Rect silentShotsRow = HostSlot(new Rect(
                weaponCard.x + 12f,
                weaponCard.y + 210f + rapidExtra,
                weaponCard.width - 24f,
                20f));
            DrawToggle(
                silentShotsRow,
                "Silent Shots",
                ref gunSilentShots
            );
            DrawHostBadge(silentShotsRow);

            Rect noMisfireRow = HostSlot(new Rect(
                weaponCard.x + 12f,
                weaponCard.y + 233f + rapidExtra,
                weaponCard.width - 24f,
                20f));
            DrawToggle(
                noMisfireRow,
                "No Misfire",
                ref gunNoMisfire
            );
            DrawHostBadge(noMisfireRow);

            DrawToggle(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 257f + rapidExtra,
                    weaponCard.width - 24f,
                    20f
                ),
                "No Recoil",
                ref gunNoRecoil
            );

            DrawToggle(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 281f + rapidExtra,
                    weaponCard.width - 24f,
                    20f
                ),
                "No Gun Effects",
                ref gunNoEffects
            );

            DrawCardDescription(
                new Rect(
                    weaponCard.x + 12f,
                    weaponCard.y + 304f + rapidExtra,
                    weaponCard.width - 24f,
                    18f
                ),
                "Gun tweaks work only for host / solo."
            );

            float statusY = secondRowY - area.y + 328f + rapidExtra + 8f;
            DrawStatus(area, statusY);
        }

        // ============================================================
        // RAPID FIRE GEAR + SETTINGS DRAWER
        // ============================================================
        // Rapid Fire gear: same unified gear button and sliding in-menu
        // drawer as every other gear (the old popup window is gone).
        private void DrawRapidFireGear(Rect row, float drawerT)
        {
            if (DrawGearButton(
                    new Rect(row.xMax - 20f, row.y, 20f, 20f),
                    ref rapidGearHover, drawerT))
            {
                rapidFireDrawerOpen = !rapidFireDrawerOpen;
                featureStatus = rapidFireDrawerOpen
                    ? "Rapid Fire settings opened."
                    : "Rapid Fire settings closed.";
            }
        }

        // Rapid Fire gear drawer: "Hold to Fire" and the fire-rate slider that
        // used to open in a separate floating window.
        private void DrawRapidFireDrawer(Rect card, float top, float t)
        {
            DrawGearDrawerHost(card, top, t, RapidFireDrawerHeight, gunRapidFire, (slide, width) =>
            {
                Rect holdFireRow = HostSlot(new Rect(12f, 6f + slide, width - 24f, 20f));
                DrawToggle(holdFireRow, "Hold to Fire", ref gunHoldFire);
                DrawHostBadge(holdFireRow);

                // Fire rate: stored in seconds, shown in milliseconds (1-100 ms).
                float sliderY = 33f + slide;
                GUI.Label(new Rect(12f, sliderY, 104f, 22f), Loc.T("Fire rate"), bodyStyle);

                float next = GUI.HorizontalSlider(
                    new Rect(116f, sliderY + 6f, width - 196f, 12f),
                    gunRapidFireCooldown,
                    0.001f,
                    0.1f,
                    modernSliderStyle,
                    modernSliderThumbStyle);
                gunRapidFireCooldown =
                    Mathf.Round(Mathf.Clamp(next, 0.001f, 0.1f) * 1000f) / 1000f;

                if (IsRepaintEvent())
                {
                    DrawSliderValueChip(
                        new Rect(width - 72f, sliderY + 1f, 60f, 20f),
                        Mathf.Round(gunRapidFireCooldown * 1000f) + " ms");
                }
            });
        }
        // ============================================================
        // MEDKIT PICKER
        // ============================================================

        private const float MedkitRowHeight = 26f;
        private const float MedkitRowGap = 3f;
        private const float MedkitListHeight = 128f;

        private void DrawMedkitCard(Rect card)
        {
            DrawCard(card, "MEDKITS");

            if (medkitNameStyle == null)
            {
                medkitNameStyle = new GUIStyle(bodyStyle);
                medkitNameStyle.alignment = TextAnchor.MiddleLeft;
                medkitNameStyle.wordWrap = false;
                medkitNameStyle.clipping = TextClipping.Clip;
            }

            if (medkitDetailStyle == null)
            {
                medkitDetailStyle = new GUIStyle(featureStatusStyle ?? bodyStyle);
                medkitDetailStyle.alignment = TextAnchor.MiddleRight;
                medkitDetailStyle.wordWrap = false;
                medkitDetailStyle.clipping = TextClipping.Clip;
            }

            if (medkitHintStyle == null)
            {
                medkitHintStyle = new GUIStyle(medkitDetailStyle);
                medkitHintStyle.alignment = TextAnchor.MiddleCenter;
            }

            int count = medkitEntries.Count;
            bool hasMedkits = count > 0;

            GUI.Label(
                new Rect(card.x + 12f, card.y + 34f, card.width - 24f, 16f),
                hasMedkits ? Loc.T("Available medkits: ") + count : Loc.T("No medkits available"),
                featureStatusStyle ?? bodyStyle
            );

            // List well.
            Rect listArea = new Rect(card.x + 12f, card.y + 54f, card.width - 24f, MedkitListHeight);
            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.86f);
            DrawRoundedSurface(listArea, fieldBackground);
            GUI.color = previous;
            DrawCardDivider(new Rect(listArea.x, listArea.y, listArea.width, 1f));
            DrawCardDivider(new Rect(listArea.x, listArea.yMax - 1f, listArea.width, 1f));

            MedkitEntry selectedEntry = null;

            if (!hasMedkits)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(listArea, Loc.T("Nothing to use right now.\nMedkits found in the level will appear here."),
                    medkitHintStyle);
                GUI.color = previous;
            }
            else
            {
                float contentHeight = count * (MedkitRowHeight + MedkitRowGap);
                bool needsScroll = contentHeight > listArea.height;
                float innerWidth = listArea.width - (needsScroll ? 16f : 0f);

                medkitListScroll = GUI.BeginScrollView(
                    listArea,
                    medkitListScroll,
                    new Rect(0f, 0f, innerWidth, contentHeight),
                    false,
                    needsScroll
                );

                Event current = Event.current;

                for (int i = 0; i < count; i++)
                {
                    MedkitEntry entry = medkitEntries[i];
                    if (entry == null || entry.Pack == null)
                        continue;

                    bool selected = entry.Pack == selectedMedkit;
                    if (selected)
                        selectedEntry = entry;

                    Rect row = new Rect(
                        0f,
                        i * (MedkitRowHeight + MedkitRowGap) + 1f,
                        innerWidth,
                        MedkitRowHeight
                    );

                    bool hover = current != null && row.Contains(current.mousePosition);

                    if (current != null && current.type == EventType.MouseDown &&
                        current.button == 0 && hover)
                    {
                        selectedMedkit = entry.Pack;
                        selected = true;
                        selectedEntry = entry;
                        current.Use();
                    }

                    if (current != null && current.type == EventType.Repaint)
                    {
                        Color accent = UIThemeStyleRender.Accent;

                        if (selected || hover)
                        {
                            GUI.color = new Color(1f, 1f, 1f, selected ? 0.48f : 0.22f);
                            DrawRoundedSurface(row, selected ? buttonActiveBackground : buttonHoverBackground);
                        }

                        if (selected)
                        {
                            GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f);
                            GUI.DrawTexture(
                                new Rect(row.x, row.y, 3f, row.height),
                                Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                        }

                        // Monochrome medkit glyph on a small glass tile.
                        Rect tile = new Rect(row.x + 9f, row.y + 5f, 16f, 16f);
                        GUI.color = Color.white;
                        DrawRoundedSurface(tile, buttonActiveBackground);
                        GUI.color = new Color(0.92f, 0.92f, 0.94f, 1f);
                        GUI.DrawTexture(new Rect(tile.x + 3f, tile.y + 6.5f, 10f, 3f),
                            Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                        GUI.DrawTexture(new Rect(tile.x + 6.5f, tile.y + 3f, 3f, 10f),
                            Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

                        GUI.color = Color.white;

                        string detail =
                            (entry.HealAmount > 0.5f
                                ? "+" + Mathf.RoundToInt(entry.HealAmount) + " HP  •  "
                                : string.Empty) +
                            Mathf.RoundToInt(entry.Distance) + "m";

                        GUI.Label(
                            new Rect(row.x + 32f, row.y, row.width - 130f, row.height),
                            entry.Name,
                            medkitNameStyle);
                        GUI.Label(
                            new Rect(row.xMax - 100f, row.y, 94f, row.height),
                            detail,
                            medkitDetailStyle);
                    }
                }

                GUI.EndScrollView();
                GUI.color = previous;
            }

            // Selection caption.
            string caption = selectedEntry != null
                ? "Selected: " + selectedEntry.Name +
                  (selectedEntry.HealAmount > 0.5f
                      ? "  (+" + Mathf.RoundToInt(selectedEntry.HealAmount) + " HP)"
                      : string.Empty)
                : (hasMedkits ? "Select a medkit from the list." : "—");

            GUI.Label(
                new Rect(card.x + 12f, card.y + 186f, card.width - 24f, 16f),
                caption,
                featureStatusStyle ?? bodyStyle
            );

            bool canUse = hasMedkits && selectedEntry != null;

            if (DrawActionButton(
                new Rect(card.x + 12f, card.y + 206f, card.width - 24f, 25f),
                hasMedkits ? "Use Selected Medkit" : "No Medkits Available",
                UIThemeStyleRender.Accent,
                canUse))
            {
                UseSelectedMedkit();
            }

            if (DrawActionButton(
                new Rect(card.x + 12f, card.y + 236f, card.width - 24f, 25f),
                "Heal to maximum",
                UIThemeStyleRender.Accent))
            {
                HealLocalPlayerToMax();
            }

            DrawCardDescription(
                new Rect(card.x + 12f, card.y + 267f, card.width - 24f, 30f),
                "Use Selected Medkit — consume the chosen medkit.\nHeal to maximum — restore HP to max."
            );
        }

        // ============================================================
        // UPGRADES TAB (full upgrade manager)
        // ============================================================

        private int GetAppliedUpgradeCount(int upgradeId)
        {
            try
            {
                StatsManager stats = StatsManager.instance;
                if (stats == null)
                    return 0;

                RefreshLocalPlayer(false);
                if (string.IsNullOrEmpty(localSteamId))
                    return 0;

                string upgradeName;
                switch (upgradeId)
                {
                    case 0: upgradeName = "playerUpgradeHealth"; break;
                    case 1: upgradeName = "playerUpgradeStamina"; break;
                    case 2: upgradeName = "playerUpgradeExtraJump"; break;
                    case 3: upgradeName = "playerUpgradeMapPlayerCount"; break;
                    case 4: upgradeName = "playerUpgradeLaunch"; break;
                    case 5: upgradeName = "playerUpgradeTumbleClimb"; break;
                    case 6: upgradeName = "playerUpgradeDeathHeadBattery"; break;
                    case 7: upgradeName = "playerUpgradeTumbleWings"; break;
                    case 8: upgradeName = "playerUpgradeSpeed"; break;
                    case 9: upgradeName = "playerUpgradeCrouchRest"; break;
                    case 10: upgradeName = "playerUpgradeStrength"; break;
                    case 11: upgradeName = "playerUpgradeThrow"; break;
                    case 12: upgradeName = "playerUpgradeRange"; break;
                    default: return 0;
                }

                Dictionary<string, int> upgrades = stats.FetchPlayerUpgrades(localSteamId);
                if (upgrades == null)
                    return 0;

                int count;
                return upgrades.TryGetValue(upgradeName, out count)
                    ? Mathf.Max(0, count)
                    : 0;
            }
            catch
            {
                return 0;
            }
        }

        // ============================================================
        // MOVEMENT
        // ============================================================

        private void DrawMovementTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Movement",
                "Speed, jumping, and physics."
            );

            float cardTop = area.y + 49f;

            Rect moveCard = new Rect(
                area.x,
                cardTop,
                area.width,
                263f
            );

            DrawCard(moveCard, "MOVEMENT");

            bool requestedNoclip = noclipEnabled;
            DrawToggle(
                new Rect(
                    moveCard.x + 12f,
                    moveCard.y + 35f,
                    moveCard.width - 24f,
                    20f
                ),
                NoclipToggleLabel,
                ref requestedNoclip
            );
            if (requestedNoclip != noclipEnabled)
                SetNoclipEnabled(requestedNoclip);

            DrawToggle(
                new Rect(
                    moveCard.x + 12f,
                    moveCard.y + 58f,
                    moveCard.width - 24f,
                    20f
                ),
                "Infinite Jumps",
                ref infiniteJumps
            );

            // Anti-Knockback moved to SELF -> STATS on user request.

            Rect inner = new Rect(
                moveCard.x + 12f,
                moveCard.y + 84f,
                moveCard.width - 24f,
                174f
            );

            DrawSlider(inner, 0f, "Walking", ref walkSpeedMultiplier, 0.5f, 3f, "0.00x");
            DrawSlider(inner, 26f, "Crawling", ref crouchSpeedMultiplier, 0.5f, 3f, "0.00x");
            DrawSlider(inner, 52f, "Sprinting", ref sprintSpeedMultiplier, 0.5f, 3f, "0.00x");
            DrawSlider(inner, 78f, "Jump Force", ref jumpForceMultiplier, 0.5f, 3f, "0.00x");
            DrawSlider(inner, 104f, "Gravity", ref gravityMultiplier, 0.1f, 3f, "0.00x");
            DrawSlider(inner, 130f, "Fly Speed", ref noclipSpeed, 2f, 35f, "0.0");

            DrawCardDescription(
                new Rect(inner.x, inner.y + 157f, inner.width, 14f),
                "WASD: move  |  Space/Ctrl: up/down  |  Shift: boost"
            );

            float tumbleY = cardTop + 275f;

            Rect tumbleCard = new Rect(
                area.x,
                tumbleY,
                area.width,
                78f
            );

            DrawCard(tumbleCard, "TUMBLE");

            GUI.Label(
                new Rect(
                    tumbleCard.x + 12f,
                    tumbleCard.y + 32f,
                    tumbleCard.width - 24f,
                    18f
                ),
                Loc.T("Fall hotkey: G"),
                bodyStyle
            );

            if (DrawActionButton(
                new Rect(
                    tumbleCard.x + 12f,
                    tumbleCard.y + 51f,
                    tumbleCard.width - 24f,
                    22f
                ),
                "Allow falling now (G)",
                UIThemeStyleRender.Accent))
            {
                ApplyManualTumble();
            }

            float statusY = tumbleY - area.y + 78f + 8f;
            DrawStatus(area, statusY);
        }

        // ============================================================
        // PLAYER TAB (P1 Master-Detail) - list left, selected player right.
        // Team-wide assists live in the pinned bar above the panels, so the
        // detail card never has to move and the list keeps the full height.
        // All actions/logic are unchanged: Heal / Revive / Kill / TP /
        // TP to Me / Auto-Heal per player, Auto-Revive Team and TP All.
        // ============================================================

        private PlayerAvatar playerPopupTarget; // detail-card target (legacy name kept)
        private const float PlayerHeaderH = 49f;
        private const float PlayerBlockGap = 8f;
        private const float PlayerTeamBarH = 42f;
        private const float PlayerPanelGap = 10f;
        private const float PlayerPanelMinH = 340f;
        private const float PlayerRowH = 44f;
        private const float PlayerRowPitch = 49f;
        private const float PlayerStatusH = 28f;
        private const float PlayerBottomPad = 12f;

        private GUIStyle playerNameStyle;
        private GUIStyle playerSmallStyle;
        private GUIStyle playerValueStyle;
        private GUIStyle playerAvatarStyle;

        // PlayerHealth members are resolved once instead of a hierarchy walk
        // on every repaint of every row.
        private static bool playerHealthMembersResolved;
        private static MemberInfo playerHealthCurrentMember;
        private static MemberInfo playerHealthMaxMember;

        private float GetPlayerTabContentHeight()
        {
            float needed = PlayerHeaderH + PlayerBlockGap + PlayerTeamBarH + PlayerPanelGap +
                           PlayerPanelMinH + PlayerBlockGap + PlayerStatusH + PlayerBottomPad;
            // Fill the window like the ESP tab, so the panels stretch instead
            // of leaving a scroll gap at the minimum window size.
            return Mathf.Max(needed, mainWindowRect.height - 72f);
        }

        private void EnsurePlayerTabStyles()
        {
            if (playerNameStyle != null)
                return;

            GUIStyle baseStyle = bodyStyle != null ? bodyStyle : GUI.skin.label;
            playerNameStyle = new GUIStyle(baseStyle)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            playerNameStyle.normal.textColor = Color.white;

            playerSmallStyle = new GUIStyle(baseStyle)
            {
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            playerSmallStyle.normal.textColor = Color.white;

            playerValueStyle = new GUIStyle(baseStyle)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleRight,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            playerValueStyle.normal.textColor = Color.white;

            playerAvatarStyle = new GUIStyle(baseStyle)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            playerAvatarStyle.normal.textColor = Color.white;
        }

        // Flat card surface without a title (team bar / lobby header strip).
        // Shared by the Players and Lobby tabs.
        private void DrawFlatSurface(Rect rect)
        {
            if (!IsRepaintEvent() || panelBackground == null)
                return;

            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(menuOpacity / 0.96f));
            DrawRoundedSurface(rect, panelBackground);
            GUI.color = new Color(1f, 1f, 1f, 0.045f);
            DrawRoundedSurface(rect, surfaceRingCard);
            GUI.color = Color.white;
        }

        private static MemberInfo ResolvePlayerHealthMember(string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                FieldInfo field = FindInstanceFieldInHierarchy(typeof(PlayerHealth), names[i]);
                if (field != null)
                    return field;

                PropertyInfo property = typeof(PlayerHealth).GetProperty(
                    names[i],
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (property != null && property.CanRead)
                    return property;
            }
            return null;
        }

        private static float ReadPlayerHealthMember(MemberInfo member, PlayerHealth health)
        {
            if (member == null || health == null)
                return 0f;

            try
            {
                object value = member is FieldInfo field
                    ? field.GetValue(health)
                    : ((PropertyInfo)member).GetValue(health, null);
                return Convert.ToSingle(value);
            }
            catch
            {
                return 0f;
            }
        }

        // Returns -1 when the game exposes no readable health for this player.
        private static float GetPlayerHealthFraction(PlayerAvatar player, out float current, out float max)
        {
            current = 0f;
            max = 0f;
            if (player == null)
                return -1f;

            PlayerHealth health = ResolvePlayerHealth(player);
            if (health == null)
                return -1f;

            if (!playerHealthMembersResolved)
            {
                playerHealthMembersResolved = true;
                playerHealthCurrentMember = ResolvePlayerHealthMember(
                    new[] { "health", "healthCurrent", "currentHealth" });
                playerHealthMaxMember = ResolvePlayerHealthMember(
                    new[] { "maxHealth", "healthMax", "maxHealthValue" });
            }

            current = Mathf.Max(0f, ReadPlayerHealthMember(playerHealthCurrentMember, health));
            max = Mathf.Max(0f, ReadPlayerHealthMember(playerHealthMaxMember, health));
            if (max <= 0f)
                return -1f;

            return Mathf.Clamp01(current / max);
        }

        private float GetPlayerDistance(PlayerAvatar player)
        {

            Transform mine = ResolvePlayerTransform(localPlayer);
            Transform theirs = ResolvePlayerTransform(player);
            if (mine == null || theirs == null)
                return -1f;

            return Vector3.Distance(mine.position, theirs.position);
        }

        private static string GetPlayerInitial(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "?";

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsLetterOrDigit(c))
                    return char.ToUpperInvariant(c).ToString();
            }
            return "?";
        }

        private static Color GetPlayerStatusColor(float fraction, bool dead)
        {
            if (dead)
                return new Color(0.95f, 0.38f, 0.35f, 1f);

            Color accent = UIThemeStyleRender.Accent;
            if (fraction >= 0f && fraction <= 0.3f)
                return Color.Lerp(accent, new Color(1f, 0.72f, 0.22f), 0.55f);

            return accent;
        }

        private void DrawPlayerAvatarChip(Rect rect, string name, bool selected, bool dead)
        {
            if (!IsRepaintEvent())
                return;

            Color accent = UIThemeStyleRender.Accent;
            Color previous = GUI.color;
            GUI.color = Color.white;
            DrawRoundedSurface(rect, selected ? buttonActiveBackground : buttonBackground);

            if (selected || dead)
            {
                Color tint = dead ? new Color(0.95f, 0.38f, 0.35f, 1f) : accent;
                GUI.color = new Color(tint.r, tint.g, tint.b, selected ? 0.28f : 0.16f);
                DrawRoundedSurface(rect, surfaceRingControl);
            }

            GUI.color = dead
                ? new Color(1f, 0.72f, 0.68f, 1f)
                : UIThemeStyleRender.TextHeader;
            GUI.Label(rect, GetPlayerInitial(name), playerAvatarStyle ?? bodyStyle);
            GUI.color = previous;
        }

        // Small HP bar: dim track + status-tinted fill. Unknown health draws
        // only the track (fraction < 0).
        private void DrawPlayerHealthBar(Rect rect, float fraction, bool dead)
        {
            if (!IsRepaintEvent() || rect.width < 4f || rect.height < 2f)
                return;

            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.14f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

            if (fraction > 0f)
            {
                Color fill = GetPlayerStatusColor(fraction, dead);
                GUI.color = new Color(fill.r, fill.g, fill.b, 0.92f);
                GUI.DrawTexture(
                    new Rect(rect.x, rect.y, rect.width * fraction, rect.height),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            GUI.color = previous;
        }

        private static string FormatPlayerHealthText(float fraction, float current, float max, bool dead)
        {
            if (dead)
                return max > 0f
                    ? "0 / " + Mathf.RoundToInt(max) + " HP"
                    : "DEAD";
            if (fraction < 0f || max <= 0f)
                return "Alive";

            return Mathf.RoundToInt(current) + " / " + Mathf.RoundToInt(max) +
                   " HP (" + Mathf.RoundToInt(fraction * 100f) + "%)";
        }

        private static string FormatPlayerDistance(float distance)
        {
            if (distance < 0f)
                return "";
            return Mathf.RoundToInt(distance) + " m";
        }

        private void DrawPlayerTab(Rect area)
        {
            EnsurePlayerTabStyles();
            DrawPageHeader(
                area,
                "Players",
                "Select a player on the left - actions stay on the right. Team assists are pinned above."
            );

            float y = area.y + PlayerHeaderH + PlayerBlockGap;

            Rect teamBar = new Rect(area.x, y, area.width, PlayerTeamBarH);
            DrawPlayerTeamBar(teamBar);
            y = teamBar.yMax + PlayerPanelGap;

            float statusTop = area.yMax - PlayerStatusH;
            float panelsH = Mathf.Max(PlayerPanelMinH, statusTop - PlayerBlockGap - y);

            float listW = Mathf.Clamp(area.width * 0.38f, 210f, 310f);
            if (area.width - listW - PlayerPanelGap < 240f)
                listW = Mathf.Max(160f, area.width - 240f - PlayerPanelGap);

            Rect listCard = new Rect(area.x, y, listW, panelsH);
            Rect detailCard = new Rect(
                listCard.xMax + PlayerPanelGap,
                y,
                Mathf.Max(180f, area.width - listW - PlayerPanelGap),
                panelsH);

            // Drop / repair the selection when the player left the list.
            if (playerPopupTarget != null && !playerEntries.Contains(playerPopupTarget))
                playerPopupTarget = null;
            if (playerPopupTarget == null && playerEntries.Count > 0)
            {
                playerPopupTarget = playerEntries[0];
                selectedPlayerIndex = 0;
            }

            DrawCard(listCard, "PLAYER LIST");
            DrawPlayerList(listCard);
            DrawCard(detailCard, "SELECTED PLAYER");
            DrawPlayerDetail(detailCard);

            DrawStatus(area, statusTop - area.y);
        }

        private void DrawPlayerTeamBar(Rect bar)
        {
            DrawFlatSurface(bar);

            float x = bar.x + 12f;
            float w = bar.width - 24f;
            float by = bar.y + (bar.height - 28f) * 0.5f;

            // Wide enough for both "TEAM" and Russian "КОМАНДА" without clipping.
            if (IsRepaintEvent())
            {
                GUI.color = UIThemeStyleRender.TextMuted;
                GUI.Label(new Rect(x, by, 56f, 28f), Loc.T("TEAM"), featureStatusStyle ?? bodyStyle);
                GUI.color = Color.white;
            }
            x += 60f;
            w -= 60f;

            float gap = 8f;
            float toggleW = Mathf.Clamp(w * 0.36f, 178f, 224f);
            float buttonsW = Mathf.Max(140f, w - toggleW - gap);
            float btnW = (buttonsW - gap) * 0.5f;

            Rect reviveRect = HostSlot(new Rect(x, by, toggleW, 28f));
            DrawToggle(reviveRect, "Auto-Revive Team", ref autoReviveTeam);
            DrawHostBadge(reviveRect);

            float bx = x + toggleW + gap;
            Rect allMeBtn = HostSlot(new Rect(bx, by, btnW, 28f));
            if (DrawActionButton(allMeBtn, "TP All To Me", UIThemeStyleRender.Accent))
                TeleportAllPlayersCore(true);
            DrawHostBadge(allMeBtn);

            Rect truckBtn = HostSlot(new Rect(bx + btnW + gap, by, btnW, 28f));
            if (DrawActionButton(truckBtn, "TP All To Truck", UIThemeStyleRender.Accent))
                TeleportAllPlayersCore(false);
            DrawHostBadge(truckBtn);
        }

        private void DrawPlayerList(Rect card)
        {
            float x = card.x + 12f;
            float w = card.width - 24f;
            float top = card.y + 36f;

            bool repaint = IsRepaintEvent();

            if (playerEntries.Count == 0)
            {
                if (repaint)
                {
                    GUI.color = UIThemeStyleRender.TextHeader;
                    GUI.Label(new Rect(x, top + 10f, w, 18f), Loc.T("No other players found."), playerSmallStyle ?? bodyStyle);
                    GUI.color = UIThemeStyleRender.TextMuted;
                    GUI.Label(
                        new Rect(x, top + 30f, w, 30f),
                        Loc.T("Players appear here once the level has loaded."),
                        featureStatusStyle ?? bodyStyle);
                    GUI.color = Color.white;
                }
                return;
            }

            int deadCount = 0;
            if (repaint)
            {
                for (int i = 0; i < playerEntries.Count; i++)
                {
                    PlayerAvatar p = playerEntries[i];
                    if (p != null && IsPlayerDeadSet(p))
                        deadCount++;
                }

                GUI.color = UIThemeStyleRender.TextMuted;
                GUI.Label(
                    new Rect(x, top, w, 14f),
                    playerEntries.Count + Loc.T(" players") + (deadCount > 0 ? Loc.T(" · ") + deadCount + Loc.T(" dead") : Loc.T("")),
                    featureStatusStyle ?? bodyStyle);
                GUI.color = Color.white;
            }

            float listTop = top + 18f;
            Rect listArea = new Rect(x, listTop, w, card.yMax - 12f - listTop);
            float contentHeight = playerEntries.Count * PlayerRowPitch - 5f;
            bool needsScroll = contentHeight > listArea.height;
            float innerWidth = w - (needsScroll ? 16f : 0f);

            // A click outside the visible list must not reach a hidden row.
            bool pointerInside = Event.current == null || listArea.Contains(Event.current.mousePosition);

            playerListScroll = GUI.BeginScrollView(
                listArea,
                playerListScroll,
                new Rect(0f, 0f, innerWidth, contentHeight),
                false,
                needsScroll);

            bool canClick = pointerInside || Event.current.type != EventType.MouseDown;
            int first;
            int last;
            GetVisibleRows(playerListScroll.y, listArea.height, PlayerRowPitch, playerEntries.Count, out first, out last);
            if (!canClick)
                last = first - 1;

            for (int i = first; i <= last; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null)
                    continue;

                Rect row = new Rect(0f, i * PlayerRowPitch, innerWidth, PlayerRowH);
                if (DrawPlayerListRow(row, player, player == playerPopupTarget))
                {
                    playerPopupTarget = player;
                    selectedPlayerIndex = i;
                }
            }

            GUI.EndScrollView();
        }

        private bool DrawPlayerListRow(Rect row, PlayerAvatar player, bool selected)
        {
            Event e = Event.current;
            string key = "playerrow";
            int id = player.GetInstanceID();
            bool hovered = e != null && row.Contains(e.mousePosition);
            bool clicked = false;

            if (e != null && e.type == EventType.MouseDown && e.button == 0 && hovered)
            {
                e.Use();
                clicked = true;
                Anim.TriggerPress(row, key, id, Anim.KindButtonPress);
            }

            if (e == null || e.type != EventType.Repaint)
                return clicked;

            bool dead = IsPlayerDeadSet(player);
            string name = GetPlayerDisplayName(player);
            float current;
            float max;
            float fraction = GetPlayerHealthFraction(player, out current, out max);
            float distance = GetPlayerDistance(player);

            float hoverBlend = Anim.HoverProgress(row, key, id, hovered, Anim.KindButtonHover);
            float pressBlend = Anim.PressProgress(row, key, id, Anim.KindButtonPress);

            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;
            GUI.color = Color.white;
            DrawRoundedSurface(row, selected ? buttonActiveBackground : buttonBackground);

            if (hoverBlend > 0.001f)
            {
                GUI.color = new Color(1f, 1f, 1f, hoverBlend * 0.55f);
                DrawRoundedSurface(row, buttonHoverBackground);
            }

            if (pressBlend > 0.001f)
            {
                GUI.color = new Color(1f, 1f, 1f, pressBlend * 0.35f);
                DrawRoundedSurface(row, buttonActiveBackground);
            }

            if (selected)
            {
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.30f + hoverBlend * 0.25f);
                DrawRoundedSurface(row, surfaceRingControl);
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f);
                GUI.DrawTexture(new Rect(row.x + 1f, row.y + 6f, 2f, row.height - 12f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            // Avatar chip.
            DrawPlayerAvatarChip(new Rect(row.x + 8f, row.y + 8f, 28f, 28f), name, selected, dead);

            float textX = row.x + 44f;
            float statusW = 56f;
            float textW = Mathf.Max(30f, row.width - (textX - row.x) - statusW - 10f);

            GUI.color = selected
                ? UIThemeStyleRender.TextHeader
                : Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader,
                    Mathf.Clamp01(0.45f + hoverBlend * 0.55f));
            if (dead && !selected)
                GUI.color = Color.Lerp(GUI.color, new Color(0.95f, 0.55f, 0.50f, 1f), 0.45f);
            GUI.Label(new Rect(textX, row.y + 3f, textW, 16f), name, playerNameStyle ?? bodyStyle);

            // Status (top-right) + health/distance line under the name.
            Color status = GetPlayerStatusColor(fraction, dead);
            GUI.color = status;
            GUI.Label(
                new Rect(row.xMax - statusW - 8f, row.y + 3f, statusW, 16f),
                dead ? Loc.T("DEAD") : Loc.T("Alive"),
                playerValueStyle ?? bodyStyle);

            float barW = Mathf.Max(36f, textW * 0.55f);
            DrawPlayerHealthBar(new Rect(textX, row.y + 24f, barW, 4f), dead ? 0f : fraction, dead);

            string detail = dead
                ? FormatPlayerHealthText(0f, current, max, true)
                : (fraction >= 0f
                    ? Mathf.RoundToInt(fraction * 100f) + "% HP"
                    : "Alive");
            string dist = FormatPlayerDistance(distance);
            if (dist.Length > 0)
                detail += " · " + dist;

            GUI.color = UIThemeStyleRender.TextMuted;
            GUI.Label(
                new Rect(textX + barW + 7f, row.y + 19f,
                    Mathf.Max(24f, row.xMax - (textX + barW + 7f) - 8f), 14f),
                detail,
                playerSmallStyle ?? bodyStyle);

            GUI.color = previous;
            return clicked;
        }

        private void DrawPlayerDetail(Rect card)
        {
            float x = card.x + 12f;
            float w = card.width - 24f;
            float y = card.y + 36f;
            bool repaint = IsRepaintEvent();
            PlayerAvatar player = playerPopupTarget;

            // Footnote is pinned to the card bottom so a tall window stretches
            // the empty middle instead of leaving dead space under the actions.
            float footY = card.yMax - 32f;

            if (player == null)
            {
                if (repaint)
                {
                    GUI.color = UIThemeStyleRender.TextHeader;
                    GUI.Label(new Rect(x, y + 8f, w, 18f), Loc.T("No player selected."), playerNameStyle ?? bodyStyle);
                    GUI.color = UIThemeStyleRender.TextMuted;
                    GUI.Label(
                        new Rect(x, y + 30f, w, 30f),
                        playerEntries.Count == 0
                            ? Loc.T("No other players found.")
                            : Loc.T("Select a player on the left to see actions."),
                        playerSmallStyle ?? bodyStyle);
                    GUI.color = Color.white;
                }
                return;
            }

            bool dead = IsPlayerDeadSet(player);
            string name = GetPlayerDisplayName(player);
            float current;
            float max;
            float fraction = GetPlayerHealthFraction(player, out current, out max);
            float distance = GetPlayerDistance(player);
            Color accent = UIThemeStyleRender.Accent;

            // Header: avatar, name, actor/distance meta, status.
            DrawPlayerAvatarChip(new Rect(x, y, 38f, 38f), name, true, dead);

            float headX = x + 48f;
            float headW = w - 48f;
            if (repaint)
            {
                Color previous = GUI.color;
                GUI.color = UIThemeStyleRender.TextHeader;
                GUI.Label(new Rect(headX, y, Mathf.Max(40f, headW - 76f), 20f),
                    name, playerNameStyle ?? bodyStyle);

                GUI.color = GetPlayerStatusColor(fraction, dead);
                GUI.Label(new Rect(headX + headW - 72f, y + 1f, 72f, 18f),
                    dead ? Loc.T("DEAD") : Loc.T("Alive"), playerValueStyle ?? bodyStyle);

                string meta = FormatPlayerDistance(distance);
                int actor = 0;
                try
                {
                    if (player.photonView != null && player.photonView.Owner != null)
                        actor = player.photonView.Owner.ActorNumber;
                }
                catch { }
                if (actor > 0)
                    meta = "#" + actor + (meta.Length > 0 ? " · " + meta + " away" : "");
                else if (meta.Length > 0)
                    meta += " away";

                GUI.color = UIThemeStyleRender.TextMuted;
                GUI.Label(new Rect(headX, y + 21f, headW, 15f), meta, playerSmallStyle ?? bodyStyle);
                GUI.color = previous;
            }
            y += 48f;

            // Health label + bar.
            if (repaint)
            {
                Color previous = GUI.color;
                GUI.color = UIThemeStyleRender.TextMuted;
                GUI.Label(new Rect(x, y, 80f, 15f), Loc.T("HEALTH"), featureStatusStyle ?? bodyStyle);
                GUI.color = UIThemeStyleRender.TextHeader;
                GUI.Label(new Rect(x, y - 1f, w, 16f),
                    FormatPlayerHealthText(fraction, current, max, dead),
                    playerValueStyle ?? bodyStyle);
                GUI.color = previous;
            }
            y += 17f;
            DrawPlayerHealthBar(new Rect(x, y, w, 6f), dead ? 0f : fraction, dead);
            y += 14f;

            DrawCardDivider(new Rect(x, y, w, 1f));
            y += 10f;

            // Actions: two-column grid, Kill separated as a danger row.
            float gap = 8f;
            float btnH = 32f;
            float colW = (w - gap) * 0.5f;

            Rect healBtn = HostSlot(new Rect(x, y, colW, btnH));
            if (DrawActionButton(healBtn, "Heal", accent, !dead))
                HealPlayerDirect(player);
            DrawHostBadge(healBtn);

            Rect reviveBtn = HostSlot(new Rect(x + colW + gap, y, colW, btnH));
            if (DrawActionButton(reviveBtn, "Revive", accent, dead))
                RevivePlayerDirect(player);
            DrawHostBadge(reviveBtn);
            y += btnH + gap;

            Rect tpBtn = new Rect(x, y, colW, btnH);
            if (DrawActionButton(tpBtn, "TP to Player", accent))
                TeleportToPlayerDirect(player);

            Rect tpMeBtn = HostSlot(new Rect(x + colW + gap, y, colW, btnH));
            if (DrawActionButton(tpMeBtn, "TP to Me", accent))
                TeleportPlayerToMeDirect(player);
            DrawHostBadge(tpMeBtn);
            y += btnH + gap;

            Rect killBtn = HostSlot(new Rect(x, y, w, btnH));
            if (DrawActionButton(killBtn, "Kill", new Color(0.95f, 0.36f, 0.38f, 1f), !dead))
                KillPlayerDirect(player);
            DrawHostBadge(killBtn);
            y += btnH + 10f;

            // Per-player Auto-Heal toggle.
            bool autoHeal = playerAutoHealIds.Contains(player.GetInstanceID());
            Rect autoHealRow = HostSlot(new Rect(x, y, w, 28f));
            DrawToggle(autoHealRow, "Auto-Heal", ref autoHeal);
            DrawHostBadge(autoHealRow);

            if (autoHeal)
                playerAutoHealIds.Add(player.GetInstanceID());
            else
                playerAutoHealIds.Remove(player.GetInstanceID());
            y += 28f + 2f;

            DrawCardDescription(
                new Rect(x, y, w, 15f),
                "Keeps this player topped up while the toggle is on.");

            if (repaint && footY > y + 18f)
            {
                DrawCardDivider(new Rect(x, footY - 6f, w, 1f));
                DrawRestrictionNote(
                    new Rect(x, footY, w, 15f),
                    "Heal · Revive · Kill · TP to Me: host / solo only. TP to Player is local.");
            }
        }


        // ============================================================
        // WORLD TAB (Item Tools only)
        // ============================================================

        // ============================================================
        // COSMETICS TAB
        // ============================================================

        private void DrawCosmeticsTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Cosmetics",
                "All player cosmetics, organized by in-game category and type."
            );

            RefreshCosmeticCatalogIfNeeded();

            float cardTop = area.y + 49f;

            // Compact actions row — existing functionality preserved.
            Rect actions = new Rect(
                area.x,
                cardTop,
                area.width,
                34f
            );

            if (DrawActionButton(
                new Rect(actions.x, actions.y, 142f, 26f),
                "Unlock All",
                UIThemeStyleRender.Accent))
            {
                UnlockAllCosmetics();
                cosmeticCatalogTimer = 0f;
            }

            if (DrawActionButton(
                new Rect(actions.x + 148f, actions.y, 142f, 26f),
                "Reset Cosmetics",
                UIThemeStyleRender.Accent))
            {
                ResetCosmetics();
                cosmeticCatalogTimer = 0f;
            }

            GUI.Label(
                new Rect(
                    actions.x + 300f,
                    actions.y,
                    Mathf.Max(100f, actions.width - 300f),
                    26f
                ),
                cosmeticCatalogEntries.Count + Loc.T(" / ") + cosmeticAllCatalogEntries.Count + Loc.T(" items  |  ") + GetCosmeticIconStatus(),
                bodyStyle
            );

            // RARITY FILTER
            float filterY = cardTop + 42f;
            GUI.Label(
                new Rect(area.x, filterY, 58f, 24f),
                Loc.T("RARITY"),
                sectionStyle
            );

            const float filterGap = 5f;
            const float filterH = 24f;
            float filterX = area.x + 64f;
            float availableFilterW = Mathf.Max(120f, area.width - 64f);
            float filterW = (availableFilterW - filterGap * 4f) / 5f;

            for (int i = 0; i < cosmeticRarityFilterLabels.Length; i++)
            {
                float w = filterW;
                if (i == cosmeticRarityFilterLabels.Length - 1)
                {
                    w = Mathf.Max(86f, area.xMax - filterX);
                }

                Rect filterRect = new Rect(filterX, filterY, w, filterH);
                if (DrawActionButton(
                    filterRect,
                    cosmeticRarityFilterLabels[i],
                    i == cosmeticRarityFilter ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted))
                {
                    if (cosmeticRarityFilter != i)
                    {
                        cosmeticRarityFilter = i;
                        ApplyCosmeticRarityFilter();
                        cosmeticCatalogTimer = 0.35f;
                        cosmeticIconMissing.Clear();
                    }
                }

                if (cosmeticRarityFilter == i)
                {
                    GUI.color = new Color(
                        UIThemeStyleRender.Accent.r,
                        UIThemeStyleRender.Accent.g,
                        UIThemeStyleRender.Accent.b,
                        0.90f
                    );
                    GUI.DrawTexture(
                        new Rect(filterRect.x, filterRect.yMax - 2f, filterRect.width, 2f),
                        Texture2D.whiteTexture,
                        ScaleMode.StretchToFill,
                        true
                    );
                    GUI.color = Color.white;
                }

                filterX += w + filterGap;
                if (filterX >= area.xMax)
                    break;
            }

            float y = filterY + filterH + 12f;

            // Cards consist of drawing (Repaint) and one click button (MouseDown); the other
            // passes have nothing to do here.
            Event current = Event.current;
            if (current != null &&
                (current.type == EventType.Repaint || current.type == EventType.MouseDown))
            {
                EnsureCosmeticSections();

                for (int c = 0; c < CosmeticCategoryOrder.Length; c++)
                {
                    if (!HasCosmeticCategory(c))
                        continue;

                    float categoryHeight;
                    DrawCosmeticCategory(
                        new Rect(area.x, y, area.width, 10f),
                        c,
                        out categoryHeight
                    );

                    y += categoryHeight + 14f;
                }
            }

            if (cosmeticCatalogEntries.Count == 0)
            {
                GUI.Label(
                    new Rect(area.x, y + 8f, area.width, 24f),
                    cosmeticRarityFilter == 0
                        ? Loc.T("Cosmetics catalog has not been found yet.")
                        : Loc.T("No cosmetics found for the selected rarity."),
                    bodyStyle
                );
            }

            DrawStatus(
                area,
                y - area.y + 8f
            );

            cosmeticCatalogTimer -= Time.unscaledDeltaTime;
        }

        private void RefreshCosmeticCatalogIfNeeded()
        {
            if (cosmeticCatalogTimer > 0f && cosmeticAllCatalogEntries.Count > 0)
                return;

            cosmeticCatalogTimer = 1.5f;

            // The entries are static asset data. Rebuild (reflection over every asset + sort)
            // only when the asset list size actually changed, not on a fixed timer.
            if (cosmeticAllCatalogEntries.Count > 0)
            {
                MetaManager metaNow = MetaManager.instance;
                IList currentAssets = metaNow != null
                    ? ReadMemberObjectAny(metaNow, "cosmeticAssets", "cosmetics", "cosmeticAssetList") as IList
                    : null;
                if (currentAssets != null && currentAssets.Count == cosmeticCatalogBuiltAssetCount)
                    return;
            }

            long perfCatalog = System.Diagnostics.Stopwatch.GetTimestamp();
            RefreshCosmeticCatalog();
            PerfLog("cosmetic catalog build (" + cosmeticAllCatalogEntries.Count + " entries)", perfCatalog, 5.0);
        }

        private void RefreshCosmeticCatalog()
        {
            InvalidateCosmeticLayout();
            cosmeticAllCatalogEntries.Clear();
            cosmeticCatalogEntries.Clear();

            MetaManager meta = MetaManager.instance;
            if (meta == null)
                return;

            object assetsObject = ReadMemberObjectAny(meta, "cosmeticAssets", "cosmetics", "cosmeticAssetList");
            IList assets = assetsObject as IList;
            if (assets == null)
            {
                UnityEngine.Debug.LogWarning("[CosmeticCompat] MetaManager.cosmeticAssets not found - the game update renamed it.");
                return;
            }

            IList typeAssets = ReadMemberObjectAny(meta, "cosmeticTypeAssets", "cosmeticTypes") as IList;
            cosmeticCatalogBuiltAssetCount = assets.Count;

            for (int i = 0; i < assets.Count; i++)
            {
                object asset = assets[i];
                if (asset == null)
                    continue;

                string name = ReadMemberObjectAny(asset, "assetName", "displayName", "cosmeticName") as string;
                if (string.IsNullOrWhiteSpace(name))
                {
                    UnityEngine.Object unityObject = asset as UnityEngine.Object;
                    name = unityObject != null ? unityObject.name : null;
                }

                if (string.IsNullOrWhiteSpace(name))
                    name = "Cosmetic #" + i;

                object typeValueObject = ReadMemberObjectAny(asset, "type", "cosmeticType");
                int typeValue = GetEnumOrInt(typeValueObject);

                string typeName = GetCosmeticTypeName(typeAssets, typeValue);
                string category = GetCosmeticCategory(typeAssets, typeValue, typeName);

                int rarity = GetEnumOrInt(ReadMemberObjectAny(asset, "rarity", "cosmeticRarity"));

                cosmeticAllCatalogEntries.Add(new CosmeticCatalogEntry
                {
                    Id = i,
                    Asset = asset,
                    Name = CleanCosmeticLabel(name),
                    Category = category,
                    Type = string.IsNullOrWhiteSpace(typeName) ? "Cosmetic" : CleanCosmeticLabel(typeName),
                    TypeValue = typeValue,
                    Rarity = Mathf.Clamp(rarity, 0, 3)
                });
            }

            cosmeticAllCatalogEntries.Sort(CompareCosmeticEntries);
            ApplyCosmeticRarityFilter();

            try { RunCosmeticCompatCheck(meta, assets, typeAssets); }
            catch { }
        }

        private static object ReadMemberObjectAny(object instance, params string[] names)
        {
            if (instance == null || names == null)
                return null;

            for (int i = 0; i < names.Length; i++)
            {
                object value = ReadMemberObject(instance, names[i]);
                if (value != null)
                {
                    string text = value as string;
                    if (text != null && string.IsNullOrWhiteSpace(text))
                        continue;
                    return value;
                }
            }

            return null;
        }

        private void ApplyCosmeticRarityFilter()
        {
            InvalidateCosmeticLayout();
            cosmeticCatalogEntries.Clear();

            if (cosmeticRarityFilter <= 0)
            {
                cosmeticCatalogEntries.AddRange(cosmeticAllCatalogEntries);
                return;
            }

            int targetRarity = cosmeticRarityFilter - 1;
            for (int i = 0; i < cosmeticAllCatalogEntries.Count; i++)
            {
                CosmeticCatalogEntry entry = cosmeticAllCatalogEntries[i];
                if (entry == null || entry.Rarity != targetRarity)
                    continue;

                cosmeticCatalogEntries.Add(entry);
            }
        }

        private static int CompareCosmeticEntries(CosmeticCatalogEntry a, CosmeticCatalogEntry b)
        {
            int categoryCompare = GetCosmeticCategoryOrder(a.Category).CompareTo(
                GetCosmeticCategoryOrder(b.Category));
            if (categoryCompare != 0)
                return categoryCompare;

            int typeCompare = string.Compare(a.Type, b.Type, StringComparison.OrdinalIgnoreCase);
            if (typeCompare != 0)
                return typeCompare;

            int nameCompare = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (nameCompare != 0)
                return nameCompare;

            return a.Id.CompareTo(b.Id);
        }

        private static int GetCosmeticCategoryOrder(string category)
        {
            switch ((category ?? string.Empty).ToUpperInvariant())
            {
                case "HEAD": return 0;
                case "BODY": return 1;
                case "ARMS": return 2;
                case "LEGS": return 3;
                default: return 4;
            }
        }

        private static string CleanCosmeticLabel(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = value.Replace("_", " ").Replace("-", " ");
            while (value.Contains("  "))
                value = value.Replace("  ", " ");

            return value.Trim();
        }

        private static int GetEnumOrInt(object value)
        {
            if (value == null)
                return -1;

            try
            {
                if (value.GetType().IsEnum)
                    return Convert.ToInt32(value);

                return Convert.ToInt32(value);
            }
            catch
            {
                return -1;
            }
        }

        private string GetCosmeticTypeName(IList typeAssets, int typeValue)
        {
            if (typeAssets == null)
                return "";

            for (int i = 0; i < typeAssets.Count; i++)
            {
                object typeAsset = typeAssets[i];
                if (typeAsset == null)
                    continue;

                int candidate = GetEnumOrInt(ReadMemberObject(typeAsset, "type"));
                if (candidate != typeValue)
                    continue;

                string typeName = ReadMemberString(typeAsset, "typeName");
                if (!string.IsNullOrWhiteSpace(typeName))
                    return typeName;

                object localizedAsset = ReadMemberObject(typeAsset, "localizedName");
                string localized = InvokeLocalizedString(localizedAsset);
                if (!string.IsNullOrWhiteSpace(localized))
                    return localized;

                UnityEngine.Object unityObject = typeAsset as UnityEngine.Object;
                return unityObject != null ? unityObject.name : "";
            }

            return "";
        }

        private string GetCosmeticCategory(IList typeAssets, int typeValue, string typeName)
        {
            if (typeAssets != null)
            {
                for (int i = 0; i < typeAssets.Count; i++)
                {
                    object typeAsset = typeAssets[i];
                    if (typeAsset == null)
                        continue;

                    int candidate = GetEnumOrInt(ReadMemberObject(typeAsset, "type"));
                    if (candidate != typeValue)
                        continue;

                    object categoryObject =
                        ReadMemberObject(typeAsset, "category") ??
                        ReadMemberObject(typeAsset, "cosmeticCategory");

                    string category = NormalizeCosmeticCategory(categoryObject);
                    if (!string.IsNullOrWhiteSpace(category))
                        return category;
                }
            }

            string fallback = NormalizeCosmeticCategory(typeName);
            return string.IsNullOrWhiteSpace(fallback) ? "Other" : fallback;
        }

        private static string NormalizeCosmeticCategory(object value)
        {
            if (value == null)
                return string.Empty;

            string text = value.ToString().Trim();
            if (text.Length == 0)
                return string.Empty;

            text = text.ToUpperInvariant();

            if (text.Contains("HEAD")) return "Head";
            if (text.Contains("BODY")) return "Body";
            if (text.Contains("ARM")) return "Arms";
            if (text.Contains("LEG")) return "Legs";

            return string.Empty;
        }

        private static string InvokeLocalizedString(object localizedAsset)
        {
            if (localizedAsset == null)
                return string.Empty;

            try
            {
                MethodInfo method = FindMethod(localizedAsset.GetType(), "GetLocalizedString", 0);
                if (method == null)
                    return string.Empty;

                object result = method.Invoke(localizedAsset, null);
                return result as string ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static readonly string[] CosmeticCategoryOrder =
        {
            "Head",
            "Body",
            "Arms",
            "Legs",
            "Other"
        };

        // One run of entries with the same category and type. The runs are found once per
        // catalog / filter change instead of comparing every entry on every GUI event.
        private struct CosmeticSection
        {
            public int Category;
            public string TypeTitle;
            public int Start;
            public int End;
        }

        private readonly List<CosmeticSection> cosmeticSections = new List<CosmeticSection>(32);
        private bool cosmeticSectionsDirty = true;
        private float cosmeticContentHeight;
        private int cosmeticContentHeightColumns = -1;

        // Must be called after every change of cosmeticCatalogEntries.
        private void InvalidateCosmeticLayout()
        {
            cosmeticSectionsDirty = true;
            cosmeticContentHeightColumns = -1;
        }

        private void EnsureCosmeticSections()
        {
            if (!cosmeticSectionsDirty)
                return;

            cosmeticSectionsDirty = false;
            cosmeticSections.Clear();

            for (int c = 0; c < CosmeticCategoryOrder.Length; c++)
            {
                string category = CosmeticCategoryOrder[c];
                int start = 0;
                while (start < cosmeticCatalogEntries.Count)
                {
                    if (!string.Equals(
                        cosmeticCatalogEntries[start].Category,
                        category,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        start++;
                        continue;
                    }

                    string type = cosmeticCatalogEntries[start].Type;
                    int end = start + 1;
                    while (end < cosmeticCatalogEntries.Count &&
                           string.Equals(cosmeticCatalogEntries[end].Category, category, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(cosmeticCatalogEntries[end].Type, type, StringComparison.OrdinalIgnoreCase))
                    {
                        end++;
                    }

                    cosmeticSections.Add(new CosmeticSection
                    {
                        Category = c,
                        TypeTitle = type.ToUpperInvariant(),
                        Start = start,
                        End = end
                    });
                    start = end;
                }
            }
        }

        private bool HasCosmeticCategory(int category)
        {
            for (int i = 0; i < cosmeticSections.Count; i++)
            {
                if (cosmeticSections[i].Category == category)
                    return true;
            }

            return false;
        }

        private void DrawCosmeticCategory(Rect area, int category, out float totalHeight)
        {
            const float categoryHeaderHeight = 24f;
            const float typeHeaderHeight = 19f;
            const float cardWMin = 176f;
            const float cardH = 166f;
            const float gap = 12f;

            float width = area.width;
            int columns = Mathf.Clamp(
                Mathf.FloorToInt((width + gap) / (cardWMin + gap)),
                2,
                3
            );

            float cardW = (width - gap * (columns - 1)) / columns;
            float y = area.y;

            Color previous = GUI.color;
            GUI.color = new Color(
                UIThemeStyleRender.TextHeader.r,
                UIThemeStyleRender.TextHeader.g,
                UIThemeStyleRender.TextHeader.b,
                0.92f
            );

            GUI.Label(
                new Rect(area.x, y, width, categoryHeaderHeight),
                CosmeticCategoryOrder[category].ToUpperInvariant(),
                sectionStyle
            );

            DrawDivider(
                new Rect(area.x + 70f, y + 10f, Mathf.Max(40f, width - 70f), 1f)
            );

            GUI.color = previous;
            y += categoryHeaderHeight + 2f;

            for (int s = 0; s < cosmeticSections.Count; s++)
            {
                CosmeticSection section = cosmeticSections[s];
                if (section.Category != category)
                    continue;

                int categoryStart = section.Start;
                int typeEnd = section.End;

                GUI.Label(
                    new Rect(area.x, y, width, typeHeaderHeight),
                    section.TypeTitle,
                    bodyStyle
                );

                y += typeHeaderHeight + 4f;

                int count = typeEnd - categoryStart;
                int rows = Mathf.CeilToInt(count / (float)columns);

                for (int row = 0; row < rows; row++)
                {
                    int rowStart = categoryStart + row * columns;
                    int rowCount = Mathf.Min(columns, typeEnd - rowStart);

                    for (int column = 0; column < rowCount; column++)
                    {
                        int index = rowStart + column;
                        Rect cardRect = new Rect(
                            area.x + column * (cardW + gap),
                            y,
                            cardW,
                            cardH
                        );

                        // Off-screen cards are skipped: drawing all (up to ~600) cards every
                        // frame, each with disk icon loading, caused the long stall on open.
                        if (cardRect.yMax >= contentViewTop && cardRect.y <= contentViewBottom)
                            DrawCosmeticCard(cardRect, cosmeticCatalogEntries[index]);
                    }

                    y += cardH + gap;
                }
            }

            totalHeight = Mathf.Max(40f, y - area.y);
        }

        private void DrawCosmeticCard(Rect rect, CosmeticCatalogEntry entry)
        {
            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);

            Color previous = GUI.color;
            Texture2D background = hover && panelHoverBackground != null
                ? panelHoverBackground
                : panelBackground;

            if (background != null)
            {
                GUI.color = Color.white;
                DrawRoundedSurface(rect, background);
            }

            Rect imageRect = new Rect(
                rect.x + 10f,
                rect.y + 10f,
                rect.width - 20f,
                88f
            );

            DrawCosmeticImage(imageRect, entry);

            GUI.Label(
                new Rect(
                    rect.x + 10f,
                    rect.y + 104f,
                    rect.width - 20f,
                    17f
                ),
                entry.Name,
                sidebarSelectedStyle
            );

            GUI.Label(
                new Rect(
                    rect.x + 10f,
                    rect.y + 121f,
                    rect.width - 20f,
                    13f
                ),
                entry.Type,
                bodyStyle
            );

            Color rarityColor = GetCosmeticRarityColor(entry.Rarity);
            GUI.color = rarityColor;
            GUI.DrawTexture(
                new Rect(rect.x + 10f, rect.y + 138f, rect.width - 20f, 2f),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true
            );
            GUI.color = Color.white;

            bool unlocked = IsCosmeticUnlocked(entry.Id);
            string buttonLabel = unlocked ? "Revoke" : "Grant";

            if (DrawActionButton(
                new Rect(
                    rect.x + 10f,
                    rect.y + 145f,
                    rect.width - 20f,
                    20f
                ),
                buttonLabel,
                rarityColor))
            {
                SetCosmeticUnlocked(entry, !unlocked);
            }

            GUI.color = previous;
        }

        private static Rect FitRectKeepAspect(Rect bounds, float aspect)
        {
            if (aspect <= 0f || bounds.width <= 0f || bounds.height <= 0f)
                return bounds;

            float boundsAspect = bounds.width / bounds.height;
            float width = bounds.width;
            float height = bounds.height;

            if (aspect > boundsAspect)
                height = width / aspect;
            else
                width = height * aspect;

            return new Rect(
                bounds.x + (bounds.width - width) * 0.5f,
                bounds.y + (bounds.height - height) * 0.5f,
                width,
                height);
        }

        private void DrawCosmeticImage(Rect rect, CosmeticCatalogEntry entry)
        {
            Texture2D icon = GetCosmeticCachedIcon(entry);
            if (icon != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.94f);
                GUI.DrawTexture(rect, icon, ScaleMode.ScaleToFit, true);
                GUI.color = Color.white;
                return;
            }

            // Icon straight from the cosmetic asset (any Sprite / Texture member, also nested).
            CosmeticAssetImage image = ResolveCosmeticAssetImage(entry);
            if (image.Sprite != null && image.Sprite.texture != null)
            {
                Sprite sprite = image.Sprite;
                Rect uv = sprite.textureRect;
                uv.x /= sprite.texture.width;
                uv.y /= sprite.texture.height;
                uv.width /= sprite.texture.width;
                uv.height /= sprite.texture.height;

                // Keep the sprite's own proportions inside the card (it used to be stretched
                // over the full card width).
                Rect pixels = sprite.textureRect;
                float spriteAspect = pixels.height > 0f ? pixels.width / pixels.height : 1f;

                GUI.color = new Color(1f, 1f, 1f, 0.90f);
                GUI.DrawTextureWithTexCoords(FitRectKeepAspect(rect, spriteAspect), sprite.texture, uv, true);
                GUI.color = Color.white;
                return;
            }

            if (image.Texture != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.88f);
                GUI.DrawTexture(rect, image.Texture, ScaleMode.ScaleToFit, true);
                GUI.color = Color.white;
                return;
            }

            Texture2D categoryIcon = GetCategoryIcon(entry.Category.ToUpperInvariant());
            if (categoryIcon != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.18f);
                GUI.DrawTexture(rect, categoryIcon, ScaleMode.ScaleToFit, true);
            }

            GUI.color = new Color(1f, 1f, 1f, 0.42f);
            GUI.Label(
                rect,
                string.IsNullOrEmpty(entry.Name) ? Loc.T("?") : entry.Name.Substring(0, 1).ToUpperInvariant(),
                buttonStyle
            );
            GUI.color = Color.white;
        }

        // ------------------------------------------------------------
        // COSMETIC ICONS
        // The game renders cosmetic icons into <persistentDataPath>/Cache/Icons/Cosmetics.
        // File names, sub-folders or the cache root can change with an update, and icons may
        // appear later than the menu opens. So: the PNG folders are indexed by a normalised
        // file name (search is recursive, several roots), a miss is retried every few seconds
        // instead of being permanent, and the asset's own Sprite/Texture members are the
        // second source. A startup report (RunCosmeticCompatCheck) logs what was found.
        // ------------------------------------------------------------
        private const float CosmeticIconRetryInterval = 6f;
        private const float CosmeticIconIndexMinInterval = 15f;

        private struct CosmeticAssetImage
        {
            public Sprite Sprite;
            public Texture Texture;
        }

        private sealed class CosmeticMemberSet
        {
            public MemberInfo[] Images;
            public MemberInfo[] Nested;
        }

        private readonly Dictionary<string, string> cosmeticIconIndex =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<int, CosmeticAssetImage> cosmeticAssetImageCache =
            new Dictionary<int, CosmeticAssetImage>(64);
        private readonly HashSet<int> cosmeticAssetImageMissing = new HashSet<int>();
        private static readonly Dictionary<Type, CosmeticMemberSet> cosmeticMemberSets =
            new Dictionary<Type, CosmeticMemberSet>();
        private readonly Dictionary<int, byte> cosmeticIconSource = new Dictionary<int, byte>();
        private readonly int[] cosmeticIconSourceCount = new int[3]; // 0 none, 1 disk, 2 asset

        private bool cosmeticIconIndexBuilt;
        private bool cosmeticIconIndexDirty;
        private float cosmeticIconIndexAt = -100f;
        private float cosmeticIconRetryAt;
        private string cosmeticCompatSummary = string.Empty;
        private int cosmeticCompatLoggedCount = -1;

        private int cosmeticIconLoadFrame = -1;
        private int cosmeticIconLoadsThisFrame;
        private int cosmeticCatalogBuiltAssetCount = -1;

        private void SetCosmeticIconSource(int id, byte source)
        {
            byte previous;
            if (cosmeticIconSource.TryGetValue(id, out previous))
            {
                if (previous == source)
                    return;
                cosmeticIconSourceCount[previous]--;
            }

            cosmeticIconSource[id] = source;
            cosmeticIconSourceCount[source]++;
        }

        private static string NormalizeCosmeticKey(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            int clone = value.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (clone >= 0)
                value = value.Substring(0, clone);

            System.Text.StringBuilder builder = new System.Text.StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsLetterOrDigit(c))
                    builder.Append(char.ToLowerInvariant(c));
            }

            return builder.ToString();
        }

        private static string[] GetCosmeticIconRoots()
        {
            List<string> roots = new List<string>(3);
            try
            {
                string persistent = Application.persistentDataPath;
                if (!string.IsNullOrEmpty(persistent))
                {
                    roots.Add(Path.Combine(persistent, "Cache"));
                    roots.Add(Path.Combine(persistent, "Icons"));
                }

                string temporary = Application.temporaryCachePath;
                if (!string.IsNullOrEmpty(temporary))
                    roots.Add(temporary);
            }
            catch { }

            return roots.ToArray();
        }

        private void RebuildCosmeticIconIndex()
        {
            cosmeticIconIndex.Clear();
            cosmeticIconIndexBuilt = true;
            cosmeticIconIndexDirty = false;
            cosmeticIconIndexAt = Time.unscaledTime;

            string[] roots = GetCosmeticIconRoots();
            int total = 0;

            for (int r = 0; r < roots.Length; r++)
            {
                try
                {
                    if (!Directory.Exists(roots[r]))
                        continue;

                    List<string> files = new List<string>();
                    string[] patterns = { "*.png", "*.jpg", "*.jpeg" };
                    for (int p = 0; p < patterns.Length; p++)
                        files.AddRange(Directory.GetFiles(roots[r], patterns[p], SearchOption.AllDirectories));

                    for (int i = 0; i < files.Count; i++)
                    {
                        if (++total > 8000)
                            return;

                        string file = files[i];
                        bool inCosmeticFolder = file.IndexOf("cosmetic", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!inCosmeticFolder && file.IndexOf("icon", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        string key = NormalizeCosmeticKey(Path.GetFileNameWithoutExtension(file));
                        if (key.Length == 0)
                            continue;

                        string existing;
                        if (!cosmeticIconIndex.TryGetValue(key, out existing) ||
                            (inCosmeticFolder && existing.IndexOf("cosmetic", StringComparison.OrdinalIgnoreCase) < 0))
                            cosmeticIconIndex[key] = file;
                    }
                }
                catch { }
            }
        }

        private string FindCosmeticIconPath(CosmeticCatalogEntry entry)
        {
            UnityEngine.Object unityObject = entry.Asset as UnityEngine.Object;
            string[] candidates =
            {
                unityObject != null ? unityObject.name : null,
                ReadMemberObjectAny(entry.Asset, "assetName", "displayName", "cosmeticName") as string,
                entry.Name,
                entry.Id.ToString()
            };

            string path;
            for (int i = 0; i < candidates.Length; i++)
            {
                string key = NormalizeCosmeticKey(candidates[i]);
                if (key.Length > 0 && cosmeticIconIndex.TryGetValue(key, out path))
                    return path;
            }

            // Loose match (renamed with a prefix / suffix): accepted only when unambiguous.
            for (int i = 0; i < candidates.Length; i++)
            {
                string key = NormalizeCosmeticKey(candidates[i]);
                if (key.Length < 5)
                    continue;

                string found = null;
                int matches = 0;
                foreach (KeyValuePair<string, string> pair in cosmeticIconIndex)
                {
                    if (pair.Key.Length < 5)
                        continue;
                    if (pair.Key.StartsWith(key, StringComparison.Ordinal) ||
                        key.StartsWith(pair.Key, StringComparison.Ordinal))
                    {
                        found = pair.Value;
                        if (++matches > 1)
                            break;
                    }
                }

                if (matches == 1)
                    return found;
            }

            return null;
        }

        private Texture2D GetCosmeticCachedIcon(CosmeticCatalogEntry entry)
        {
            Texture2D cached;
            if (cosmeticIconCache.TryGetValue(entry.Id, out cached))
            {
                if (cached != null)
                    return cached;
                cosmeticIconCache.Remove(entry.Id); // destroyed on scene change
            }

            // A miss is not permanent: the game may write the icon a moment later.
            float now = Time.unscaledTime;
            if (now >= cosmeticIconRetryAt)
            {
                cosmeticIconRetryAt = now + CosmeticIconRetryInterval;
                if (cosmeticIconMissing.Count > 0 || cosmeticAssetImageMissing.Count > 0)
                {
                    cosmeticIconMissing.Clear();
                    cosmeticAssetImageMissing.Clear();
                    cosmeticIconIndexDirty = true;
                }
            }

            if (cosmeticIconMissing.Contains(entry.Id))
                return null;

            // At most a few PNG reads per frame; the rest load on the next frames.
            if (cosmeticIconLoadFrame != Time.frameCount)
            {
                cosmeticIconLoadFrame = Time.frameCount;
                cosmeticIconLoadsThisFrame = 0;
            }
            if (cosmeticIconLoadsThisFrame >= 3)
                return null;
            cosmeticIconLoadsThisFrame++;

            if (!cosmeticIconIndexBuilt ||
                (cosmeticIconIndexDirty && now - cosmeticIconIndexAt >= CosmeticIconIndexMinInterval))
                RebuildCosmeticIconIndex();

            string path = FindCosmeticIconPath(entry);
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    byte[] data = File.ReadAllBytes(path);
                    Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    texture.filterMode = FilterMode.Bilinear;
                    texture.wrapMode = TextureWrapMode.Clamp;

                    if (TryLoadPngIntoTexture(texture, data))
                    {
                        cosmeticIconCache[entry.Id] = texture;
                        SetCosmeticIconSource(entry.Id, 1);
                        return texture;
                    }

                    UnityEngine.Object.Destroy(texture);
                }
                catch { }
            }

            cosmeticIconMissing.Add(entry.Id);
            return null;
        }

        private static bool IsCosmeticImageType(Type type)
        {
            return type != null &&
                   (typeof(Sprite).IsAssignableFrom(type) || typeof(Texture).IsAssignableFrom(type));
        }

        private static bool IsCosmeticNestedCandidate(Type type)
        {
            if (type == null || !type.IsClass || type == typeof(string))
                return false;
            if (typeof(IEnumerable).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type))
                return false;

            string ns = type.Namespace;
            return string.IsNullOrEmpty(ns) ||
                   (!ns.StartsWith("System", StringComparison.Ordinal) &&
                    !ns.StartsWith("UnityEngine", StringComparison.Ordinal));
        }

        private static CosmeticMemberSet GetCosmeticMemberSet(Type type)
        {
            CosmeticMemberSet set;
            if (cosmeticMemberSets.TryGetValue(type, out set))
                return set;

            List<MemberInfo> images = new List<MemberInfo>();
            List<MemberInfo> nested = new List<MemberInfo>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            Type current = type;
            while (current != null && current != typeof(object))
            {
                string ns = current.Namespace;
                if (!string.IsNullOrEmpty(ns) &&
                    (ns.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                     ns.StartsWith("System", StringComparison.Ordinal)))
                    break;

                try
                {
                    FieldInfo[] fields = current.GetFields(flags);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        if (IsCosmeticImageType(fields[i].FieldType)) images.Add(fields[i]);
                        else if (IsCosmeticNestedCandidate(fields[i].FieldType)) nested.Add(fields[i]);
                    }

                    PropertyInfo[] properties = current.GetProperties(flags);
                    for (int i = 0; i < properties.Length; i++)
                    {
                        PropertyInfo property = properties[i];
                        if (!property.CanRead || property.GetIndexParameters().Length != 0)
                            continue;

                        if (IsCosmeticImageType(property.PropertyType)) images.Add(property);
                        else if (IsCosmeticNestedCandidate(property.PropertyType)) nested.Add(property);
                    }
                }
                catch { }

                current = current.BaseType;
            }

            set = new CosmeticMemberSet { Images = images.ToArray(), Nested = nested.ToArray() };
            cosmeticMemberSets[type] = set;
            return set;
        }

        private static object ReadCosmeticMember(MemberInfo member, object owner)
        {
            try
            {
                FieldInfo field = member as FieldInfo;
                if (field != null)
                    return field.GetValue(owner);

                PropertyInfo property = member as PropertyInfo;
                return property != null ? property.GetValue(owner, null) : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsCosmeticImageHint(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            string lower = name.ToLowerInvariant();
            return lower.Contains("icon") || lower.Contains("sprite") || lower.Contains("preview") ||
                   lower.Contains("thumb") || lower.Contains("image") || lower.Contains("portrait") ||
                   lower.Contains("texture");
        }

        private static CosmeticAssetImage FindCosmeticAssetImage(object owner, int depth)
        {
            CosmeticAssetImage result = default(CosmeticAssetImage);
            if (owner == null || depth > 2)
                return result;

            CosmeticMemberSet set = GetCosmeticMemberSet(owner.GetType());

            // Members whose name hints at an icon win over any other image member.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < set.Images.Length; i++)
                {
                    MemberInfo member = set.Images[i];
                    if ((pass == 0) != IsCosmeticImageHint(member.Name))
                        continue;

                    object value = ReadCosmeticMember(member, owner);
                    Sprite sprite = value as Sprite;
                    if (sprite != null && sprite.texture != null)
                    {
                        result.Sprite = sprite;
                        return result;
                    }

                    Texture texture = value as Texture;
                    if (texture != null && result.Texture == null)
                        result.Texture = texture;
                }

                if (result.Texture != null)
                    return result;
            }

            int limit = Mathf.Min(set.Nested.Length, 12);
            for (int i = 0; i < limit; i++)
            {
                object value = ReadCosmeticMember(set.Nested[i], owner);
                if (value == null || ReferenceEquals(value, owner))
                    continue;

                CosmeticAssetImage nested = FindCosmeticAssetImage(value, depth + 1);
                if (nested.Sprite != null || nested.Texture != null)
                    return nested;
            }

            if (depth == 0)
                return TryCosmeticIconMethods(owner);

            return result;
        }

        private static readonly Dictionary<Type, MethodInfo[]> cosmeticIconMethods =
            new Dictionary<Type, MethodInfo[]>();

        // The icon may be produced by a method (GetIcon(), LoadSprite() ...) instead of
        // being stored in a field. Only parameterless methods that return a Sprite/Texture
        // and have an icon-like name are considered.
        private static CosmeticAssetImage TryCosmeticIconMethods(object owner)
        {
            CosmeticAssetImage result = default(CosmeticAssetImage);
            Type type = owner.GetType();

            MethodInfo[] methods;
            if (!cosmeticIconMethods.TryGetValue(type, out methods))
            {
                List<MethodInfo> found = new List<MethodInfo>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                           BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                Type current = type;
                while (current != null && current != typeof(object))
                {
                    string ns = current.Namespace;
                    if (!string.IsNullOrEmpty(ns) &&
                        (ns.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                         ns.StartsWith("System", StringComparison.Ordinal)))
                        break;

                    try
                    {
                        MethodInfo[] declared = current.GetMethods(flags);
                        for (int i = 0; i < declared.Length; i++)
                        {
                            MethodInfo m = declared[i];
                            if (m.IsSpecialName || m.IsGenericMethod || m.GetParameters().Length != 0)
                                continue;
                            if (!IsCosmeticImageType(m.ReturnType) || !IsCosmeticImageHint(m.Name))
                                continue;
                            found.Add(m);
                        }
                    }
                    catch { }

                    current = current.BaseType;
                }

                methods = found.ToArray();
                cosmeticIconMethods[type] = methods;
            }

            for (int i = 0; i < methods.Length; i++)
            {
                try
                {
                    object value = methods[i].Invoke(owner, null);
                    Sprite sprite = value as Sprite;
                    if (sprite != null && sprite.texture != null)
                    {
                        result.Sprite = sprite;
                        return result;
                    }

                    Texture texture = value as Texture;
                    if (texture != null)
                    {
                        result.Texture = texture;
                        return result;
                    }
                }
                catch { }
            }

            return result;
        }

        private static string DescribeCosmeticMembers(Type type)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
                                       BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            int shown = 0;
            Type current = type;
            while (current != null && current != typeof(object))
            {
                string ns = current.Namespace;
                if (!string.IsNullOrEmpty(ns) &&
                    (ns.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                     ns.StartsWith("System", StringComparison.Ordinal)))
                    break;

                try
                {
                    foreach (FieldInfo f in current.GetFields(flags))
                    {
                        if (shown++ < 40)
                            sb.Append("\n    field ").Append(f.Name).Append(':').Append(f.FieldType.Name);
                    }

                    foreach (PropertyInfo p in current.GetProperties(flags))
                    {
                        if (shown++ < 40)
                            sb.Append("\n    property ").Append(p.Name).Append(':').Append(p.PropertyType.Name);
                    }

                    foreach (MethodInfo m in current.GetMethods(flags))
                    {
                        if (m.IsSpecialName || !IsCosmeticImageHint(m.Name))
                            continue;
                        sb.Append("\n    method ").Append(m.Name).Append('(')
                          .Append(m.GetParameters().Length).Append(")->").Append(m.ReturnType.Name);
                    }
                }
                catch { }

                current = current.BaseType;
            }

            return sb.ToString();
        }

        private CosmeticAssetImage ResolveCosmeticAssetImage(CosmeticCatalogEntry entry)
        {
            CosmeticAssetImage image;
            if (cosmeticAssetImageCache.TryGetValue(entry.Id, out image))
            {
                if (image.Sprite != null || image.Texture != null)
                    return image;
                cosmeticAssetImageCache.Remove(entry.Id);
            }

            if (cosmeticAssetImageMissing.Contains(entry.Id))
                return default(CosmeticAssetImage);

            image = FindCosmeticAssetImage(entry.Asset, 0);
            if (image.Sprite != null || image.Texture != null)
            {
                cosmeticAssetImageCache[entry.Id] = image;
                SetCosmeticIconSource(entry.Id, 2);
            }
            else
            {
                cosmeticAssetImageMissing.Add(entry.Id);
                SetCosmeticIconSource(entry.Id, 0);
            }

            return image;
        }

        // Written once per catalog size to BepInEx/LogOutput.log. After a game update this
        // says which member moved instead of the images silently disappearing.
        private void RunCosmeticCompatCheck(MetaManager meta, IList assets, IList typeAssets)
        {
            if (assets == null || cosmeticCompatLoggedCount == assets.Count)
                return;
            cosmeticCompatLoggedCount = assets.Count;

            System.Text.StringBuilder log = new System.Text.StringBuilder(512);
            log.Append("[CosmeticCompat] assets=").Append(assets.Count);
            log.Append(" typeAssets=").Append(typeAssets != null ? typeAssets.Count.ToString() : "MISSING");

            string[] metaMembers = { "cosmeticUnlocks", "cosmeticEquipped", "cosmeticHistory" };
            for (int i = 0; i < metaMembers.Length; i++)
            {
                if (ReadMemberObject(meta, metaMembers[i]) == null)
                    log.Append(" MISSING:MetaManager.").Append(metaMembers[i]);
            }
            if (FindMethod(meta.GetType(), "CosmeticUnlock", 1) == null)
                log.Append(" MISSING:MetaManager.CosmeticUnlock(1)");

            object sample = null;
            for (int i = 0; i < assets.Count && sample == null; i++)
                sample = assets[i];

            if (sample != null)
            {
                Type sampleType = sample.GetType();
                log.Append("\n  asset type: ").Append(sampleType.FullName);

                CosmeticMemberSet set = GetCosmeticMemberSet(sampleType);
                log.Append("\n  image members: ").Append(set.Images.Length);
                for (int i = 0; i < set.Images.Length && i < 8; i++)
                    log.Append(' ').Append(set.Images[i].Name);
                log.Append(" | nested: ").Append(set.Nested.Length);

                log.Append("\n  asset members:").Append(DescribeCosmeticMembers(sampleType));

                int resolvedImages = 0;
                int checkedAssets = 0;
                for (int i = 0; i < assets.Count && checkedAssets < 60; i++)
                {
                    object candidate = assets[i];
                    if (candidate == null)
                        continue;

                    checkedAssets++;
                    CosmeticAssetImage probe = FindCosmeticAssetImage(candidate, 0);
                    if (probe.Sprite != null || probe.Texture != null)
                        resolvedImages++;
                }
                log.Append("\n  icons resolved straight from assets: ").Append(resolvedImages)
                   .Append('/').Append(checkedAssets);

                for (int i = 0; i < set.Images.Length && i < 4; i++)
                {
                    object raw = ReadCosmeticMember(set.Images[i], sample);
                    log.Append("\n  raw ").Append(set.Images[i].Name).Append(" = ")
                       .Append(raw == null ? "null" : raw.GetType().Name);
                }

                if (ReadMemberObjectAny(sample, "assetName", "displayName", "cosmeticName") == null)
                    log.Append(" MISSING:asset name");
                if (ReadMemberObjectAny(sample, "type", "cosmeticType") == null)
                    log.Append(" MISSING:asset type");
                if (ReadMemberObjectAny(sample, "rarity", "cosmeticRarity") == null)
                    log.Append(" MISSING:asset rarity");
            }

            RebuildCosmeticIconIndex();
            log.Append("\n  disk icons indexed: ").Append(cosmeticIconIndex.Count);
            string[] roots = GetCosmeticIconRoots();
            for (int i = 0; i < roots.Length; i++)
                log.Append("\n  root ").Append(roots[i]).Append(Directory.Exists(roots[i]) ? " (exists)" : " (missing)");

            log.Append("\n  sample indexed files:");
            int shownFiles = 0;
            foreach (KeyValuePair<string, string> pair in cosmeticIconIndex)
            {
                log.Append("\n    ").Append(pair.Value);
                if (++shownFiles >= 6)
                    break;
            }

            log.Append("\n  sample catalog entries (name | normalized key):");
            for (int i = 0; i < cosmeticAllCatalogEntries.Count && i < 6; i++)
            {
                CosmeticCatalogEntry sampleEntry = cosmeticAllCatalogEntries[i];
                UnityEngine.Object sampleObject = sampleEntry.Asset as UnityEngine.Object;
                log.Append("\n    ").Append(sampleEntry.Name)
                   .Append(" | unity=").Append(sampleObject != null ? sampleObject.name : "-")
                   .Append(" | key=").Append(NormalizeCosmeticKey(sampleObject != null ? sampleObject.name : sampleEntry.Name));
            }

            log.Append("\n  folders under persistentDataPath:");
            try
            {
                string persistent = Application.persistentDataPath;
                string[] top = Directory.GetDirectories(persistent);
                for (int i = 0; i < top.Length && i < 12; i++)
                {
                    log.Append("\n    ").Append(Path.GetFileName(top[i]));
                    string[] sub = Directory.GetDirectories(top[i]);
                    for (int j = 0; j < sub.Length && j < 8; j++)
                        log.Append("\n      ").Append(Path.GetFileName(sub[j]));
                }
            }
            catch { }

            EnsureCosmeticLoadImageLookup();
            log.Append("\n  PNG loader: ").Append(cosmeticLoadImageMethod != null ? "ok" : "MISSING");

            UnityEngine.Debug.Log(log.ToString());
        }

        private string GetCosmeticIconStatus()
        {
            int disk = cosmeticIconSourceCount[1];
            int asset = cosmeticIconSourceCount[2];
            int none = cosmeticIconSourceCount[0];
            return "icons: " + (disk + asset) + " ok / " + none + " none";
        }

        private static MethodInfo cosmeticLoadImageMethod;
        private static bool cosmeticLoadImageLookupDone;

        private static MethodInfo cosmeticLoadImageInstanceMethod;

        private static void EnsureCosmeticLoadImageLookup()
        {
            if (cosmeticLoadImageLookupDone)
                return;
            cosmeticLoadImageLookupDone = true;

            Type imageConversionType = null;
            try
            {
                imageConversionType = Type.GetType(
                    "UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
            }
            catch { }

            if (imageConversionType == null)
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length && imageConversionType == null; i++)
                {
                    try { imageConversionType = assemblies[i].GetType("UnityEngine.ImageConversion", false); }
                    catch { }
                }
            }

            if (imageConversionType != null)
            {
                cosmeticLoadImageMethod = imageConversionType.GetMethod(
                    "LoadImage",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new Type[] { typeof(Texture2D), typeof(byte[]), typeof(bool) },
                    null);
            }

            // Older Unity builds: Texture2D.LoadImage(byte[]) as an instance method.
            cosmeticLoadImageInstanceMethod = typeof(Texture2D).GetMethod(
                "LoadImage",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new Type[] { typeof(byte[]) },
                null);
        }

        private static bool TryLoadPngIntoTexture(Texture2D texture, byte[] data)
        {
            if (texture == null || data == null || data.Length == 0)
                return false;

            try
            {
                EnsureCosmeticLoadImageLookup();

                if (cosmeticLoadImageMethod != null)
                {
                    object result = cosmeticLoadImageMethod.Invoke(
                        null,
                        new object[] { texture, data, false });
                    return result is bool && (bool)result;
                }

                if (cosmeticLoadImageInstanceMethod != null)
                {
                    object result = cosmeticLoadImageInstanceMethod.Invoke(texture, new object[] { data });
                    return result is bool && (bool)result;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static Color GetCosmeticRarityColor(int rarity)
        {
            switch (Mathf.Clamp(rarity, 0, 3))
            {
                case 0:
                    return new Color(0.66f, 0.69f, 0.74f, 0.92f);
                case 1:
                    return new Color(0.35f, 0.80f, 0.48f, 0.94f);
                case 2:
                    return new Color(0.34f, 0.58f, 0.96f, 0.96f);
                default:
                    return new Color(0.72f, 0.42f, 0.96f, 0.98f);
            }
        }

        private static Sprite FindCosmeticSprite(object asset)
        {
            if (asset == null)
                return null;

            Type type = asset.GetType();
            while (type != null)
            {
                FieldInfo[] fields = type.GetFields(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

                for (int i = 0; i < fields.Length; i++)
                {
                    if (!typeof(Sprite).IsAssignableFrom(fields[i].FieldType))
                        continue;

                    try
                    {
                        Sprite sprite = fields[i].GetValue(asset) as Sprite;
                        if (sprite != null)
                            return sprite;
                    }
                    catch { }
                }

                type = type.BaseType;
            }

            return null;
        }

        private static Texture2D FindCosmeticTexture(object asset)
        {
            if (asset == null)
                return null;

            Type type = asset.GetType();
            while (type != null)
            {
                FieldInfo[] fields = type.GetFields(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

                for (int i = 0; i < fields.Length; i++)
                {
                    if (!typeof(Texture2D).IsAssignableFrom(fields[i].FieldType))
                        continue;

                    try
                    {
                        Texture2D texture = fields[i].GetValue(asset) as Texture2D;
                        if (texture != null)
                            return texture;
                    }
                    catch { }
                }

                type = type.BaseType;
            }

            return null;
        }

        private float GetCosmeticsContentHeight()
        {
            if (cosmeticCatalogEntries.Count == 0)
                return 49f + 34f + 42f + 70f;

            const float categoryHeaderHeight = 24f;
            const float typeHeaderHeight = 19f;
            const float cardH = 166f;
            const float gap = 12f;
            const float cardWMin = 176f;

            float width = Mathf.Max(1f, mainWindowRect.width - 154f - 36f);
            int columns = Mathf.Clamp(
                Mathf.FloorToInt((width + gap) / (cardWMin + gap)),
                2,
                3
            );

            // The height depends on the entries and the column count only.
            if (columns == cosmeticContentHeightColumns)
                return cosmeticContentHeight;

            float height = 49f + 42f + 24f + 8f;
            string currentCategory = null;
            string currentType = null;
            int typeCount = 0;
            int categoryCount = 0;

            for (int i = 0; i < cosmeticCatalogEntries.Count; i++)
            {
                CosmeticCatalogEntry entry = cosmeticCatalogEntries[i];

                if (!string.Equals(currentCategory, entry.Category, StringComparison.OrdinalIgnoreCase))
                {
                    if (currentCategory != null)
                    {
                        height += typeCount * 0f;
                    }

                    currentCategory = entry.Category;
                    currentType = null;
                    categoryCount++;
                    height += categoryHeaderHeight + 2f;
                }

                if (!string.Equals(currentType, entry.Type, StringComparison.OrdinalIgnoreCase))
                {
                    currentType = entry.Type;
                    typeCount++;
                    height += typeHeaderHeight + 2f;
                }
            }

            // Cards are counted per type group using the actual column count.
            currentCategory = null;
            currentType = null;
            int groupItems = 0;

            for (int i = 0; i <= cosmeticCatalogEntries.Count; i++)
            {
                bool end = i == cosmeticCatalogEntries.Count;
                CosmeticCatalogEntry entry = end ? null : cosmeticCatalogEntries[i];

                bool groupChanged = end ||
                    !string.Equals(currentCategory, entry.Category, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(currentType, entry.Type, StringComparison.OrdinalIgnoreCase);

                if (groupChanged && groupItems > 0)
                {
                    int rows = Mathf.CeilToInt(groupItems / (float)columns);
                    height += rows * (cardH + gap);
                    groupItems = 0;
                }

                if (end)
                    break;

                currentCategory = entry.Category;
                currentType = entry.Type;
                groupItems++;
            }

            cosmeticContentHeightColumns = columns;
            cosmeticContentHeight = height + 20f + 45f;
            return cosmeticContentHeight;
        }

        private bool IsCosmeticUnlocked(int cosmeticId)
        {
            MetaManager meta = MetaManager.instance;
            if (meta == null)
                return false;

            object unlockList = ReadMemberObject(meta, "cosmeticUnlocks");

            // The game keeps a List<int>. Reading it through IList boxes every element,
            // for every visible card.
            List<int> unlockIds = unlockList as List<int>;
            if (unlockIds != null)
                return unlockIds.Contains(cosmeticId);

            IList unlocks = unlockList as IList;
            if (unlocks == null)
                return false;

            for (int i = 0; i < unlocks.Count; i++)
            {
                try
                {
                    if (Convert.ToInt32(unlocks[i]) == cosmeticId)
                        return true;
                }
                catch { }
            }

            return false;
        }

        private void SetCosmeticUnlocked(CosmeticCatalogEntry entry, bool unlocked)
        {
            MetaManager meta = MetaManager.instance;
            if (meta == null || entry == null || entry.Asset == null)
            {
                featureStatus = "MetaManager not found.";
                return;
            }

            try
            {
                IList unlocks = ReadMemberObject(meta, "cosmeticUnlocks") as IList;
                if (unlocks == null)
                {
                    featureStatus = "Cosmetic unlock list not found.";
                    return;
                }

                if (unlocked)
                {
                    MethodInfo unlockMethod = FindMethod(meta.GetType(), "CosmeticUnlock", 1);
                    if (unlockMethod == null)
                    {
                        featureStatus = "CosmeticUnlock not found.";
                        return;
                    }

                    unlockMethod.Invoke(meta, new object[] { entry.Asset });
                    InvokeMetaSave(meta);
                    featureStatus = "Granted: " + entry.Name + ".";
                }
                else
                {
                    RemoveIdFromMetaList(meta, "cosmeticUnlocks", entry.Id);
                    RemoveIdFromMetaList(meta, "cosmeticEquipped", entry.Id);
                    RemoveIdFromCosmeticPresets(meta, entry.Id);
                    RemoveIdFromMetaList(meta, "cosmeticHistory", entry.Id);
                    InvokeMetaSave(meta);
                    featureStatus = "Revoked: " + entry.Name + ".";
                }
            }
            catch (Exception ex)
            {
                featureStatus = "Cosmetic: " + (ex.InnerException ?? ex).Message;
            }
        }

        private static void RemoveIdFromMetaList(object meta, string fieldName, int id)
        {
            IList list = ReadMemberObject(meta, fieldName) as IList;
            if (list == null)
                return;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (Convert.ToInt32(list[i]) == id)
                        list.RemoveAt(i);
                }
                catch { }
            }
        }

        private static void RemoveIdFromCosmeticPresets(object meta, int id)
        {
            IList presets = ReadMemberObject(meta, "cosmeticPresets") as IList;
            if (presets == null)
                return;

            for (int i = 0; i < presets.Count; i++)
            {
                IList preset = presets[i] as IList;
                if (preset == null)
                    continue;

                for (int j = preset.Count - 1; j >= 0; j--)
                {
                    try
                    {
                        if (Convert.ToInt32(preset[j]) == id)
                            preset.RemoveAt(j);
                    }
                    catch { }
                }
            }
        }

        private static void InvokeMetaSave(MetaManager meta)
        {
            if (meta == null)
                return;

            try
            {
                MethodInfo save = FindMethod(meta.GetType(), "Save", 0);
                if (save != null)
                    save.Invoke(meta, null);
            }
            catch { }
        }

        // ============================================================
        // SPAWN TAB — items / valuables / cosmetics
        // ============================================================

        private void SetSpawnActiveSection(int section)
        {
            if (spawnActiveSection == section)
                return;

            spawnActiveSection = section;
            spawnPreviewSelectionDirty = true;
            Anim.RestartLocalTransition();
        }

        private object GetSelectedSpawnPreviewSource(out string displayName, out string kind)
        {
            displayName = "Nothing selected";
            kind = "GAME ASSET";

            if (spawnActiveSection == SpawnSectionItems)
            {
                if (itemSpawnEntries.Count == 0)
                    return null;

                int index = Mathf.Clamp(selectedItemSpawnIndex, 0, itemSpawnEntries.Count - 1);
                Item item = itemSpawnEntries[index] as Item;
                if (item == null)
                    return null;

                displayName = index < itemSpawnLabels.Count ? itemSpawnLabels[index] : CleanItemName(item.itemName);
                kind = "ITEM PREFAB";
                return item;
            }

            if (spawnActiveSection == SpawnSectionValuables)
            {
                if (valuableSpawnEntries.Count == 0)
                    return null;

                int index = Mathf.Clamp(selectedValuableIndex, 0, valuableSpawnEntries.Count - 1);
                PrefabRef valuable = valuableSpawnEntries[index];
                if (valuable == null)
                    return null;

                displayName = index < valuableSpawnLabels.Count ? valuableSpawnLabels[index] : CleanItemName(valuable.PrefabName);
                kind = "VALUABLE PREFAB";
                return valuable;
            }

            ValuableDirector director = ValuableDirector.instance;
            if (director == null || director.cosmeticWorldObjectSetups == null)
                return null;

            int rarityIndex = Mathf.Clamp(selectedCosmeticBoxIndex, 0, cosmeticBoxLabels.Length - 1);
            SemiFunc.Rarity rarity = (SemiFunc.Rarity)rarityIndex;
            for (int i = 0; i < director.cosmeticWorldObjectSetups.Count; i++)
            {
                ValuableDirector.CosmeticWorldObjectSetup setup = director.cosmeticWorldObjectSetups[i];
                if (setup == null || setup.prefab == null || setup.rarity != rarity)
                    continue;

                displayName = cosmeticBoxLabels[rarityIndex] + " Cosmetic Box";
                kind = "COSMETIC BOX PREFAB";
                return setup;
            }

            return null;
        }

        private static GameObject GetSpawnPreviewPrefab(object source)
        {
            Item item = source as Item;
            if (item != null && item.prefab != null)
                return item.prefab.Prefab;

            PrefabRef prefabRef = source as PrefabRef;
            if (prefabRef != null)
                return prefabRef.Prefab;

            ValuableDirector.CosmeticWorldObjectSetup cosmeticSetup =
                source as ValuableDirector.CosmeticWorldObjectSetup;
            if (cosmeticSetup != null && cosmeticSetup.prefab != null)
                return cosmeticSetup.prefab.Prefab;

            return null;
        }

        private void UpdateSpawnPreview(float deltaTime)
        {
            string displayName;
            string kind;
            object source = GetSelectedSpawnPreviewSource(out displayName, out kind);

            if (source == null)
            {
                bool catalogEmpty = spawnActiveSection == SpawnSectionItems
                    ? itemSpawnEntries.Count == 0
                    : spawnActiveSection == SpawnSectionValuables
                        ? valuableSpawnEntries.Count == 0
                        : ValuableDirector.instance == null || ValuableDirector.instance.cosmeticWorldObjectSetups == null;

                spawnPreviewName = "Nothing selected";
                spawnPreviewKind = kind;
                SetSpawnPreviewUnavailable(
                    catalogEmpty
                        ? "No game prefab is available for this selection."
                        : "The selected entry has no preview prefab.");
                spawnPreviewSelectionSource = null;
                spawnPreviewSelectionSection = spawnActiveSection;
                spawnPreviewSelectionDirty = false;
                ReleaseSpawnPreviewModel();
                return;
            }

            if (spawnPreviewSelectionDirty ||
                !object.ReferenceEquals(source, spawnPreviewSelectionSource) ||
                spawnPreviewSelectionSection != spawnActiveSection)
            {
                spawnPreviewSelectionDirty = false;
                spawnPreviewSelectionSource = source;
                spawnPreviewSelectionSection = spawnActiveSection;
                PrepareSpawnPreview(source, displayName, kind);
            }

            if (spawnPreviewPivot == null || !spawnPreviewHasModel)
                return;

            // Spin-up ramp: a fresh item eases into its turntable speed instead
            // of jumping straight to full rotation on the first frame.
            float spinRamp = Mathf.Clamp01(
                (Time.unscaledTime - spawnPreviewReadyTime) / 0.55f);
            float spinSpeed = 18f * Anim.Smooth01(spinRamp);
            spawnPreviewRotation = (spawnPreviewRotation + deltaTime * spinSpeed) % 360f;
            // Rotate the pivot, never the prefab clone: the pivot origin is the
            // render-bounds centre, so the item turns in place in the middle of
            // the frame instead of swinging around the prefab's own origin.
            spawnPreviewPivot.localRotation =
                Quaternion.AngleAxis(spawnPreviewRotation, Vector3.up);
            spawnPreviewPivot.localPosition = Vector3.zero;
        }

        private void SetSpawnPreviewUnavailable(string reason)
        {
            spawnPreviewHasModel = false;
            spawnPreviewStatus = "Photo unavailable.";
            spawnPreviewUnavailableReason = string.IsNullOrEmpty(reason)
                ? "This entry has no game prefab to render."
                : reason;
        }

        private static bool IsFiniteSpawnPreviewVector(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                   !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                   !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        private static bool TryGetSpawnPreviewBounds(Renderer[] renderers, out Bounds bounds)
        {
            bounds = default(Bounds);
            bool hasBounds = false;
            if (renderers == null)
                return false;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.gameObject.activeInHierarchy)
                    continue;

                // Only real meshes may define the initial bounds. Particle,
                // trail, line and similar helper renderers report huge or
                // meaningless bounds and would drag the centre away from the
                // visible item (the silhouette calibration below uses the
                // actually drawn pixels, helpers included only if visible).
                if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                    continue;

                Bounds candidate = renderer.bounds;
                if (!IsFiniteSpawnPreviewVector(candidate.center) ||
                    !IsFiniteSpawnPreviewVector(candidate.size))
                    continue;

                if (!hasBounds)
                {
                    bounds = candidate;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(candidate);
                }
            }

            return hasBounds && IsFiniteSpawnPreviewVector(bounds.center) &&
                   IsFiniteSpawnPreviewVector(bounds.size);
        }

        private void PrepareSpawnPreview(object source, string displayName, string kind)
        {
            ReleaseSpawnPreviewModel();
            spawnPreviewRotation = 0f;
            spawnPreviewName = string.IsNullOrEmpty(displayName) ? "Selected entry" : displayName;
            spawnPreviewKind = kind;
            spawnPreviewHasModel = false;
            spawnPreviewUnavailableReason = "";

            GameObject prefab = null;
            try
            {
                prefab = GetSpawnPreviewPrefab(source);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[SpawnPreview] Prefab load failed: " + ex);
                SetSpawnPreviewUnavailable("The game prefab could not be loaded for this entry.");
                return;
            }

            if (prefab == null)
            {
                // No local prefab exists for this entry (for example an item that
                // only carries a network resource path). There is nothing to
                // photograph, so the card shows the explicit placeholder instead
                // of a blank or stale frame.
                SetSpawnPreviewUnavailable("This entry has no local game prefab to render.");
                return;
            }

            if (!EnsureSpawnPreviewResources())
                return;

            try
            {
                spawnPreviewRoot.SetActive(false);
                spawnPreviewRoot.transform.position = SpawnPreviewWorldOrigin;
                spawnPreviewRoot.transform.rotation = Quaternion.identity;
                spawnPreviewRoot.transform.localScale = Vector3.one;

                // The pivot sits exactly on the world origin. The prefab clone is
                // shifted inside it (below) until its bounds centre coincides with
                // the pivot origin; from then on the pivot can be scaled and spun
                // freely without the item drifting out of the frame centre.
                GameObject pivotObject = new GameObject("IW Spawn Preview Pivot");
                pivotObject.hideFlags = HideFlags.HideAndDontSave;
                pivotObject.layer = SpawnPreviewLayer;
                spawnPreviewPivot = pivotObject.transform;
                spawnPreviewPivot.SetParent(spawnPreviewRoot.transform, false);
                spawnPreviewPivot.localPosition = Vector3.zero;
                spawnPreviewPivot.localRotation = Quaternion.identity;
                spawnPreviewPivot.localScale = Vector3.one;

                // Parent under an inactive root so Awake / OnEnable on gameplay scripts
                // do not run for the preview clone. The real game prefab is never modified.
                spawnPreviewModelObject = UnityEngine.Object.Instantiate(
                    prefab, spawnPreviewPivot, false);
                if (spawnPreviewModelObject == null)
                {
                    SetSpawnPreviewUnavailable("A local preview instance could not be created.");
                    ReleaseSpawnPreviewModel();
                    return;
                }

                spawnPreviewModelObject.name = "IW Spawn Preview Model";
                spawnPreviewModelObject.hideFlags = HideFlags.HideAndDontSave;
                spawnPreviewModel = spawnPreviewModelObject.transform;
                SetSpawnPreviewLayer(spawnPreviewModelObject, SpawnPreviewLayer);
                DisableSpawnPreviewGameplayComponents(spawnPreviewModelObject);

                LODGroup[] lodGroups = spawnPreviewModelObject.GetComponentsInChildren<LODGroup>(true);
                for (int i = 0; i < lodGroups.Length; i++)
                {
                    if (lodGroups[i] == null) continue;
                    try { lodGroups[i].ForceLOD(0); } catch { }
                }

                spawnPreviewRoot.SetActive(true);

                Renderer[] renderers = spawnPreviewModelObject.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer == null || !renderer.gameObject.activeInHierarchy)
                        continue;

                    renderer.enabled = true;
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.receiveShadows = false;

                    SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
                    if (skinned != null)
                        skinned.updateWhenOffscreen = true;
                }

                Bounds combined;
                if (!TryGetSpawnPreviewBounds(renderers, out combined))
                {
                    SetSpawnPreviewUnavailable("This prefab has no visible mesh to photograph.");
                    ReleaseSpawnPreviewModel();
                    return;
                }

                // Centre pass 1: pivot/root are at the origin with identity
                // rotation and unit scale, so a world-space offset can be applied
                // 1:1 as a local offset of the clone inside the pivot.
                spawnPreviewModel.localPosition -= combined.center - SpawnPreviewWorldOrigin;

                // Centre pass 2: recomputing after the shift removes any residue
                // from skinned bounds or a non-zero prefab root transform.
                Bounds centred;
                if (TryGetSpawnPreviewBounds(renderers, out centred))
                {
                    spawnPreviewModel.localPosition -= centred.center - SpawnPreviewWorldOrigin;
                    combined = centred;
                }

                // Frame by bounding sphere, not by the largest axis at angle zero:
                // a sphere keeps the same screen size at every turntable angle, so
                // a long item turning sideways neither clips nor shrinks off-centre.
                Vector3 size = combined.size;
                if (!IsFiniteSpawnPreviewVector(size))
                    size = Vector3.one;
                float radius = 0.5f * size.magnitude;
                if (radius < 0.001f || float.IsNaN(radius) || float.IsInfinity(radius))
                    radius = 0.5f;

                float halfFovTan = Mathf.Tan(0.5f * SpawnPreviewCameraFov * Mathf.Deg2Rad);
                float visibleHeight = 2f * SpawnPreviewCameraDistance * halfFovTan;
                float previewAspect = (float)SpawnPreviewTextureWidth / SpawnPreviewTextureHeight;
                float visibleWidth = visibleHeight * previewAspect;
                float limitingDimension = Mathf.Min(visibleWidth, visibleHeight);
                float targetDiameter = limitingDimension * SpawnPreviewFrameOccupancy;
                float fitScale = targetDiameter / (2f * radius);
                if (float.IsNaN(fitScale) || float.IsInfinity(fitScale) || fitScale <= 0f)
                    fitScale = 1f;

                // Uniform pivot scale grows the item around its bounds centre:
                // the centre stays on the origin (and on the camera axis).
                spawnPreviewPivot.localPosition = Vector3.zero;
                spawnPreviewPivot.localRotation = Quaternion.identity;
                spawnPreviewPivot.localScale = Vector3.one * fitScale;

                // Bounds centre is not always the visible centre (this is what
                // left half of the prefabs sitting too high in the frame), so
                // refine the centring against the rendered silhouette itself.
                CalibrateSpawnPreviewSilhouette();

                spawnPreviewReadyTime = Time.unscaledTime;
                spawnPreviewStatus = "Live model from game assets · auto-rotating";
                spawnPreviewUnavailableReason = "";
                spawnPreviewHasModel = true;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[SpawnPreview] Preview setup failed: " + ex);
                ReleaseSpawnPreviewModel();
                // Set after the release so the reason shown in the frame is the
                // failure above, not a leftover message from the previous entry.
                SetSpawnPreviewUnavailable("The preview model could not be built for this entry.");
            }
        }

        // Measures the actually rendered silhouette in the preview RenderTexture:
        // pixel bounding box of everything that differs from the clear colour
        // (sampled from the image corners, so no colour-space assumptions).
        // Rows/columns are only counted when they hold at least a couple of
        // sampled pixels, so single stray sparkle pixels cannot drag the box.
        private bool TryMeasureSpawnPreviewSilhouette(
            out int minX, out int maxX, out int minY, out int maxY)
        {
            minX = 0;
            maxX = 0;
            minY = 0;
            maxY = 0;
            if (spawnPreviewCamera == null || spawnPreviewTexture == null)
                return false;

            int width = spawnPreviewTexture.width;
            int height = spawnPreviewTexture.height;
            if (width < 4 || height < 4)
                return false;

            RenderTexture previousActive = RenderTexture.active;
            Texture2D scratch = null;
            try
            {
                spawnPreviewCamera.Render();
                RenderTexture.active = spawnPreviewTexture;
                scratch = new Texture2D(width, height, TextureFormat.RGBA32, false);
                scratch.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
                scratch.Apply(false);

                Color32[] pixels = scratch.GetPixels32();
                if (pixels == null || pixels.Length < width * height)
                    return false;

                int bottomLeft = (height - 1) * width;
                int backgroundR = (pixels[0].r + pixels[width - 1].r + pixels[bottomLeft].r + pixels[width * height - 1].r) / 4;
                int backgroundG = (pixels[0].g + pixels[width - 1].g + pixels[bottomLeft].g + pixels[width * height - 1].g) / 4;
                int backgroundB = (pixels[0].b + pixels[width - 1].b + pixels[bottomLeft].b + pixels[width * height - 1].b) / 4;

                int[] columnCounts = new int[width];
                int[] rowCounts = new int[height];
                int total = 0;
                for (int y = 0; y < height; y += 2)
                {
                    int rowOffset = y * width;
                    for (int x = 0; x < width; x += 2)
                    {
                        Color32 pixel = pixels[rowOffset + x];
                        int difference =
                            Math.Abs(pixel.r - backgroundR) +
                            Math.Abs(pixel.g - backgroundG) +
                            Math.Abs(pixel.b - backgroundB);
                        if (difference > 30)
                        {
                            columnCounts[x]++;
                            rowCounts[y]++;
                            total++;
                        }
                    }
                }

                if (total < 40)
                    return false;

                // Prefer extents backed by at least two sampled pixels; fall
                // back to single sampled pixels for very thin items.
                for (int minSamples = 2; minSamples >= 1; minSamples--)
                {
                    minX = -1;
                    maxX = -1;
                    minY = -1;
                    maxY = -1;
                    for (int x = 0; x < width; x++)
                    {
                        if (columnCounts[x] < minSamples) continue;
                        if (minX < 0) minX = x;
                        maxX = x;
                    }
                    for (int y = 0; y < height; y++)
                    {
                        if (rowCounts[y] < minSamples) continue;
                        if (minY < 0) minY = y;
                        maxY = y;
                    }
                    if (minX >= 0 && minY >= 0 && maxX >= minX && maxY >= minY)
                        return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                RenderTexture.active = previousActive;
                if (scratch != null)
                {
                    try { UnityEngine.Object.Destroy(scratch); } catch { }
                }
            }
        }

        // Refines the bounds-based centring with the picture that is actually
        // drawn. The 3D AABB centre can sit well away from the visible centre
        // (invisible/helper geometry inside the bounds, and perspective making
        // the top of an elevated-camera shot larger than the bottom), which
        // showed up as whole items sitting too high in the frame.
        //
        // The silhouette box is measured at four turntable angles. Each angle's
        // needed screen-space shift is converted back into pivot space and
        // averaged: a shift fixed in pivot space rotates together with the
        // item, so the visual centre stays in the middle at every angle instead
        // of only at the angle it was measured at. The same measurements cap
        // the on-screen size, so no angle can clip against the frame top.
        // Any failure simply keeps the bounds-based result from before.
        private void CalibrateSpawnPreviewSilhouette()
        {
            if (spawnPreviewPivot == null || spawnPreviewModel == null ||
                spawnPreviewCamera == null || spawnPreviewTexture == null)
                return;

            int width = spawnPreviewTexture.width;
            int height = spawnPreviewTexture.height;
            if (width < 4 || height < 4)
                return;

            float pivotScale = spawnPreviewPivot.localScale.x;
            if (float.IsNaN(pivotScale) || float.IsInfinity(pivotScale) || pivotScale <= 0f)
                pivotScale = 1f;

            int calibrationCount = SpawnPreviewCalibrationYaws.Length;
            bool[] hasSample = new bool[calibrationCount];
            float[] centreX = new float[calibrationCount];
            float[] centreY = new float[calibrationCount];
            float maxOccupancy = 0f;
            int usableSamples = 0;

            for (int i = 0; i < calibrationCount; i++)
            {
                spawnPreviewPivot.localRotation =
                    Quaternion.AngleAxis(SpawnPreviewCalibrationYaws[i], Vector3.up);
                spawnPreviewPivot.localPosition = Vector3.zero;

                int minX, maxX, minY, maxY;
                if (!TryMeasureSpawnPreviewSilhouette(out minX, out maxX, out minY, out maxY))
                    continue;

                hasSample[i] = true;
                centreX[i] = (minX + maxX) * 0.5f;
                centreY[i] = (minY + maxY) * 0.5f;
                float occupancy = Mathf.Max(
                    (maxX - minX + 1) / (float)width,
                    (maxY - minY + 1) / (float)height);
                if (!float.IsNaN(occupancy) && !float.IsInfinity(occupancy) && occupancy > maxOccupancy)
                    maxOccupancy = occupancy;
                usableSamples++;
            }

            if (usableSamples == 0)
            {
                spawnPreviewPivot.localRotation = Quaternion.identity;
                spawnPreviewPivot.localPosition = Vector3.zero;
                return;
            }

            // Read-back orientation self-check: shift the model by a known
            // amount along the camera up/right axes and observe which way the
            // measured pixel box moves. This makes the correction direction
            // correct regardless of how the platform orders texture rows.
            float xSign = 1f;
            float ySign = 1f;
            if (hasSample[0])
            {
                spawnPreviewPivot.localRotation = Quaternion.identity;
                spawnPreviewPivot.localPosition = Vector3.zero;
                Vector3 cameraRight = spawnPreviewCamera.transform.right;
                Vector3 cameraUp = spawnPreviewCamera.transform.up;
                Vector3 baseLocalPosition = spawnPreviewModel.localPosition;
                const float probeWorldShift = 0.12f;
                int probeMinX, probeMaxX, probeMinY, probeMaxY;

                spawnPreviewModel.localPosition =
                    baseLocalPosition + cameraUp * (probeWorldShift / pivotScale);
                if (TryMeasureSpawnPreviewSilhouette(
                        out probeMinX, out probeMaxX, out probeMinY, out probeMaxY))
                {
                    float movedY = (probeMinY + probeMaxY) * 0.5f - centreY[0];
                    if (movedY < -2f) ySign = -1f;
                    else if (movedY > 2f) ySign = 1f;
                }
                spawnPreviewModel.localPosition = baseLocalPosition;

                spawnPreviewModel.localPosition =
                    baseLocalPosition + cameraRight * (probeWorldShift / pivotScale);
                if (TryMeasureSpawnPreviewSilhouette(
                        out probeMinX, out probeMaxX, out probeMinY, out probeMaxY))
                {
                    float movedX = (probeMinX + probeMaxX) * 0.5f - centreX[0];
                    if (movedX < -2f) xSign = -1f;
                    else if (movedX > 2f) xSign = 1f;
                }
                spawnPreviewModel.localPosition = baseLocalPosition;
            }

            float visibleHeightWorld =
                2f * SpawnPreviewCameraDistance *
                Mathf.Tan(0.5f * SpawnPreviewCameraFov * Mathf.Deg2Rad);
            float worldPerPixel = visibleHeightWorld / height;
            Transform cameraTransform = spawnPreviewCamera.transform;
            Vector3 sumLocalShift = Vector3.zero;
            int shiftSamples = 0;

            for (int i = 0; i < calibrationCount; i++)
            {
                if (!hasSample[i])
                    continue;

                float offsetXPixels = xSign * (centreX[i] - (width - 1) * 0.5f);
                float offsetYPixels = ySign * (centreY[i] - (height - 1) * 0.5f);
                Vector3 worldShift =
                    cameraTransform.right * (-offsetXPixels * worldPerPixel) +
                    cameraTransform.up * (-offsetYPixels * worldPerPixel);

                // World shift -> pivot space at this yaw. The pivot scale is
                // uniform, so dividing by it yields the model-local offset
                // that produces exactly this world shift at any yaw.
                Quaternion inverseYaw =
                    Quaternion.AngleAxis(-SpawnPreviewCalibrationYaws[i], Vector3.up);
                Vector3 localShift = inverseYaw * worldShift / pivotScale;
                if (!IsFiniteSpawnPreviewVector(localShift))
                    continue;

                sumLocalShift += localShift;
                shiftSamples++;
            }

            if (shiftSamples > 0)
            {
                Vector3 averageShift = sumLocalShift / shiftSamples;
                float maxLocalShift = SpawnPreviewMaxCenterShiftWorld / pivotScale;
                float shiftMagnitude = averageShift.magnitude;
                if (!float.IsNaN(shiftMagnitude) && !float.IsInfinity(shiftMagnitude) &&
                    shiftMagnitude > maxLocalShift && shiftMagnitude > 0f)
                {
                    averageShift *= maxLocalShift / shiftMagnitude;
                }

                if (IsFiniteSpawnPreviewVector(averageShift))
                    spawnPreviewModel.localPosition += averageShift;
            }

            // Size safety from the same measurements: if any measured angle
            // fills more than the cap of the frame, shrink around the pivot
            // (the bounds/visual centre) until it fits with margin.
            if (maxOccupancy > SpawnPreviewSilhouetteMaxOccupancy &&
                !float.IsNaN(maxOccupancy) && !float.IsInfinity(maxOccupancy) && maxOccupancy > 0f)
            {
                float correction = SpawnPreviewSilhouetteTargetOccupancy / maxOccupancy;
                if (!float.IsNaN(correction) && !float.IsInfinity(correction) && correction < 1f)
                    spawnPreviewPivot.localScale *= correction;
            }

            spawnPreviewPivot.localRotation = Quaternion.identity;
            spawnPreviewPivot.localPosition = Vector3.zero;
        }

        // Places the preview camera on a fixed three-quarter product angle and
        // aims it at the world origin, which is exactly where PrepareSpawnPreview
        // centres every item. Re-asserted on every Ensure call so the framing can
        // never drift even if something else touched the camera.
        private void ApplySpawnPreviewCameraFraming()
        {
            if (spawnPreviewCamera == null)
                return;

            Transform cameraTransform = spawnPreviewCamera.transform;
            cameraTransform.position =
                SpawnPreviewWorldOrigin + SpawnPreviewCameraDirection * SpawnPreviewCameraDistance;
            cameraTransform.LookAt(SpawnPreviewWorldOrigin);

            spawnPreviewCamera.fieldOfView = SpawnPreviewCameraFov;
            float aspect = (float)SpawnPreviewTextureWidth / SpawnPreviewTextureHeight;
            if (aspect > 0f && !float.IsNaN(aspect) && !float.IsInfinity(aspect))
                spawnPreviewCamera.aspect = aspect;
            spawnPreviewCamera.nearClipPlane = 0.03f;
            spawnPreviewCamera.farClipPlane = 18f;
            spawnPreviewCamera.rect = new Rect(0f, 0f, 1f, 1f);
        }

        private bool EnsureSpawnPreviewResources()
        {
            try
            {
                if (spawnPreviewTexture == null || !spawnPreviewTexture.IsCreated())
                {
                    if (spawnPreviewTexture != null)
                    {
                        try { spawnPreviewTexture.Release(); } catch { }
                        UnityEngine.Object.Destroy(spawnPreviewTexture);
                    }

                    spawnPreviewTexture = new RenderTexture(
                        SpawnPreviewTextureWidth, SpawnPreviewTextureHeight, 16, RenderTextureFormat.ARGB32)
                    {
                        name = "IW_SpawnPreview_RT",
                        antiAliasing = 4,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    spawnPreviewTexture.Create();
                }

                int previewMask = 1 << SpawnPreviewLayer;
                if (spawnPreviewCamera == null)
                {
                    GameObject cameraObject = new GameObject("IW Spawn Preview Camera");
                    cameraObject.hideFlags = HideFlags.HideAndDontSave;
                    cameraObject.layer = SpawnPreviewLayer;

                    spawnPreviewCamera = cameraObject.AddComponent<Camera>();
                    spawnPreviewCamera.clearFlags = CameraClearFlags.SolidColor;
                    spawnPreviewCamera.backgroundColor = SpawnPreviewBackgroundColor;
                    spawnPreviewCamera.cullingMask = previewMask;
                    spawnPreviewCamera.useOcclusionCulling = false;
                    spawnPreviewCamera.allowHDR = false;
                    spawnPreviewCamera.allowMSAA = true;
                    spawnPreviewCamera.targetTexture = spawnPreviewTexture;
                    spawnPreviewCamera.depth = 100f;
                    ApplySpawnPreviewCameraFraming();
                    // Enabled as a normal camera so the preview works with both
                    // Built-in and Scriptable Render Pipelines.
                    spawnPreviewCamera.enabled = true;
                }
                else
                {
                    spawnPreviewCamera.targetTexture = spawnPreviewTexture;
                    spawnPreviewCamera.backgroundColor = SpawnPreviewBackgroundColor;
                    spawnPreviewCamera.cullingMask = previewMask;
                    ApplySpawnPreviewCameraFraming();
                    spawnPreviewCamera.enabled = true;
                }

                if (spawnPreviewKeyLight == null)
                {
                    GameObject lightObject = new GameObject("IW Spawn Preview Key Light");
                    lightObject.hideFlags = HideFlags.HideAndDontSave;
                    lightObject.layer = SpawnPreviewLayer;
                    lightObject.transform.position = SpawnPreviewWorldOrigin;
                    lightObject.transform.rotation = Quaternion.Euler(38f, -28f, 0f);
                    spawnPreviewKeyLight = lightObject.AddComponent<Light>();
                    spawnPreviewKeyLight.type = LightType.Directional;
                    spawnPreviewKeyLight.color = new Color(0.82f, 0.90f, 1f, 1f);
                    spawnPreviewKeyLight.intensity = 1.15f;
                    spawnPreviewKeyLight.cullingMask = previewMask;
                }

                if (spawnPreviewFillLight == null)
                {
                    GameObject lightObject = new GameObject("IW Spawn Preview Fill Light");
                    lightObject.hideFlags = HideFlags.HideAndDontSave;
                    lightObject.layer = SpawnPreviewLayer;
                    lightObject.transform.position = SpawnPreviewWorldOrigin;
                    lightObject.transform.rotation = Quaternion.Euler(24f, 145f, 0f);
                    spawnPreviewFillLight = lightObject.AddComponent<Light>();
                    spawnPreviewFillLight.type = LightType.Directional;
                    spawnPreviewFillLight.color = new Color(0.58f, 0.72f, 0.88f, 1f);
                    spawnPreviewFillLight.intensity = 0.5f;
                    spawnPreviewFillLight.cullingMask = previewMask;
                }

                if (spawnPreviewRoot == null)
                {
                    spawnPreviewRoot = new GameObject("IW Spawn Preview Root");
                    spawnPreviewRoot.hideFlags = HideFlags.HideAndDontSave;
                    spawnPreviewRoot.layer = SpawnPreviewLayer;
                    spawnPreviewRoot.transform.position = SpawnPreviewWorldOrigin;
                    spawnPreviewRoot.transform.rotation = Quaternion.identity;
                    spawnPreviewRoot.SetActive(false);
                }

                return spawnPreviewTexture != null && spawnPreviewCamera != null && spawnPreviewRoot != null;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[SpawnPreview] Preview resources failed: " + ex);
                SetSpawnPreviewUnavailable("Preview resources could not be created.");
                return false;
            }
        }

        private static void SetSpawnPreviewLayer(GameObject root, int layer)
        {
            if (root == null)
                return;

            root.layer = layer;
            Transform transform = root.transform;
            for (int i = 0; i < transform.childCount; i++)
                SetSpawnPreviewLayer(transform.GetChild(i).gameObject, layer);
        }

        private static void DisableSpawnPreviewGameplayComponents(GameObject root)
        {
            if (root == null)
                return;

            // Renderer is a Component, not a Behaviour, so this only disables
            // scripts, Animator, NavMeshAgent, AudioListener and similar behaviours.
            Behaviour[] behaviours = root.GetComponentsInChildren<Behaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                Behaviour behaviour = behaviours[i];
                if (behaviour != null)
                    behaviour.enabled = false;
            }

            Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
                if (colliders[i] != null) colliders[i].enabled = false;

            Rigidbody[] bodies = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < bodies.Length; i++)
            {
                Rigidbody body = bodies[i];
                if (body == null) continue;
                body.isKinematic = true;
                body.useGravity = false;
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }

            AudioSource[] audioSources = root.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audioSources.Length; i++)
            {
                if (audioSources[i] == null) continue;
                audioSources[i].Stop();
                audioSources[i].enabled = false;
            }

            ParticleSystem[] particles = root.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
                if (particles[i] != null) particles[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            Light[] lights = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
                if (lights[i] != null) lights[i].enabled = false;

            Camera[] cameras = root.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cameras.Length; i++)
                if (cameras[i] != null) cameras[i].enabled = false;
        }

        private void ReleaseSpawnPreviewModel()
        {
            if (spawnPreviewRoot != null)
            {
                try { spawnPreviewRoot.SetActive(false); } catch { }
            }

            // Destroying the pivot destroys the cloned model with it and leaves
            // no empty pivot objects accumulating under the preview root.
            if (spawnPreviewPivot != null)
            {
                try { UnityEngine.Object.Destroy(spawnPreviewPivot.gameObject); } catch { }
            }
            else if (spawnPreviewModelObject != null)
            {
                try { UnityEngine.Object.Destroy(spawnPreviewModelObject); } catch { }
            }

            spawnPreviewPivot = null;
            spawnPreviewModelObject = null;
            spawnPreviewModel = null;
            spawnPreviewHasModel = false;
            // Status and unavailable reason intentionally survive a release: the
            // card must keep explaining why the "PHOTO UNAVAILABLE" frame is shown
            // instead of falling back to a blank or stale previous item image.
        }

        private void CleanupSpawnPreview()
        {
            ReleaseSpawnPreviewModel();
            spawnPreviewSelectionSource = null;
            spawnPreviewSelectionSection = -1;
            spawnPreviewSelectionDirty = true;

            if (spawnPreviewCamera != null)
            {
                try
                {
                    spawnPreviewCamera.enabled = false;
                    spawnPreviewCamera.targetTexture = null;
                    UnityEngine.Object.Destroy(spawnPreviewCamera.gameObject);
                }
                catch { }
            }
            if (spawnPreviewKeyLight != null)
            {
                try { UnityEngine.Object.Destroy(spawnPreviewKeyLight.gameObject); } catch { }
            }
            if (spawnPreviewFillLight != null)
            {
                try { UnityEngine.Object.Destroy(spawnPreviewFillLight.gameObject); } catch { }
            }
            if (spawnPreviewRoot != null)
            {
                try { UnityEngine.Object.Destroy(spawnPreviewRoot); } catch { }
            }
            if (spawnPreviewTexture != null)
            {
                try
                {
                    spawnPreviewTexture.Release();
                    UnityEngine.Object.Destroy(spawnPreviewTexture);
                }
                catch { }
            }

            spawnPreviewCamera = null;
            spawnPreviewKeyLight = null;
            spawnPreviewFillLight = null;
            spawnPreviewRoot = null;
            spawnPreviewTexture = null;
        }

        private static Rect GetCenteredSpawnPreviewRect(Rect area, float aspect)
        {
            if (area.width <= 1f || area.height <= 1f ||
                aspect <= 0f || float.IsNaN(aspect) || float.IsInfinity(aspect))
                return area;

            float fittedWidth = area.width;
            float fittedHeight = fittedWidth / aspect;
            if (fittedHeight > area.height)
            {
                fittedHeight = area.height;
                fittedWidth = fittedHeight * aspect;
            }

            // Equal margins on both axes (and both sides): the fitted rect is
            // geometrically centred in its area, never pinned to a corner.
            float x = area.x + (area.width - fittedWidth) * 0.5f;
            float y = area.y + (area.height - fittedHeight) * 0.5f;
            return new Rect(x, y, fittedWidth, fittedHeight);
        }

        private void EnsureSpawnPreviewPlaceholderStyles()
        {
            if (spawnPreviewUnavailableTitleStyle != null && spawnPreviewUnavailableReasonStyle != null)
                return;

            spawnPreviewUnavailableTitleStyle = new GUIStyle(sectionStyle ?? GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            spawnPreviewUnavailableTitleStyle.normal.textColor = UIThemeStyleRender.TextHeader;

            spawnPreviewUnavailableReasonStyle = new GUIStyle(featureStatusStyle ?? GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 10,
                fontStyle = FontStyle.Normal,
                wordWrap = true,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            spawnPreviewUnavailableReasonStyle.normal.textColor = UIThemeStyleRender.TextMuted;
        }

        private void DrawSpawnPreviewImage(Rect rect)
        {
            Color previous = GUI.color;
            if (panelBackground != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.76f);
                DrawRoundedSurface(rect, panelBackground);
            }
            else
            {
                GUI.color = new Color(0.035f, 0.035f, 0.039f, 0.92f);
                DrawRoundedSurface(rect, panelBackground);
            }

            const float pad = 6f;
            Rect inner = new Rect(
                rect.x + pad,
                rect.y + pad,
                Mathf.Max(1f, rect.width - pad * 2f),
                Mathf.Max(1f, rect.height - pad * 2f));

            bool hasPhoto = spawnPreviewHasModel &&
                            spawnPreviewTexture != null &&
                            spawnPreviewTexture.IsCreated();
            float textureAspect = spawnPreviewTexture != null && spawnPreviewTexture.height > 0
                ? (float)spawnPreviewTexture.width / spawnPreviewTexture.height
                : (float)SpawnPreviewTextureWidth / SpawnPreviewTextureHeight;
            Rect fitted = GetCenteredSpawnPreviewRect(inner, textureAspect);

            // Fill the whole inner area with the camera clear colour first. The
            // render texture's background is exactly this colour, so any bars
            // around the aspect-fitted photo blend in seamlessly instead of
            // showing a mismatched square patch over the panel.
            GUI.color = SpawnPreviewBackgroundColor;
            GUI.DrawTexture(inner, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

            if (hasPhoto)
            {
                // Brief fade-in when a new item's photo appears; settled frames
                // (the overwhelming majority) take the plain white path.
                float fadeT = Mathf.Clamp01(
                    (Time.unscaledTime - spawnPreviewReadyTime) / 0.3f);
                GUI.color = fadeT >= 1f
                    ? Color.white
                    : new Color(1f, 1f, 1f, Anim.EaseOutCubic(fadeT));
                GUI.DrawTexture(fitted, spawnPreviewTexture, ScaleMode.StretchToFill, true);

                if (surfaceRingControl != null)
                {
                    DrawRoundedSurface(fitted, surfaceRingControl);
                }
            }
            else
            {
                // Every entry gets a frame: either its live photo, or this explicit
                // centred placeholder. Never a blank box and never the previous
                // item's image left behind after the selection moved on.
                EnsureSpawnPreviewPlaceholderStyles();

                if (surfaceRingControl != null)
                {
                    GUI.color = Color.white;
                    DrawRoundedSurface(inner, surfaceRingControl);
                }

                string reason = !string.IsNullOrEmpty(spawnPreviewUnavailableReason)
                    ? spawnPreviewUnavailableReason
                    : spawnPreviewStatus;
                const float titleHeight = 20f;
                const float reasonHeight = 30f;
                const float blockHeight = titleHeight + 4f + reasonHeight;
                float blockY = inner.y + Mathf.Max(0f, (inner.height - blockHeight) * 0.5f);

                GUI.color = Color.white;
                GUI.Label(
                    new Rect(inner.x + 10f, blockY, Mathf.Max(1f, inner.width - 20f), titleHeight),
                    Loc.T("PHOTO UNAVAILABLE"),
                    spawnPreviewUnavailableTitleStyle ?? bodyStyle);

                GUI.color = Color.white;
                GUI.Label(
                    new Rect(inner.x + 14f, blockY + titleHeight + 4f,
                        Mathf.Max(1f, inner.width - 28f), reasonHeight),
                    reason,
                    spawnPreviewUnavailableReasonStyle ?? featureStatusStyle ?? bodyStyle);
            }

            GUI.color = previous;
        }

        private void DrawSpawnTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Spawn",
                "Browse the catalog, select an entry, and spawn it when ready."
            );

            RefreshHostState(false);

            // Build each catalog once when the Spawn page is first opened.
            // Empty results are still considered initialized; the user can retry
            // explicitly with the catalog REFRESH button instead of rescanning every GUI pass.
            if (!itemCatalogInitialized)
                RefreshItemSpawnCatalog();

            if (!valuableCatalogInitialized)
            {
                valuableCatalogInitialized = true;
                RefreshValuableSpawnCatalog();
            }

            const float tabGap = 7f;
            const float tabHeight = 29f;
            float tabY = area.y + 53f;
            float tabWidth = (area.width - tabGap * 2f) / 3f;

            if (DrawSpawnCatalogRow(
                new Rect(area.x, tabY, tabWidth, tabHeight),
                "ITEMS  ·  " + itemSpawnEntries.Count,
                spawnActiveSection == SpawnSectionItems,
                "spawn-tab-items"))
            {
                SetSpawnActiveSection(SpawnSectionItems);
            }

            if (DrawSpawnCatalogRow(
                new Rect(area.x + tabWidth + tabGap, tabY, tabWidth, tabHeight),
                "VALUABLES  ·  " + valuableSpawnEntries.Count,
                spawnActiveSection == SpawnSectionValuables,
                "spawn-tab-valuables"))
            {
                SetSpawnActiveSection(SpawnSectionValuables);
            }

            if (DrawSpawnCatalogRow(
                new Rect(area.x + (tabWidth + tabGap) * 2f, tabY, tabWidth, tabHeight),
                "COSMETIC BOXES",
                spawnActiveSection == SpawnSectionCosmeticBoxes,
                "spawn-tab-boxes"))
            {
                SetSpawnActiveSection(SpawnSectionCosmeticBoxes);
            }

            Rect content = new Rect(area.x, tabY + tabHeight + 10f, area.width, 402f);

            // Short fade/slide when switching sub-sections. The group itself is
            // always present (offset 0 when settled) so the nested scroll views
            // keep stable control IDs and never lose their scroll position at
            // the end of the animation; only the tint is skipped when settled.
            float sectionEase = Anim.LocalTransitionEase(0.26f);
            bool sectionAnimating = sectionEase < 0.999f;
            Color previousSectionColor = GUI.color;
            if (sectionAnimating)
            {
                Color sectionColor = GUI.color;
                sectionColor.a *= Mathf.Lerp(0.65f, 1f, sectionEase);
                GUI.color = sectionColor;
            }

            GUI.BeginGroup(new Rect(
                0f,
                sectionAnimating ? Mathf.Lerp(8f, 0f, sectionEase) : 0f,
                area.width,
                area.height));
            try
            {
                if (spawnActiveSection == SpawnSectionItems)
                    DrawItemSpawnSection(content);
                else if (spawnActiveSection == SpawnSectionValuables)
                    DrawSpawnCatalogSection(content, true);
                else
                    DrawSpawnCosmeticBoxes(content);
            }
            finally
            {
                GUI.EndGroup();
                if (sectionAnimating)
                    GUI.color = previousSectionColor;
            }

            float statusY = content.yMax - area.y + 7f;
            DrawStatus(area, statusY);
        }

        // Dedicated Items browser. It uses the validated item records rather than
        // treating every dictionary key as a spawnable item. Valuables retain their
        // separate legacy renderer below.
        private void DrawItemSpawnSection(Rect area)
        {
            int total = itemSpawnCatalogRecords.Count;
            int shown = CountItemSpawnMatches(itemSpawnSearch);

            const float controlGap = 6f;
            const float sortWidth = 66f;
            const float refreshWidth = 74f;
            float searchWidth = Mathf.Max(150f, area.width - sortWidth - refreshWidth - controlGap * 2f);
            Rect searchRect = new Rect(area.x, area.y, searchWidth, 23f);

            string nextSearch = DrawSpawnSearchField(searchRect, itemSpawnSearch, shown, total);
            if (nextSearch != itemSpawnSearch)
            {
                itemSpawnSearch = nextSearch;
                itemSpawnScroll = Vector2.zero;
            }

            float sortX = area.x + searchWidth + controlGap;
            if (DrawActionButton(
                new Rect(sortX, area.y, sortWidth, 23f),
                itemSpawnSortDescending ? "Z–A" : "A–Z",
                UIThemeStyleRender.TextMuted))
            {
                itemSpawnSortDescending = !itemSpawnSortDescending;
                itemSpawnScroll = Vector2.zero;
            }

            float refreshX = sortX + sortWidth + controlGap;
            if (DrawActionButton(
                new Rect(refreshX, area.y, refreshWidth, 23f),
                "↻  REFRESH",
                UIThemeStyleRender.Accent))
            {
                RefreshItemSpawnCatalog();
                itemSpawnScroll = Vector2.zero;
                spawnPreviewSelectionDirty = true;
                total = itemSpawnCatalogRecords.Count;
                shown = CountItemSpawnMatches(itemSpawnSearch);
            }

            float cardY = area.y + 31f;
            const float cardHeight = 332f;
            const float cardGap = 10f;
            float listWidth = Mathf.Clamp((area.width - cardGap) * 0.59f, 260f, area.width - 205f);
            float detailWidth = area.width - listWidth - cardGap;

            Rect listCard = new Rect(area.x, cardY, listWidth, cardHeight);
            Rect detailCard = new Rect(listCard.xMax + cardGap, cardY, detailWidth, cardHeight);

            DrawCard(listCard, "ITEM LIBRARY  ·  " + shown + " / " + total);
            DrawItemSpawnDetailsCard(detailCard);

            Rect listArea = new Rect(
                listCard.x + 10f,
                listCard.y + 34f,
                listCard.width - 20f,
                listCard.height - 44f);

            DrawItemSpawnRows(listArea);
        }

        private int CountItemSpawnMatches(string query)
        {
            return GetItemRecordRows(query).Count;
        }

        // Source indexes of the item records that match the search, in display order.
        private List<int> GetItemRecordRows(string query)
        {
            List<int> rows = itemRecordRows.Rows;
            if (!itemRecordRows.Begin(spawnCatalogVersion, query, itemSpawnSortDescending))
                return rows;

            for (int i = 0; i < itemSpawnCatalogRecords.Count; i++)
            {
                ItemSpawnCatalogRecord record = itemSpawnCatalogRecords[i];
                if (record != null && MatchesSpawnSearch(record.SearchText, query))
                    rows.Add(i);
            }

            rows.Sort((a, b) =>
            {
                int compare = string.Compare(
                    itemSpawnCatalogRecords[a].Label,
                    itemSpawnCatalogRecords[b].Label,
                    StringComparison.OrdinalIgnoreCase);
                return itemSpawnSortDescending ? -compare : compare;
            });
            return rows;
        }

        // Rows of a scroll list that intersect the visible area. Rows outside of it are
        // clipped anyway, but used to cost a full set of draw calls each.
        private static void GetVisibleRows(
            float scrollY, float viewHeight, float rowPitch, int count, out int first, out int last)
        {
            first = Mathf.Clamp(Mathf.FloorToInt((scrollY - 1f) / rowPitch), 0, Mathf.Max(0, count - 1));
            last = Mathf.Min(count - 1, Mathf.FloorToInt((scrollY + viewHeight + 1f) / rowPitch));
        }

        // Keeps the hover highlight of a list consistent when its hovered row leaves the
        // view or another entry takes its place (search, sort order).
        private static void TrackRowHover(
            SpawnRowIndex index, string key, float rowPitch, Rect firstRow, int first, int last)
        {
            if (index.HoverRow >= 0 &&
                (index.HoverRow < first || index.HoverRow > last || index.Rows[index.HoverRow] != index.HoverId))
            {
                Anim.HoverProgress(index.HoverRect, key, index.HoverId, false, Anim.KindButtonHover);
                index.HoverRow = -1;
            }

            Vector2 mouse = Event.current.mousePosition;
            int row = Mathf.FloorToInt(mouse.y / rowPitch);
            if (row < first || row > last || row >= index.Rows.Count)
                return;

            Rect rect = firstRow;
            rect.y = row * rowPitch;
            if (!rect.Contains(mouse))
                return;

            index.HoverRow = row;
            index.HoverId = index.Rows[row];
            index.HoverRect = rect;
        }

        private void DrawItemSpawnRows(Rect area)
        {
            if (itemSpawnCatalogRecords.Count == 0)
            {
                GUI.Label(
                    area,
                    Loc.T("No compatible item prefabs are registered yet. Press Refresh after the level has loaded."),
                    bodyStyle);
                return;
            }

            List<int> rows = GetItemRecordRows(itemSpawnSearch);

            if (rows.Count == 0)
            {
                GUI.Label(area, Loc.T("No matching items. Search also checks the game's resource path."), bodyStyle);
                return;
            }

            const float rowHeight = 42f;
            const float rowGap = 5f;
            float contentHeight = rows.Count * (rowHeight + rowGap);

            bool pointerInside = area.Contains(Event.current.mousePosition);
            itemSpawnScroll = GUI.BeginScrollView(
                area,
                itemSpawnScroll,
                new Rect(0f, 0f, area.width - 14f, contentHeight),
                false,
                contentHeight > area.height);

            const string rowKey = "spawn-item-";
            int first;
            int last;
            GetVisibleRows(itemSpawnScroll.y, area.height, rowHeight + rowGap, rows.Count, out first, out last);
            if (IsRepaintEvent())
                TrackRowHover(itemRecordRows, rowKey, rowHeight + rowGap,
                    new Rect(0f, 0f, area.width - 16f, rowHeight), first, last);

            // A click next to the list must not reach the hidden part of a row.
            if (Event.current.type == EventType.MouseDown && !pointerInside)
                last = first - 1;

            for (int visibleIndex = first; visibleIndex <= last; visibleIndex++)
            {
                int sourceIndex = rows[visibleIndex];
                ItemSpawnCatalogRecord record = itemSpawnCatalogRecords[sourceIndex];
                Rect row = new Rect(0f, visibleIndex * (rowHeight + rowGap), area.width - 16f, rowHeight);
                if (DrawItemSpawnRow(
                    row,
                    record,
                    sourceIndex == selectedItemSpawnIndex,
                    rowKey,
                    sourceIndex))
                {
                    selectedItemSpawnIndex = sourceIndex;
                    spawnPreviewSelectionDirty = true;
                }
            }

            GUI.EndScrollView();
        }

        // Returns true when the row was clicked.
        private bool DrawItemSpawnRow(
            Rect rect,
            ItemSpawnCatalogRecord record,
            bool selected,
            string key,
            int keyId)
        {
            Event e = Event.current;
            bool hovered = e != null && rect.Contains(e.mousePosition);

            if (e != null && e.type == EventType.MouseDown && hovered && e.button == 0)
            {
                e.Use();
                Anim.TriggerPress(rect, key, keyId, Anim.KindButtonPress);
                return true;
            }

            if (e == null || e.type != EventType.Repaint || record == null)
                return false;

            float hoverBlend = Anim.HoverProgress(rect, key, keyId, hovered, Anim.KindButtonHover);
            float pressBlend = Anim.PressProgress(rect, key, keyId, Anim.KindButtonPress);
            Color previous = GUI.color;

            GUI.color = Color.white;
            DrawRoundedSurface(rect, selected ? buttonActiveBackground : buttonBackground);

            if (hoverBlend > 0.001f)
            {
                GUI.color = new Color(1f, 1f, 1f, hoverBlend * 0.55f);
                DrawRoundedSurface(rect, buttonHoverBackground);
            }

            if (selected)
            {
                Color accent = UIThemeStyleRender.Accent;
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.16f);
                DrawRoundedSurface(rect, surfaceRingControl);
            }

            if (pressBlend > 0.001f)
            {
                GUI.color = new Color(1f, 1f, 1f, pressBlend * 0.25f);
                DrawRoundedSurface(rect, buttonActiveBackground);
            }

            // Text brightens with the hover fade instead of snapping on/off.
            GUI.color = selected
                ? UIThemeStyleRender.TextHeader
                : Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, hoverBlend * 0.9f);
            GUI.Label(
                new Rect(rect.x + 10f, rect.y + 4f, rect.width - 24f, 19f),
                record.Label,
                bodyStyle);

            GUI.color = record.HasLocalPrefab ? UIThemeStyleRender.TextMuted : UIThemeStyleRender.AccentGlow;
            string sourceInfo = record.HasLocalPrefab ? "LOCAL PREFAB" : "RESOURCE PATH · NETWORK SPAWN";
            GUI.Label(
                new Rect(rect.x + 10f, rect.y + 23f, rect.width - 20f, 14f),
                sourceInfo,
                featureStatusStyle);

            if (selected)
            {
                GUI.color = UIThemeStyleRender.Accent;
                GUI.Label(
                    new Rect(rect.xMax - 23f, rect.y + 3f, 16f, 18f),
                    Loc.T("✓"),
                    bodyStyle);
            }

            GUI.color = previous;
            return false;
        }

        private static bool TryConvertSpawnPrice(object rawValue, out float price)
        {
            price = 0f;
            if (rawValue == null)
                return false;

            try
            {
                if (!(rawValue is byte) && !(rawValue is short) && !(rawValue is int) &&
                    !(rawValue is long) && !(rawValue is float) && !(rawValue is double) &&
                    !(rawValue is decimal))
                    return false;

                price = Convert.ToSingle(rawValue);
                return !float.IsNaN(price) && !float.IsInfinity(price) && price >= 0f;
            }
            catch
            {
                price = 0f;
                return false;
            }
        }

        private static bool IsValidSpawnPriceRange(float minimum, float maximum)
        {
            return !float.IsNaN(minimum) && !float.IsInfinity(minimum) &&
                   !float.IsNaN(maximum) && !float.IsInfinity(maximum) &&
                   minimum >= 0f && maximum > 0f && maximum >= minimum;
        }

        private static bool TryReadSpawnPriceField(object owner, string fieldName, out float value)
        {
            value = 0f;
            if (owner == null || string.IsNullOrEmpty(fieldName))
                return false;

            try
            {
                FieldInfo field = GetCachedField(owner.GetType(), fieldName);
                return field != null && TryConvertSpawnPrice(field.GetValue(owner), out value);
            }
            catch
            {
                value = 0f;
                return false;
            }
        }

        private static bool TryGetSpawnItemPriceRange(Item item, out float minimum, out float maximum)
        {
            minimum = 0f;
            maximum = 0f;
            if (item == null)
                return false;

            // Item pricing is defined by ItemAttributes.itemValueMin/itemValueMax.
            // ItemAttributes.value is only the runtime result and is commonly still
            // its prefab default (100) before the game calls ItemAttributes.GetValue().
            GameObject prefab = GetItemSpawnLocalPrefab(item);
            if (prefab == null)
                return false;

            ItemAttributes attributes = null;
            try { attributes = prefab.GetComponentInChildren<ItemAttributes>(true); }
            catch { }
            if (attributes == null)
                return false;

            if (itemValueMinField == null)
                itemValueMinField = GetCachedField(typeof(ItemAttributes), "itemValueMin");
            if (itemValueMaxField == null)
                itemValueMaxField = GetCachedField(typeof(ItemAttributes), "itemValueMax");
            if (itemValueMinField == null || itemValueMaxField == null)
                return false;

            try
            {
                if (!TryConvertSpawnPrice(itemValueMinField.GetValue(attributes), out minimum) ||
                    !TryConvertSpawnPrice(itemValueMaxField.GetValue(attributes), out maximum))
                    return false;

                return IsValidSpawnPriceRange(minimum, maximum);
            }
            catch
            {
                minimum = 0f;
                maximum = 0f;
                return false;
            }
        }

        private static bool TryGetSpawnValuablePriceRange(
            PrefabRef entry,
            out float minimum,
            out float maximum)
        {
            minimum = 0f;
            maximum = 0f;
            if (entry == null || entry.Prefab == null)
                return false;

            ValuableObject valuable = null;
            try { valuable = entry.Prefab.GetComponentInChildren<ValuableObject>(true); }
            catch { }
            if (valuable == null)
                return false;

            // The actual dollarValueCurrent/original fields are assigned by
            // DollarValueSetLogic() when a valuable is spawned. On the catalog prefab
            // they can still contain the default 100, so read the preset range first.
            if (valuableDollarValueOverrideField == null)
                valuableDollarValueOverrideField = GetCachedField(typeof(ValuableObject), "dollarValueOverride");
            if (valuableValuePresetField == null)
                valuableValuePresetField = GetCachedField(typeof(ValuableObject), "valuePreset");

            float overridePrice = 0f;
            bool hasOverride = valuableDollarValueOverrideField != null &&
                TryConvertSpawnPrice(
                    valuableDollarValueOverrideField.GetValue(valuable), out overridePrice);
            if (hasOverride && overridePrice > 0f)
            {
                minimum = maximum = overridePrice;
                return true;
            }

            object valuePreset = null;
            try
            {
                if (valuableValuePresetField != null)
                    valuePreset = valuableValuePresetField.GetValue(valuable);
            }
            catch { }

            if (valuePreset != null)
            {
                float presetMinimum;
                float presetMaximum;
                if (TryReadSpawnPriceField(valuePreset, "valueMin", out presetMinimum) &&
                    TryReadSpawnPriceField(valuePreset, "valueMax", out presetMaximum) &&
                    IsValidSpawnPriceRange(presetMinimum, presetMaximum))
                {
                    minimum = presetMinimum;
                    maximum = presetMaximum;
                    return true;
                }
            }

            // A set flag distinguishes a real spawned runtime value from the
            // prefab's uninitialized default fields. Original is stable even if the
            // object has since lost value from damage, so prefer it over current.
            bool valueWasSet = false;
            try
            {
                if (valuableDollarValueSetField == null)
                    valuableDollarValueSetField = GetCachedField(typeof(ValuableObject), "dollarValueSet");
                if (valuableDollarValueSetField != null)
                    valueWasSet = Convert.ToBoolean(valuableDollarValueSetField.GetValue(valuable));
            }
            catch { }

            if (!valueWasSet)
                return false;

            if (valuableDollarValueOriginalField == null)
                valuableDollarValueOriginalField = GetCachedField(typeof(ValuableObject), "dollarValueOriginal");
            if (valuableDollarValueCurrentField == null)
                valuableDollarValueCurrentField = GetCachedField(typeof(ValuableObject), "dollarValueCurrent");

            float runtimePrice = 0f;
            if (valuableDollarValueOriginalField != null &&
                TryConvertSpawnPrice(valuableDollarValueOriginalField.GetValue(valuable), out runtimePrice) &&
                runtimePrice > 0f)
            {
                minimum = maximum = runtimePrice;
                return true;
            }
            if (valuableDollarValueCurrentField != null &&
                TryConvertSpawnPrice(valuableDollarValueCurrentField.GetValue(valuable), out runtimePrice) &&
                runtimePrice > 0f)
            {
                minimum = maximum = runtimePrice;
                return true;
            }

            minimum = maximum = 0f;
            return false;
        }

        private const float SpawnPriceRefreshInterval = 0.5f;
        private object spawnPriceSource;
        private string spawnPriceText;
        private float spawnPriceExpire;

        // The price comes from prefab data (component search + reflection), so the label of
        // the selected entry is kept for a moment instead of being rebuilt on every GUI event.
        private string GetSpawnPriceLabel(Item item, PrefabRef valuable)
        {
            object source = valuable != null ? (object)valuable : item;
            float now = Time.unscaledTime;
            if (spawnPriceText != null && now < spawnPriceExpire &&
                object.ReferenceEquals(source, spawnPriceSource))
                return spawnPriceText;

            float minimum;
            float maximum;
            bool hasPrice = valuable != null
                ? TryGetSpawnValuablePriceRange(valuable, out minimum, out maximum)
                : TryGetSpawnItemPriceRange(item, out minimum, out maximum);

            spawnPriceSource = source;
            spawnPriceExpire = now + SpawnPriceRefreshInterval;
            spawnPriceText = hasPrice ? FormatSpawnPriceLabel(minimum, maximum) : "PRICE  UNAVAILABLE";
            return spawnPriceText;
        }

        private static string FormatSpawnPrice(float price)
        {
            return "$" + Mathf.RoundToInt(price).ToString("N0");
        }

        private static string FormatSpawnPriceLabel(float minimum, float maximum)
        {
            if (Mathf.Abs(maximum - minimum) < 0.5f)
                return "PRICE  " + FormatSpawnPrice(minimum);

            return "PRICE RANGE  " + FormatSpawnPrice(minimum) + " – " + FormatSpawnPrice(maximum);
        }

        private void DrawItemSpawnDetailsCard(Rect card)
        {
            DrawCard(card, "SELECTED ITEM");

            ItemSpawnCatalogRecord record = selectedItemSpawnIndex >= 0 &&
                selectedItemSpawnIndex < itemSpawnCatalogRecords.Count
                ? itemSpawnCatalogRecords[selectedItemSpawnIndex]
                : null;

            Rect imageRect = new Rect(card.x + 12f, card.y + 35f, card.width - 24f, 156f);
            DrawSpawnPreviewImage(imageRect);

            if (record == null)
            {
                GUI.Label(
                    new Rect(card.x + 12f, card.y + 202f, card.width - 24f, 36f),
                    Loc.T("Select an item from the catalog to inspect its game prefab."),
                    featureStatusStyle);
            }
            else
            {
                GUI.Label(
                    new Rect(card.x + 12f, card.y + 198f, card.width - 24f, 24f),
                    record.Label,
                    sectionStyle);

                string priceLabel = GetSpawnPriceLabel(record.Item, null);
                Color previousPriceColor = GUI.color;
                GUI.color = UIThemeStyleRender.AccentGlow;
                GUI.Label(
                    new Rect(card.x + 12f, card.y + 220f, card.width - 24f, 18f),
                    priceLabel,
                    bodyStyle);
                GUI.color = previousPriceColor;

                string availability = record.HasLocalPrefab
                    ? "Local prefab available"
                    : "Resource path available; local preview unavailable";
                GUI.Label(
                    new Rect(card.x + 12f, card.y + 240f, card.width - 24f, 16f),
                    availability,
                    featureStatusStyle);

                if (itemSpawnPathStyle == null)
                {
                    itemSpawnPathStyle = featureStatusStyle != null
                        ? new GUIStyle(featureStatusStyle)
                        : new GUIStyle(GUI.skin.label);
                    itemSpawnPathStyle.clipping = TextClipping.Clip;
                    itemSpawnPathStyle.wordWrap = false;
                }
                GUI.Label(
                    new Rect(card.x + 12f, card.y + 258f, card.width - 24f, 18f),
                    string.IsNullOrEmpty(record.ResourcePath) ? Loc.T("No network resource path") : record.ResourcePath,
                    itemSpawnPathStyle);
            }

            float spawnButtonY = card.yMax - 48f;
            bool canSpawn = cachedHostOrSolo && record != null && CanSpawnItemRecord(record);
            Rect spawnItemBtn = HostSlot(new Rect(card.x + 12f, spawnButtonY, card.width - 24f, 32f));
            if (DrawActionButton(
                spawnItemBtn,
                "SPAWN ITEM",
                UIThemeStyleRender.Accent,
                canSpawn))
            {
                RefreshHostState(true);
                SpawnSelectedItem();
            }
            DrawHostBadge(spawnItemBtn);

            GUI.Label(
                new Rect(card.x + 12f, card.yMax - 14f, card.width - 24f, 10f),
                !cachedHostOrSolo
                    ? Loc.T("SPAWNING REQUIRES HOST / SOLO")
                    : record == null
                        ? Loc.T("SELECT AN ITEM")
                        : CanSpawnItemRecord(record)
                            ? Loc.T("READY TO SPAWN")
                            : SemiFunc.IsMultiplayer()
                                ? Loc.T("NO NETWORK RESOURCE PATH")
                                : Loc.T("LOCAL PREFAB NOT AVAILABLE"),
                featureStatusStyle);
        }

        private void DrawSpawnCatalogSection(Rect area, bool valuable)
        {
            List<string> labels = valuable ? valuableSpawnLabels : itemSpawnLabels;
            string search = valuable ? valuableSpawnSearch : itemSpawnSearch;
            int total = labels != null ? labels.Count : 0;
            int shown = labels != null
                ? GetSpawnLabelRows(valuable ? valuableRows : itemLabelRows, labels, search).Count
                : 0;

            const float controlGap = 6f;
            const float sortWidth = 66f;
            const float refreshWidth = 74f;
            float searchWidth = Mathf.Max(150f, area.width - sortWidth - refreshWidth - controlGap * 2f);
            Rect searchRect = new Rect(area.x, area.y, searchWidth, 23f);

            string nextSearch = DrawSpawnSearchField(searchRect, search, shown, total);
            if (nextSearch != search)
            {
                if (valuable)
                {
                    valuableSpawnSearch = nextSearch;
                    valuableSpawnScroll = Vector2.zero;
                }
                else
                {
                    itemSpawnSearch = nextSearch;
                    itemSpawnScroll = Vector2.zero;
                }
            }

            float sortX = area.x + searchWidth + controlGap;
            if (DrawActionButton(
                new Rect(sortX, area.y, sortWidth, 23f),
                spawnSortDescending ? "Z–A" : "A–Z",
                UIThemeStyleRender.TextMuted))
            {
                spawnSortDescending = !spawnSortDescending;
                if (valuable) valuableSpawnScroll = Vector2.zero;
                else itemSpawnScroll = Vector2.zero;
            }

            float refreshX = sortX + sortWidth + controlGap;
            if (DrawActionButton(
                new Rect(refreshX, area.y, refreshWidth, 23f),
                "↻  REFRESH",
                UIThemeStyleRender.Accent))
            {
                if (valuable)
                {
                    valuableCatalogInitialized = true;
                    RefreshValuableSpawnCatalog();
                    valuableSpawnScroll = Vector2.zero;
                }
                else
                {
                    RefreshItemSpawnCatalog();
                    itemSpawnScroll = Vector2.zero;
                }

                labels = valuable ? valuableSpawnLabels : itemSpawnLabels;
                total = labels.Count;
                spawnPreviewSelectionDirty = true;
            }

            float cardY = area.y + 31f;
            const float cardHeight = 332f;
            const float cardGap = 10f;
            float listWidth = Mathf.Clamp((area.width - cardGap) * 0.61f, 260f, area.width - 205f);
            float detailWidth = area.width - listWidth - cardGap;

            Rect listCard = new Rect(area.x, cardY, listWidth, cardHeight);
            Rect detailCard = new Rect(listCard.xMax + cardGap, cardY, detailWidth, cardHeight);

            DrawCard(listCard, valuable ? "VALUABLE CATALOG" : "ITEM CATALOG");
            DrawSpawnSelectionPreviewCard(detailCard, valuable, labels);

            int selectedIndex = valuable ? selectedValuableIndex : selectedItemSpawnIndex;
            if (total > 0)
                selectedIndex = Mathf.Clamp(selectedIndex, 0, total - 1);
            else
                selectedIndex = -1;

            Rect listArea = new Rect(
                listCard.x + 10f,
                listCard.y + 34f,
                listCard.width - 20f,
                listCard.height - 44f);

            if (valuable)
            {
                int clicked = DrawSpawnCatalogRows(
                    listArea, labels, valuableRows, valuableSpawnSearch, ref valuableSpawnScroll, selectedIndex, "valuable-");
                if (clicked >= 0)
                {
                    selectedValuableIndex = clicked;
                    spawnPreviewSelectionDirty = true;
                }
            }
            else
            {
                int clicked = DrawSpawnCatalogRows(
                    listArea, labels, itemLabelRows, itemSpawnSearch, ref itemSpawnScroll, selectedIndex, "item-");
                if (clicked >= 0)
                {
                    selectedItemSpawnIndex = clicked;
                    spawnPreviewSelectionDirty = true;
                }
            }
        }

        private void DrawSpawnSelectionPreviewCard(Rect card, bool valuable, List<string> labels)
        {
            DrawCard(card, "LIVE GAME PREVIEW");

            int selectedIndex = valuable ? selectedValuableIndex : selectedItemSpawnIndex;
            bool hasSelection = labels != null && labels.Count > 0;
            if (hasSelection)
                selectedIndex = Mathf.Clamp(selectedIndex, 0, labels.Count - 1);
            else
                selectedIndex = -1;

            Rect imageRect = new Rect(card.x + 12f, card.y + 35f, card.width - 24f, 164f);
            DrawSpawnPreviewImage(imageRect);

            GUI.Label(
                new Rect(card.x + 12f, card.y + 204f, card.width - 24f, 14f),
                valuable ? Loc.T("VALUABLE PREFAB") : Loc.T("ITEM PREFAB"),
                featureStatusStyle);

            string selectedName = selectedIndex >= 0
                ? labels[selectedIndex]
                : "Nothing selected";
            GUI.Label(
                new Rect(card.x + 12f, card.y + 218f, card.width - 24f, 28f),
                selectedName,
                sectionStyle);

            string valuablePriceLabel = selectedIndex < 0 ? "PRICE  —" : "PRICE  UNAVAILABLE";
            if (selectedIndex >= 0)
            {
                if (valuable && selectedIndex < valuableSpawnEntries.Count)
                {
                    valuablePriceLabel = GetSpawnPriceLabel(null, valuableSpawnEntries[selectedIndex]);
                }
                else if (!valuable && selectedIndex < itemSpawnCatalogRecords.Count)
                {
                    ItemSpawnCatalogRecord itemRecord = itemSpawnCatalogRecords[selectedIndex];
                    if (itemRecord != null)
                        valuablePriceLabel = GetSpawnPriceLabel(itemRecord.Item, null);
                }
            }
            Color previousPriceColor = GUI.color;
            GUI.color = UIThemeStyleRender.AccentGlow;
            GUI.Label(
                new Rect(card.x + 12f, card.y + 246f, card.width - 24f, 18f),
                valuablePriceLabel,
                bodyStyle);
            GUI.color = previousPriceColor;

            GUI.Label(
                new Rect(card.x + 12f, card.y + 266f, card.width - 24f, 16f),
                spawnPreviewStatus,
                featureStatusStyle);

            float spawnButtonY = card.yMax - 48f;
            bool canSpawn = cachedHostOrSolo && selectedIndex >= 0;
            Rect spawnPreviewBtn = HostSlot(new Rect(card.x + 12f, spawnButtonY, card.width - 24f, 32f));
            if (DrawActionButton(
                spawnPreviewBtn,
                valuable ? "SPAWN VALUABLE" : "SPAWN ITEM",
                UIThemeStyleRender.Accent,
                canSpawn))
            {
                RefreshHostState(true);
                if (valuable)
                {
                    selectedValuableIndex = selectedIndex;
                    SpawnSelectedValuable();
                }
                else
                {
                    selectedItemSpawnIndex = selectedIndex;
                    SpawnSelectedItem();
                }
            }
            DrawHostBadge(spawnPreviewBtn);

            GUI.Label(
                new Rect(card.x + 12f, card.yMax - 14f, card.width - 24f, 10f),
                cachedHostOrSolo ? Loc.T("HOST / SOLO ACCESS") : Loc.T("SPAWNING REQUIRES HOST / SOLO"),
                featureStatusStyle);
        }

        // Returns the source index of the clicked row, or -1.
        private int DrawSpawnCatalogRows(
            Rect area,
            List<string> labels,
            SpawnRowIndex index,
            string filter,
            ref Vector2 scroll,
            int selectedIndex,
            string key)
        {
            if (labels == null || labels.Count == 0)
            {
                GUI.Label(area, Loc.T("Catalog is empty. Press Refresh to try again."), bodyStyle);
                return -1;
            }

            List<int> rows = GetSpawnLabelRows(index, labels, filter);

            if (rows.Count == 0)
            {
                GUI.Label(area, Loc.T("No matching entries. Try a shorter search."), bodyStyle);
                return -1;
            }

            const float rowHeight = 27f;
            const float rowGap = 4f;
            float contentHeight = rows.Count * (rowHeight + rowGap);

            bool pointerInside = area.Contains(Event.current.mousePosition);
            scroll = GUI.BeginScrollView(
                area,
                scroll,
                new Rect(0f, 0f, area.width - 14f, contentHeight),
                false,
                contentHeight > area.height);

            int first;
            int last;
            int clicked = -1;
            GetVisibleRows(scroll.y, area.height, rowHeight + rowGap, rows.Count, out first, out last);
            if (IsRepaintEvent())
                TrackRowHover(index, key, rowHeight + rowGap,
                    new Rect(0f, 0f, area.width - 16f, rowHeight), first, last);

            // A click next to the list must not reach the hidden part of a row.
            if (Event.current.type == EventType.MouseDown && !pointerInside)
                last = first - 1;

            for (int visibleIndex = first; visibleIndex <= last; visibleIndex++)
            {
                int sourceIndex = rows[visibleIndex];
                Rect row = new Rect(0f, visibleIndex * (rowHeight + rowGap), area.width - 16f, rowHeight);
                if (DrawSpawnCatalogRow(row, labels[sourceIndex], sourceIndex == selectedIndex, key, sourceIndex))
                    clicked = sourceIndex;
            }

            GUI.EndScrollView();
            return clicked;
        }

        // Source indexes of the labels that match the search, in display order.
        private List<int> GetSpawnLabelRows(SpawnRowIndex index, List<string> labels, string filter)
        {
            List<int> rows = index.Rows;
            if (!index.Begin(spawnCatalogVersion, filter, spawnSortDescending))
                return rows;

            for (int i = 0; i < labels.Count; i++)
            {
                if (MatchesSpawnSearch(labels[i], filter))
                    rows.Add(i);
            }

            rows.Sort((a, b) =>
            {
                int compare = string.Compare(labels[a], labels[b], StringComparison.OrdinalIgnoreCase);
                return spawnSortDescending ? -compare : compare;
            });
            return rows;
        }

        // Returns true when the row was clicked.
        private bool DrawSpawnCatalogRow(
            Rect rect,
            string label,
            bool selected,
            string key,
            int keyId = 0)
        {
            Event e = Event.current;
            bool hovered = e != null && rect.Contains(e.mousePosition);

            if (e != null && e.type == EventType.MouseDown && hovered && e.button == 0)
            {
                e.Use();
                Anim.TriggerPress(rect, key, keyId, Anim.KindButtonPress);
                return true;
            }

            if (e == null || e.type != EventType.Repaint)
                return false;

            float hoverBlend = Anim.HoverProgress(rect, key, keyId, hovered, Anim.KindButtonHover);
            float pressBlend = Anim.PressProgress(rect, key, keyId, Anim.KindButtonPress);
            Color previous = GUI.color;

            GUI.color = Color.white;
            DrawRoundedSurface(rect, selected ? buttonActiveBackground : buttonBackground);

            if (hoverBlend > 0.001f)
            {
                GUI.color = new Color(1f, 1f, 1f, hoverBlend * 0.55f);
                DrawRoundedSurface(rect, buttonHoverBackground);
            }

            if (selected)
            {
                Color accent = UIThemeStyleRender.Accent;
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.16f);
                DrawRoundedSurface(rect, surfaceRingControl);
            }

            if (pressBlend > 0.001f)
            {
                GUI.color = new Color(1f, 1f, 1f, pressBlend * 0.25f);
                DrawRoundedSurface(rect, buttonActiveBackground);
            }

            // Text brightens with the hover fade instead of snapping on/off.
            GUI.color = selected
                ? UIThemeStyleRender.TextHeader
                : Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, hoverBlend * 0.9f);
            GUI.Label(
                new Rect(rect.x + 10f, rect.y + 1f, rect.width - 34f, rect.height - 2f),
                label,
                bodyStyle);

            if (selected)
            {
                GUI.color = UIThemeStyleRender.Accent;
                GUI.Label(
                    new Rect(rect.xMax - 24f, rect.y + 1f, 16f, rect.height - 2f),
                    Loc.T("✓"),
                    bodyStyle);
            }

            GUI.color = previous;
            return false;
        }

        private void DrawSpawnCosmeticBoxes(Rect area)
        {
            const float gap = 10f;
            float cardY = area.y + 31f;
            const float cardHeight = 364f;
            float leftWidth = Mathf.Clamp((area.width - gap) * 0.56f, 260f, area.width - 205f);
            float rightWidth = area.width - leftWidth - gap;

            Rect optionsCard = new Rect(area.x, cardY, leftWidth, cardHeight);
            Rect previewCard = new Rect(optionsCard.xMax + gap, cardY, rightWidth, cardHeight);

            DrawCard(optionsCard, "COSMETIC BOX SPAWNER");
            GUI.Label(
                new Rect(optionsCard.x + 12f, optionsCard.y + 39f, optionsCard.width - 24f, 28f),
                Loc.T("Choose the rarity to preview its actual in-game box prefab."),
                bodyStyle);

            const float optionGap = 7f;
            float optionWidth = (optionsCard.width - 24f - optionGap) * 0.5f;
            float optionHeight = 38f;
            for (int i = 0; i < cosmeticBoxLabels.Length; i++)
            {
                int column = i % 2;
                int row = i / 2;
                Rect optionRect = new Rect(
                    optionsCard.x + 12f + column * (optionWidth + optionGap),
                    optionsCard.y + 76f + row * (optionHeight + 8f),
                    optionWidth,
                    optionHeight);

                if (DrawActionButton(
                    optionRect,
                    cosmeticBoxLabels[i] + (selectedCosmeticBoxIndex == i ? "  ✓" : ""),
                    selectedCosmeticBoxIndex == i ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted))
                {
                    selectedCosmeticBoxIndex = i;
                    spawnPreviewSelectionDirty = true;
                }
            }

            DrawDivider(new Rect(optionsCard.x + 12f, optionsCard.y + 185f, optionsCard.width - 24f, 1f));
            GUI.Label(
                new Rect(optionsCard.x + 12f, optionsCard.y + 198f, optionsCard.width - 24f, 35f),
                Loc.T("Selected rarity: ") + cosmeticBoxLabels[Mathf.Clamp(selectedCosmeticBoxIndex, 0, cosmeticBoxLabels.Length - 1)] +
                Loc.T("\nThe preview uses the box prefab registered by the game."),
                bodyStyle);
            GUI.Label(
                new Rect(optionsCard.x + 12f, optionsCard.y + 239f, optionsCard.width - 24f, 22f),
                cachedHostOrSolo ? Loc.T("Spawn access: available") : Loc.T("Spawn access: host / solo only"),
                featureStatusStyle);

            DrawToggle(
                new Rect(optionsCard.x + 12f, optionsCard.y + 266f, optionsCard.width - 24f, 20f),
                "Unlimited Cosmetic Boxes",
                ref unlimitedCosmeticBoxes);

            Rect spawnCosmeticBoxBtn = HostSlot(new Rect(optionsCard.x + 12f, optionsCard.yMax - 48f, optionsCard.width - 24f, 32f));
            if (DrawActionButton(
                spawnCosmeticBoxBtn,
                "SPAWN " + cosmeticBoxLabels[Mathf.Clamp(selectedCosmeticBoxIndex, 0, cosmeticBoxLabels.Length - 1)].ToUpperInvariant() + " BOX",
                UIThemeStyleRender.Accent,
                cachedHostOrSolo))
            {
                RefreshHostState(true);
                SpawnSelectedCosmeticBox();
            }
            DrawHostBadge(spawnCosmeticBoxBtn);

            DrawCard(previewCard, "LIVE GAME PREVIEW");
            Rect imageRect = new Rect(previewCard.x + 12f, previewCard.y + 35f, previewCard.width - 24f, 205f);
            DrawSpawnPreviewImage(imageRect);
            GUI.Label(
                new Rect(previewCard.x + 12f, previewCard.y + 247f, previewCard.width - 24f, 18f),
                cosmeticBoxLabels[Mathf.Clamp(selectedCosmeticBoxIndex, 0, cosmeticBoxLabels.Length - 1)] + Loc.T(" BOX"),
                sectionStyle);
            GUI.Label(
                new Rect(previewCard.x + 12f, previewCard.y + 270f, previewCard.width - 24f, 32f),
                spawnPreviewStatus,
                featureStatusStyle);
        }

        private static readonly char[] SpawnSearchSeparator = { ' ' };
        private static string spawnSearchTokenSource;
        private static string[] spawnSearchTokens;

        private static bool MatchesSpawnSearch(string label, string query)
        {
            if (string.IsNullOrEmpty(query))
                return true;
            if (string.IsNullOrEmpty(label))
                return false;

            // One query is matched against a whole catalog: split it once, not once per entry.
            if (!string.Equals(query, spawnSearchTokenSource, StringComparison.Ordinal))
            {
                spawnSearchTokens = query.Split(SpawnSearchSeparator, StringSplitOptions.RemoveEmptyEntries);
                spawnSearchTokenSource = query;
            }

            string[] tokens = spawnSearchTokens;
            for (int t = 0; t < tokens.Length; t++)
            {
                if (label.IndexOf(tokens[t], StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }

            return true;
        }

        // [ search field ............ ][ 12 / 87 ][ icon / x ]
        private string DrawSpawnSearchField(Rect rect, string value, int shown, int total)
        {
            value = value ?? "";

            if (spawnSearchHintStyle == null || spawnSearchCountStyle == null)
            {
                GUIStyle baseStyle = featureStatusStyle ?? GUI.skin.label;
                spawnSearchHintStyle = new GUIStyle(baseStyle);
                spawnSearchHintStyle.alignment = TextAnchor.MiddleLeft;
                spawnSearchHintStyle.clipping = TextClipping.Clip;
                spawnSearchHintStyle.wordWrap = false;
                spawnSearchCountStyle = new GUIStyle(baseStyle);
                spawnSearchCountStyle.alignment = TextAnchor.MiddleRight;
                spawnSearchCountStyle.wordWrap = false;
            }

            if (spawnSearchIcon == null)
                spawnSearchIcon = global::Insightware.Styles.InsightwareIconFactory.Create(6, 64);

            const float iconW = 20f;
            const float countW = 54f;
            Rect fieldRect = new Rect(rect.x, rect.y, rect.width - countW - iconW - 4f, rect.height);
            Rect countRect = new Rect(fieldRect.xMax, rect.y, countW, rect.height);
            Rect iconRect = new Rect(countRect.xMax + 4f, rect.y, iconW, rect.height);

            Color prev = GUI.color;
            Event e = Event.current;
            bool hasText = value.Length > 0;

            // The clear button is drawn before the TextField so the field cannot swallow its click.
            if (hasText)
            {
                bool hover = e != null && iconRect.Contains(e.mousePosition);
                GUI.color = hover ? UIThemeStyleRender.ToggleOff : UIThemeStyleRender.TextMuted;
                if (GUI.Button(iconRect, "×", spawnSearchCountStyle))
                {
                    GUIUtility.keyboardControl = 0;
                    GUI.color = prev;
                    return "";
                }
            }
            else if (e != null && e.type == EventType.Repaint && spawnSearchIcon != null)
            {
                GUI.color = UIThemeStyleRender.TextMuted;
                Rect ic = new Rect(iconRect.x + 3f, iconRect.y + (iconRect.height - 14f) * 0.5f, 14f, 14f);
                GUI.DrawTexture(ic, spawnSearchIcon, ScaleMode.ScaleToFit, true);
            }

            GUI.color = prev;

            string result = DrawModernTextField(fieldRect, value) ?? "";

            if (result.Length == 0)
            {
                GUI.color = new Color(prev.r, prev.g, prev.b, prev.a * 0.45f);
                GUI.Label(
                    new Rect(fieldRect.x + 8f, fieldRect.y, fieldRect.width - 12f, fieldRect.height),
                    Loc.T("Search by name..."),
                    spawnSearchHintStyle
                );
            }

            if (hasText && shown == 0)
                GUI.color = UIThemeStyleRender.ToggleOff;
            else if (hasText)
                GUI.color = UIThemeStyleRender.AccentGlow;
            else
                GUI.color = UIThemeStyleRender.TextMuted;

            GUI.Label(countRect, hasText ? (shown + Loc.T(" / ") + total) : total.ToString(), spawnSearchCountStyle);
            GUI.color = prev;

            return result;
        }

        private void DrawSpawnList(
            Rect area,
            List<string> labels,
            string filter,
            ref Vector2 scroll,
            Action<int> onSelect)
        {
            if (labels == null || labels.Count == 0)
            {
                GUI.Label(
                    area,
                    Loc.T("Catalog is empty (start a level)."),
                    bodyStyle
                );
                return;
            }

            spawnFilterBuffer.Clear();
            for (int i = 0; i < labels.Count; i++)
            {
                if (MatchesSpawnSearch(labels[i], filter))
                    spawnFilterBuffer.Add(i);
            }

            if (spawnFilterBuffer.Count == 0)
            {
                GUI.Label(
                    area,
                    Loc.T("Nothing found for \"") + (filter ?? Loc.T("")).Trim() + Loc.T("\"."),
                    bodyStyle
                );
                return;
            }

            const float btnH = 22f;
            const float btnGap = 7f;
            const int columns = 3;

            int rows = Mathf.CeilToInt(
                spawnFilterBuffer.Count / (float)columns
            );

            float contentH = rows * (btnH + btnGap);

            bool needsScroll = contentH > area.height;

            scroll = GUI.BeginScrollView(
                area,
                scroll,
                new Rect(
                    0f,
                    0f,
                    area.width - (needsScroll ? 16f : 0f),
                    contentH
                ),
                false,
                needsScroll
            );

            float innerW =
                area.width - (needsScroll ? 16f : 0f);

            float innerBtnW =
                (innerW - (columns - 1) * btnGap) / columns;

            for (int v = 0; v < spawnFilterBuffer.Count; v++)
            {
                int i = spawnFilterBuffer[v];
                int col = v % columns;
                int row = v / columns;

                Rect r = new Rect(
                    col * (innerBtnW + btnGap),
                    row * (btnH + btnGap),
                    innerBtnW,
                    btnH
                );

                if (DrawActionButton(
                    r,
                    labels[i],
                    UIThemeStyleRender.Accent))
                {
                    onSelect?.Invoke(i);
                    break;
                }
            }

            GUI.EndScrollView();
        }

        // ============================================================
        // ENEMY MASS ACTION
        // ============================================================

        private void KillAllMonsters()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus =
                    "Killing monsters is available only in host/solo.";
                return;
            }

            EnemyDirector director = EnemyDirector.instance;

            if (director == null || director.enemiesSpawned == null)
            {
                featureStatus = "EnemyDirector not found.";
                return;
            }

            List<EnemyParent> snapshot =
                new List<EnemyParent>(director.enemiesSpawned);

            int killed = 0;
            int despawned = 0;

            for (int i = 0; i < snapshot.Count; i++)
            {
                EnemyParent parent = snapshot[i];
                if (parent == null)
                    continue;

                Enemy enemy = GetEnemyFromParent(parent);
                bool handled = false;

                if (enemy != null && parent.EnableObject != null &&
                    parent.EnableObject.activeInHierarchy && KillEnemy(enemy))
                {
                    killed++;
                    handled = true;
                }

                if (handled)
                    continue;

                try
                {
                    MethodInfo despawnMethod =
                        FindMethod(parent.GetType(), "Despawn", 0);

                    if (despawnMethod != null)
                    {
                        despawnMethod.Invoke(parent, null);
                        despawned++;
                        handled = true;
                    }
                }
                catch { }

                if (!handled)
                {
                    try
                    {
                        if (parent.gameObject != null)
                        {
                            UnityEngine.Object.Destroy(parent.gameObject);
                            despawned++;
                        }
                    }
                    catch { }
                }
            }

            featureStatus =
                "Monsters killed: " + killed +
                ". Despawned: " + despawned + ".";
        }

        // ============================================================
        // OVERVIEW
        // ============================================================

        // Shared layout of the Overview page; GetOverviewContentHeight and
        // DrawOverviewTab must stay in sync (same idea as the Level tab).
        private const float OverviewHeaderHeight = 49f;
        private const float OverviewCardGap = 12f;
        private const float OverviewCameraCardHeight = 111f;   // without drawers
        private const float OverviewFlashCardHeight = 118f;    // without drawers
        private const float OverviewModesCardHeight = 172f;
        private const float OverviewStatusHeight = 28f;
        private const float OverviewFovDrawerHeight = 40f;
        private const float OverviewVisionDrawerHeight = 112f;
        private const float OverviewFullbrightDrawerHeight = 66f;
        private const float OverviewFlashValueDrawerHeight = 40f;
        private const float OverviewCrawlDrawerHeight = 100f;
        private const float OverviewPriceDrawerHeight = 66f;   // Economy -> VALUABLES
        private const float OverviewTokenDrawerHeight = 58f;   // Economy -> SHOP
        private const float RapidFireDrawerHeight = 66f;       // Self -> WEAPONS

        // The page grows with every open drawer so nothing is ever clipped; the
        // scroll view only appears on small windows while a drawer is open.
        private float GetOverviewContentHeight()
        {
            float cameraExtra =
                OverviewVisionDrawerHeight * Anim.Smooth01(visionDrawerT) +
                OverviewFovDrawerHeight * Anim.Smooth01(fovDrawerT) +
                OverviewFullbrightDrawerHeight * Anim.Smooth01(fullbrightDrawerT);
            float flashExtra =
                OverviewFlashValueDrawerHeight * Anim.Smooth01(flashlightIntensityDrawerT) +
                OverviewFlashValueDrawerHeight * Anim.Smooth01(flashlightAngleDrawerT) +
                OverviewCrawlDrawerHeight * Anim.Smooth01(flashlightCrawlDrawerT);
            return OverviewHeaderHeight +
                   Mathf.Max(
                       OverviewCameraCardHeight + cameraExtra,
                       OverviewFlashCardHeight + flashExtra) +
                   OverviewCardGap +
                   OverviewModesCardHeight + 8f +
                   OverviewStatusHeight + 8f;
        }

        private void DrawOverviewTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Overview",
                "Vision, camera, and visual settings."
            );

            float cardTop = area.y + OverviewHeaderHeight;
            float columnWidth = (area.width - OverviewCardGap) * 0.5f;
            const float gearGutter = 26f;   // same gap the Rapid Fire gear uses

            // 0..1 expansion of every gear drawer, eased like the Island panels.
            float visionT = Anim.Smooth01(visionDrawerT);
            float fovT = Anim.Smooth01(fovDrawerT);
            float fullbrightT = Anim.Smooth01(fullbrightDrawerT);
            float intensityT = Anim.Smooth01(flashlightIntensityDrawerT);
            float angleT = Anim.Smooth01(flashlightAngleDrawerT);
            float crawlT = Anim.Smooth01(flashlightCrawlDrawerT);

            float visionExtra = OverviewVisionDrawerHeight * visionT;
            float fovExtra = OverviewFovDrawerHeight * fovT;
            float fullbrightExtra = OverviewFullbrightDrawerHeight * fullbrightT;
            float intensityExtra = OverviewFlashValueDrawerHeight * intensityT;
            float angleExtra = OverviewFlashValueDrawerHeight * angleT;
            float crawlExtra = OverviewCrawlDrawerHeight * crawlT;

            // CAMERA
            Rect cameraCard = new Rect(
                area.x,
                cardTop,
                columnWidth,
                OverviewCameraCardHeight + visionExtra + fovExtra + fullbrightExtra
            );

            DrawCard(cameraCard, "CAMERA");

            // Every gear row: the toggle is shortened by the gear gutter and the
            // gear sits at the END of the row - next to the function, never on
            // it (same layout as the Rapid Fire gear).
            float rowY = cameraCard.y + 35f;

            // Enhanced Vision (+ gear drawer)
            Rect visionRow = new Rect(cameraCard.x + 12f, rowY, cameraCard.width - 24f, 20f);
            DrawToggle(
                new Rect(visionRow.x, visionRow.y, visionRow.width - gearGutter, 20f),
                "Enhanced Vision",
                ref betterVision
            );
            if (DrawGearButton(
                    new Rect(visionRow.xMax - 20f, visionRow.y, 20f, 20f),
                    ref visionGearHover, visionT))
            {
                visionDrawerOpen = !visionDrawerOpen;
                featureStatus = visionDrawerOpen
                    ? "Enhanced Vision settings opened."
                    : "Enhanced Vision settings closed.";
            }
            rowY += 23f + visionExtra;

            // Field of View (FOV) (+ gear drawer)
            Rect fovRow = new Rect(cameraCard.x + 12f, rowY, cameraCard.width - 24f, 20f);
            DrawToggle(
                new Rect(fovRow.x, fovRow.y, fovRow.width - gearGutter, 20f),
                "Field of View (FOV)",
                ref customFov
            );
            DrawFovGear(new Rect(fovRow.xMax - 20f, fovRow.y, 20f, 20f));
            rowY += 23f + fovExtra;

            // Fullbright (+ gear drawer)
            Rect fullbrightRow = new Rect(cameraCard.x + 12f, rowY, cameraCard.width - 24f, 20f);
            DrawToggle(
                new Rect(fullbrightRow.x, fullbrightRow.y, fullbrightRow.width - gearGutter, 20f),
                "Fullbright",
                ref fullbright
            );
            if (DrawGearButton(
                    new Rect(fullbrightRow.xMax - 20f, fullbrightRow.y, 20f, 20f),
                    ref fullbrightGearHover, fullbrightT))
            {
                fullbrightDrawerOpen = !fullbrightDrawerOpen;
                featureStatus = fullbrightDrawerOpen
                    ? "Fullbright settings opened."
                    : "Fullbright settings closed.";
            }

            // Drawer contents render on top of the card surface, each sliding
            // in underneath its own function row.
            if (visionT > 0.004f)
                DrawVisionDrawer(cameraCard, visionRow.y + 20f, visionT);
            if (fovT > 0.004f)
                DrawFovDrawer(cameraCard, fovRow.y + 20f, fovT);
            if (fullbrightT > 0.004f)
                DrawFullbrightDrawer(cameraCard, fullbrightRow.y + 20f, fullbrightT);

            // FLASHLIGHT
            Rect flashCard = new Rect(
                area.x + columnWidth + OverviewCardGap,
                cardTop,
                columnWidth,
                OverviewFlashCardHeight + intensityExtra + angleExtra + crawlExtra
            );

            DrawCard(flashCard, "FLASHLIGHT");

            float flashY = flashCard.y + 35f;

            // Adjust Intensity (+ gear drawer with the Intensity slider)
            Rect intensityRow = new Rect(flashCard.x + 12f, flashY, flashCard.width - 24f, 20f);
            DrawToggle(
                new Rect(intensityRow.x, intensityRow.y, intensityRow.width - gearGutter, 20f),
                "Adjust Intensity",
                ref flashlightIntensityEnabled
            );
            if (DrawGearButton(
                    new Rect(intensityRow.xMax - 20f, intensityRow.y, 20f, 20f),
                    ref flashlightIntensityGearHover, intensityT))
            {
                flashlightIntensityDrawerOpen = !flashlightIntensityDrawerOpen;
                featureStatus = flashlightIntensityDrawerOpen
                    ? "Adjust Intensity settings opened."
                    : "Adjust Intensity settings closed.";
            }
            flashY += 23f + intensityExtra;

            // Adjust Angle (+ gear drawer with the Angle slider, up to 180°)
            Rect angleRow = new Rect(flashCard.x + 12f, flashY, flashCard.width - 24f, 20f);
            DrawToggle(
                new Rect(angleRow.x, angleRow.y, angleRow.width - gearGutter, 20f),
                "Adjust Angle",
                ref flashlightAngleEnabled
            );
            if (DrawGearButton(
                    new Rect(angleRow.xMax - 20f, angleRow.y, 20f, 20f),
                    ref flashlightAngleGearHover, angleT))
            {
                flashlightAngleDrawerOpen = !flashlightAngleDrawerOpen;
                featureStatus = flashlightAngleDrawerOpen
                    ? "Adjust Angle settings opened."
                    : "Adjust Angle settings closed.";
            }
            flashY += 23f + angleExtra;

            // Works While Crawling (+ gear drawer)
            Rect crawlRow = new Rect(flashCard.x + 12f, flashY, flashCard.width - 24f, 20f);
            DrawToggle(
                new Rect(crawlRow.x, crawlRow.y, crawlRow.width - gearGutter, 20f),
                "Works While Crawling",
                ref flashlightCrawl
            );
            if (DrawGearButton(
                    new Rect(crawlRow.xMax - 20f, crawlRow.y, 20f, 20f),
                    ref flashlightCrawlGearHover, crawlT))
            {
                flashlightCrawlDrawerOpen = !flashlightCrawlDrawerOpen;
                featureStatus = flashlightCrawlDrawerOpen
                    ? "Flashlight state settings opened."
                    : "Flashlight state settings closed.";
            }
            flashY += 23f + crawlExtra;

            // The value of every function lives in ITS OWN gear drawer: no
            // shared cards, no extra windows.
            if (intensityT > 0.004f)
                DrawFlashValueDrawer(
                    flashCard, intensityRow.y + 20f, intensityT,
                    flashlightIntensityEnabled,
                    "Intensity", ref flashlightIntensityMultiplier, 0.5f, 10f, "0.0x");
            if (angleT > 0.004f)
                DrawFlashValueDrawer(
                    flashCard, angleRow.y + 20f, angleT,
                    flashlightAngleEnabled,
                    "Angle", ref flashlightAngle, 1f, 180f, "0°");
            if (crawlT > 0.004f)
                DrawCrawlDrawer(flashCard, crawlRow.y + 20f, crawlT);

            // WORLD VISUALS moved to VISUAL -> Visualizer. The flashlight value
            // sliders live in the gear drawers now, so the card that used to
            // hold them is gone and the camera modes follow directly.
            float cardsBottom = cardTop +
                                Mathf.Max(
                                    OverviewCameraCardHeight + visionExtra + fovExtra + fullbrightExtra,
                                    OverviewFlashCardHeight + intensityExtra + angleExtra + crawlExtra);

            Rect modesCard = new Rect(
                area.x,
                cardsBottom + OverviewCardGap,
                area.width,
                OverviewModesCardHeight);
            DrawCameraModesCard(modesCard);

            DrawStatus(area, modesCard.yMax - area.y + 8f);
        }

        // Shared drawer chrome for the gear settings: a hairline divider and
        // the caller's controls, sliding and fading in underneath the function
        // row - the same liquid-glass language as the rest of the menu. While
        // the function itself is off the controls are dimmed but stay usable,
        // exactly like dependent controls on the ESP tab.
        private void DrawGearDrawerHost(
            Rect card, float top, float t, float height, bool featureOn,
            Action<float, float> drawContent)
        {
            Color previous = GUI.color;
            GUI.BeginGroup(new Rect(card.x, top - 2f, card.width, (height + 2f) * t));
            try
            {
                float contentAlpha = t * Mathf.Lerp(0.45f, 1f, featureOn ? 1f : 0f);
                float slide = (1f - t) * 7f;

                DrawDivider(new Rect(12f, 2f + slide * 0.5f, card.width - 24f, 1f));

                GUI.color = new Color(1f, 1f, 1f, contentAlpha);
                drawContent(slide, card.width);
            }
            finally
            {
                GUI.EndGroup();
                GUI.color = previous;
            }
        }

        // Enhanced Vision gear: contrast / saturation sliders, "remove
        // darkness fully" and "don't blind from bright". Slider changes reset
        // the rescan timer so the new grading values apply immediately.
        private void DrawVisionDrawer(Rect card, float top, float t)
        {
            float contrastBefore = visionContrast;
            float saturationBefore = visionSaturation;

            DrawGearDrawerHost(card, top, t, OverviewVisionDrawerHeight, betterVision, (slide, width) =>
            {
                DrawSlider(new Rect(12f, 8f + slide, width - 24f, 22f), 0f, "Contrast", ref visionContrast, 0f, 50f, "0");
                DrawSlider(new Rect(12f, 34f + slide, width - 24f, 22f), 0f, "Saturation", ref visionSaturation, 0f, 50f, "0");
                DrawToggle(new Rect(12f, 60f + slide, width - 24f, 20f), "Remove Darkness Fully", ref visionRemoveDarkness);
                DrawToggle(new Rect(12f, 84f + slide, width - 24f, 20f), "Don't Blind From Bright", ref visionNoBlindBright);
            });

            if (!Mathf.Approximately(contrastBefore, visionContrast) ||
                !Mathf.Approximately(saturationBefore, visionSaturation))
                visionScanTimer = 0f;
        }

        // FOV gear: the slider that used to open inline.
        private void DrawFovDrawer(Rect card, float top, float t)
        {
            DrawGearDrawerHost(card, top, t, OverviewFovDrawerHeight, customFov, (slide, width) =>
            {
                DrawSlider(new Rect(12f, 9f + slide, width - 24f, 22f), 0f, "FOV", ref customFovValue, 50f, 120f, "0°");
            });
        }

        // Fullbright gear: brightness and the "only in dark zones" switch.
        private void DrawFullbrightDrawer(Rect card, float top, float t)
        {
            DrawGearDrawerHost(card, top, t, OverviewFullbrightDrawerHeight, fullbright, (slide, width) =>
            {
                DrawSlider(new Rect(12f, 8f + slide, width - 24f, 22f), 0f, "Brightness", ref fullbrightBrightness, 0.3f, 1.5f, "0.00");
                DrawToggle(new Rect(12f, 34f + slide, width - 24f, 20f), "Only In Dark Zones", ref fullbrightOnlyDark);
            });
        }

        // Adjust Intensity / Adjust Angle gear: change smoothness and the
        // "other players' flashlights" switch of THIS function - the two
        // drawers are fully independent of each other.
        // One flashlight function's gear drawer: the value slider of exactly
        // that function, sliding in underneath its own row. The slider always
        // writes the real setting, so what you drag is what the light gets the
        // very next frame.
        private void DrawFlashValueDrawer(
            Rect card, float top, float t, bool featureOn,
            string label, ref float value, float min, float max, string format)
        {
            float localValue = value;
            DrawGearDrawerHost(card, top, t, OverviewFlashValueDrawerHeight, featureOn, (slide, width) =>
            {
                DrawSlider(new Rect(12f, 8f + slide, width - 24f, 22f), 0f, label, ref localValue, min, max, format);
            });
            value = localValue;
        }

        // Works While Crawling gear: which states may switch the light off and
        // whether the vanilla low-battery flicker is kept.
        private void DrawCrawlDrawer(Rect card, float top, float t)
        {
            DrawGearDrawerHost(card, top, t, OverviewCrawlDrawerHeight, flashlightCrawl, (slide, width) =>
            {
                DrawToggle(new Rect(12f, 5f + slide, width - 24f, 20f), "Keep On While Crouching", ref flashlightKeepCrouch);
                DrawToggle(new Rect(12f, 27f + slide, width - 24f, 20f), "Keep On While Crawling", ref flashlightKeepCrawl);
                DrawToggle(new Rect(12f, 49f + slide, width - 24f, 20f), "Keep On While Falling", ref flashlightKeepFall);
                DrawToggle(new Rect(12f, 71f + slide, width - 24f, 20f), "Keep On While Sliding", ref flashlightKeepSlide);
            });
        }

        // One gear button for the whole menu - Rapid Fire, FOV and every new
        // settings gear share the same visuals and motion: a soft disc on
        // hover, a quarter-turn twitch under the mouse and an eased half turn
        // while its drawer is open (never an endless spin).
        // Returns true when the gear was clicked.
        private bool DrawGearButton(Rect rect, ref float hoverT, float openT)
        {
            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);
            bool clicked = false;

            if (e != null && e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                clicked = true;
            }

            if (e == null || e.type != EventType.Repaint)
                return clicked;

            hoverT = Approach(hoverT, hover ? 1f : 0f, 14f, Mathf.Min(Time.unscaledDeltaTime, 0.05f));

            Color previous = GUI.color;

            float glow = Mathf.Max(hoverT * 0.10f, openT * 0.08f);
            if (glow > 0.003f && surfaceFillControl != null)
            {
                GUI.color = new Color(1f, 1f, 1f, glow);
                DrawRoundedSurface(rect, surfaceFillControl);
            }

            float turn = openT * 180f + hoverT * 25f;
            const float size = 14f;
            Color tint = Color.Lerp(
                UIThemeStyleRender.TextMuted,
                UIThemeStyleRender.TextHeader,
                Mathf.Max(hoverT, openT));
            GUI.color = tint;
            GUI.DrawTexture(
                new Rect(
                    rect.center.x - size * 0.5f,
                    rect.center.y - size * 0.5f,
                    size,
                    size),
                IslandGearTexture(turn),
                ScaleMode.StretchToFill,
                true);

            GUI.color = previous;
            return clicked;
        }

        // Gear at the end of the "Field of View (FOV)" row: opens and closes
        // the FOV drawer. Drawn with the unified gear button like every other
        // gear in the menu.
        private void DrawFovGear(Rect rect)
        {
            if (DrawGearButton(rect, ref fovGearHover, Anim.Smooth01(fovDrawerT)))
            {
                fovDrawerOpen = !fovDrawerOpen;
                featureStatus = fovDrawerOpen ? "FOV settings opened." : "FOV settings closed.";
            }
        }

        // ============================================================
        // ECONOMY
        // ============================================================

        private bool TryParseTaxTokenAmount(string input, out int amount)
        {
            amount = 0;

            if (string.IsNullOrWhiteSpace(input))
                return false;

            long parsed;
            if (!long.TryParse(input.Trim(), out parsed))
                return false;

            if (parsed <= 0)
                return false;

            amount = (int)Math.Min(parsed, 1000L);
            return amount > 0;
        }

        private void GiveTaxTokens(int rarityIndex)
        {
            // MetaManager.CosmeticTokenAdd modifies only the local player's
            // own profile save and never sends network RPCs, so it works for
            // both host and non-host clients (same as Cosmetics unlock).
            MetaManager meta = MetaManager.instance;
            if (!IsMetaManagerReadyForTokenGrant(meta))
            {
                featureStatus = "MetaManager/token UI is not ready yet.";
                return;
            }

            if (CosmeticTokenUI.instance == null)
            {
                featureStatus = "CosmeticTokenUI is not ready yet.";
                return;
            }

            int amount;
            if (!TryParseTaxTokenAmount(taxTokenAmountInput, out amount))
            {
                featureStatus = "Invalid Tax Tokens amount.";
                return;
            }

            rarityIndex = Mathf.Clamp(rarityIndex, 0, 3);
            SemiFunc.Rarity rarity = (SemiFunc.Rarity)rarityIndex;

            try
            {
                for (int i = 0; i < amount; i++)
                    meta.CosmeticTokenAdd(rarity);

                featureStatus = "Tax Tokens granted to self: " +
                    taxTokenLabels[rarityIndex] + " x" + amount + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Tax Token grant failed: " +
                    (ex.InnerException ?? ex).Message;
            }
        }

        private bool IsMetaManagerReadyForTokenGrant(MetaManager meta)
        {
            if (meta == null || CosmeticTokenUI.instance == null)
                return false;

            // saveReady is internal in the game's assembly, so inspect it defensively
            // instead of referencing it directly (keeps this mod assembly compilable).
            try
            {
                FieldInfo field = typeof(MetaManager).GetField(
                    "saveReady",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (field == null || field.FieldType != typeof(bool))
                    return true; // Fall back for game versions where the field changed.

                return (bool)field.GetValue(meta);
            }
            catch
            {
                return true;
            }
        }

        private void EnsureEconomyStyles()
        {
            if (economyHeroStyle == null)
            {
                economyHeroStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 20,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                economyHeroStyle.normal.textColor = Color.white;
                economyHeroStyle.hover.textColor = Color.white;
                economyHeroStyle.active.textColor = Color.white;
                economyHeroStyle.focused.textColor = Color.white;
            }

            if (economyRightValueStyle == null)
            {
                economyRightValueStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleRight,
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                economyRightValueStyle.normal.textColor = Color.white;
                economyRightValueStyle.hover.textColor = Color.white;
                economyRightValueStyle.active.textColor = Color.white;
                economyRightValueStyle.focused.textColor = Color.white;
            }

            if (economyCaptionStyle == null)
            {
                economyCaptionStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 9,
                    fontStyle = FontStyle.Normal,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                economyCaptionStyle.normal.textColor = Color.white;
                economyCaptionStyle.hover.textColor = Color.white;
                economyCaptionStyle.active.textColor = Color.white;
                economyCaptionStyle.focused.textColor = Color.white;
            }

            if (economySegmentStyle == null)
            {
                economySegmentStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(4, 4, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                economySegmentStyle.normal.textColor = Color.white;
                economySegmentStyle.hover.textColor = Color.white;
                economySegmentStyle.active.textColor = Color.white;
                economySegmentStyle.focused.textColor = Color.white;
            }

            if (modernFieldStyle != null &&
                (economyCenteredFieldStyle == null ||
                 economyCenteredFieldStyle.normal.background != fieldBackground))
            {
                economyCenteredFieldStyle = new GUIStyle(modernFieldStyle)
                {
                    alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(4, 4, 2, 2)
                };
            }
        }

        private string DrawCenteredTextField(Rect rect, string value)
        {
            GUIStyle style = economyCenteredFieldStyle ?? modernFieldStyle;
            if (style == null)
                return GUI.TextField(rect, value);

            Rect expanded = new Rect(rect.x, rect.y + 1f, rect.width, rect.height - 2f);
            return GUI.TextField(expanded, value, style);
        }

        private void ApplyEconomyMoneyAction()
        {
            string value = economyMoneyInput ?? string.Empty;

            switch (economyMoneyMode)
            {
                case EconomyMoneyModeRemove:
                    removeMoneyInput = value;
                    RemoveMoneyFromRoundEndLogic();
                    break;

                case EconomyMoneyModeSet:
                    setMoneyInput = value;
                    SetMoneyExact();
                    break;

                default:
                    addMoneyInput = value;
                    AddMoneyFromRoundEndLogic();
                    break;
            }

            lootRefreshAt = 0f;
        }

        private void StepTaxTokenAmount(int delta)
        {
            int current;
            if (!TryParseTaxTokenAmount(taxTokenAmountInput, out current))
                current = 1;

            int next = Mathf.Clamp(current + delta, 1, 1000);
            taxTokenAmountInput = next.ToString();
        }

        // Liquid-glass segmented selector (Add / Remove / Set).
        private void DrawEconomyModeSegment(Rect rect, string[] labels, ref int selectedIndex)
        {
            Event e = Event.current;
            const float pad = 2f;
            const float gap = 3f;
            float segW = (rect.width - pad * 2f - gap * (labels.Length - 1)) / labels.Length;
            float segH = rect.height - pad * 2f;

            if (IsRepaintEvent())
            {
                Color previous = GUI.color;
                float uiAlpha = previous.a;
                if (statusBackground != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.78f * uiAlpha);
                    DrawRoundedSurface(rect, statusBackground);
                }

                if (surfaceRingControl != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.06f * uiAlpha);
                    DrawRoundedSurface(rect, surfaceRingControl);
                }
                GUI.color = previous;
            }

            Color accent = UIThemeStyleRender.Accent;

            for (int i = 0; i < labels.Length; i++)
            {
                Rect segRect = new Rect(
                    rect.x + pad + i * (segW + gap),
                    rect.y + pad,
                    segW,
                    segH
                );

                bool hover = e != null && segRect.Contains(e.mousePosition);
                if (e != null && e.type == EventType.MouseDown && e.button == 0 && hover)
                {
                    e.Use();
                    selectedIndex = i;
                    Anim.TriggerPress(segRect, labels[i], Anim.KindButtonPress);
                }

                if (!IsRepaintEvent())
                    continue;

                bool isSelected = selectedIndex == i;
                float hoverT = Anim.HoverProgress(segRect, labels[i], hover, Anim.KindButtonHover);
                float activeT = Anim.ValueProgress(segRect, labels[i], isSelected, Anim.KindToggleValue, 0.14f);
                Color previous = GUI.color;
                float uiAlpha = previous.a;

                if (hoverT > 0.001f && activeT < 0.99f && panelHoverBackground != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, hoverT * 0.36f * (1f - activeT) * uiAlpha);
                    DrawRoundedSurface(segRect, panelHoverBackground);
                }

                if (activeT > 0.001f)
                {
                    if (toggleOnBackground != null)
                    {
                        GUI.color = new Color(1f, 1f, 1f, activeT * uiAlpha);
                        DrawRoundedSurface(segRect, toggleOnBackground);
                    }

                    if (surfaceFillControl != null)
                    {
                        GUI.color = new Color(accent.r, accent.g, accent.b, activeT * 0.10f * uiAlpha);
                        DrawRoundedSurface(segRect, surfaceFillControl);
                    }

                    if (surfaceRingControl != null)
                    {
                        GUI.color = new Color(accent.r, accent.g, accent.b, activeT * 0.34f * uiAlpha);
                        DrawRoundedSurface(segRect, surfaceRingControl);
                    }

                    GUI.color = new Color(1f, 1f, 1f, activeT * 0.11f * uiAlpha);
                    GUI.DrawTexture(
                        new Rect(segRect.x + RadiusControl, segRect.y + 1f,
                            Mathf.Max(0f, segRect.width - RadiusControl * 2f), 1f),
                        Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

                    GUI.color = new Color(accent.r, accent.g, accent.b, activeT * 0.72f * uiAlpha);
                    GUI.DrawTexture(
                        new Rect(segRect.x + RadiusControl, segRect.yMax - 2f,
                            Mathf.Max(0f, segRect.width - RadiusControl * 2f), 2f),
                        Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }

                Color textTint = Color.Lerp(
                    UIThemeStyleRender.TextMuted,
                    UIThemeStyleRender.TextHeader,
                    Mathf.Max(activeT, hoverT * 0.85f)
                );
                GUI.color = new Color(textTint.r, textTint.g, textTint.b, textTint.a * uiAlpha);
                GUI.Label(segRect, Loc.T(labels[i]), economySegmentStyle);
                GUI.color = previous;
            }
        }

        // Compact single-line slider used in the Economy VALUABLES row so the
        // Invulnerable toggle and Price x slider share one crisp horizontal line.
        private void DrawEconomyInlineSlider(
            Rect rect,
            string label,
            ref float value,
            float min,
            float max,
            string format)
        {
            const float labelW = 54f;
            const float valueW = 48f;
            const float innerGap = 6f;

            GUI.Label(
                new Rect(rect.x, rect.y, labelW, rect.height),
                Loc.T(label),
                bodyStyle
            );

            float trackX = rect.x + labelW + innerGap;
            float trackW = Mathf.Max(40f, rect.width - labelW - valueW - innerGap * 2f);

            value = GUI.HorizontalSlider(
                new Rect(trackX, rect.y + 6f, trackW, 12f),
                value,
                min,
                max,
                modernSliderStyle,
                modernSliderThumbStyle
            );

            if (IsRepaintEvent())
            {
                DrawSliderValueChip(
                    new Rect(rect.xMax - valueW, rect.y + 1f, valueW, 20f),
                    value.ToString(format)
                );
            }
        }

        // Quiet live balance readout pill tucked into the top-right header of BALANCE.
        private void DrawEconomyBalancePill(Rect card)
        {
            if (!IsRepaintEvent() || !runCurrencyAvailable)
                return;

            string text = "$" + runCurrencyValue.ToString(Loc.T("N0"));
            GUIStyle style = sliderValueStyle ?? featureStatusStyle;
            economyTempContent.text = text;
            float textW = style != null ? style.CalcSize(economyTempContent).x : 48f;
            float pillW = Mathf.Clamp(textW + 16f, 54f, 118f);
            Rect pill = new Rect(card.xMax - 12f - pillW, card.y + 6f, pillW, 19f);

            Color previous = GUI.color;
            float uiAlpha = previous.a;
            Color accent = UIThemeStyleRender.Accent;
            Color header = UIThemeStyleRender.TextHeader;

            if (statusBackground != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.86f * uiAlpha);
                DrawRoundedSurface(pill, statusBackground);
            }

            if (surfaceRingControl != null)
            {
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.22f * uiAlpha);
                DrawRoundedSurface(pill, surfaceRingControl);
            }

            GUI.color = new Color(header.r, header.g, header.b, header.a * uiAlpha);
            GUI.Label(pill, text, style);
            GUI.color = previous;
        }

        // Command Deck layout: Hero telemetry + unified balance deck on top,
        // full-width Valuables strip in the middle, Shop & Tax Tokens side by side below.
        private const float EconomyGap = 9f;
        private const float EconomyHeroHeight = 124f;
        private const float EconomyValBaseHeight = 104f;
        private const float EconomyBottomBaseHeight = 130f;

        private void DrawEconomyTab(Rect area)
        {
            EnsureEconomyStyles();

            DrawPageHeader(
                area,
                "Economy",
                "Valuables and money."
            );

            // Gear drawer expansions (Price x, Fast Token Spend), eased.
            float priceT = Anim.Smooth01(priceDrawerT);
            float tokenT = Anim.Smooth01(tokenDrawerT);
            float priceExtra = OverviewPriceDrawerHeight * priceT;
            float tokenExtra = OverviewTokenDrawerHeight * tokenT;

            // ---- TOP HERO ROW: LOOT VALUE (left) + BALANCE (right) ----
            float heroY = area.y + 49f;
            float heroLeftW = Mathf.Floor((area.width - EconomyGap) * 0.43f);
            float heroRightW = area.width - heroLeftW - EconomyGap;

            Rect lootCard = new Rect(area.x, heroY, heroLeftW, EconomyHeroHeight);
            DrawLootCard(lootCard);

            Rect balanceCard = new Rect(
                lootCard.xMax + EconomyGap,
                heroY,
                heroRightW,
                EconomyHeroHeight
            );
            DrawCard(balanceCard, "BALANCE");
            DrawEconomyBalancePill(balanceCard);

            float balInnerX = balanceCard.x + 12f;
            float balInnerW = balanceCard.width - 24f;

            // Mode selector: Add / Remove / Set.
            DrawEconomyModeSegment(
                new Rect(balInnerX, balanceCard.y + 36f, balInnerW, 26f),
                economyMoneyModeLabels,
                ref economyMoneyMode
            );

            // Amount input + single Apply button (no preset chips).
            float applySlotW = HostSlotWidth(108f);
            float inputW = Mathf.Max(80f, balInnerW - applySlotW - 8f);

            economyMoneyInput = DrawModernTextField(
                new Rect(balInnerX, balanceCard.y + 70f, inputW, 28f),
                economyMoneyInput
            );

            Rect applyMoneyBtn = HostSlot(new Rect(
                balInnerX + inputW + 8f,
                balanceCard.y + 70f,
                applySlotW,
                28f
            ));
            if (DrawActionButton(applyMoneyBtn, "Apply", UIThemeStyleRender.Accent))
                ApplyEconomyMoneyAction();
            DrawHostBadge(applyMoneyBtn);

            DrawRestrictionNote(
                new Rect(balInnerX, balanceCard.y + 104f, balInnerW, 14f),
                "Run currency changes: host / solo only."
            );

            // ---- MIDDLE ROW: VALUABLES ----
            float valY = heroY + EconomyHeroHeight + EconomyGap;
            Rect valCard = new Rect(
                area.x,
                valY,
                area.width,
                EconomyValBaseHeight + priceExtra
            );
            DrawCard(valCard, "VALUABLES");

            float valInnerX = valCard.x + 12f;
            float valInnerW = valCard.width - 24f;
            float row1Y = valCard.y + 36f;

            float invulnW = Mathf.Clamp(Mathf.Floor(valInnerW * 0.34f), 170f, 240f);
            Rect invulnRow = HostSlot(new Rect(valInnerX, row1Y, invulnW, 22f));
            DrawToggle(
                invulnRow,
                "Invulnerable",
                ref valuableNoDamage
            );
            DrawHostBadge(invulnRow);

            float priceX = valInnerX + invulnW + 12f;
            float priceTotalW = valInnerW - invulnW - 12f;
            float prevMult = valuablePriceMultiplier;

            Rect priceRow = HostSlot(new Rect(priceX, row1Y, priceTotalW, 22f));
            DrawEconomyInlineSlider(
                new Rect(priceRow.x, priceRow.y, priceRow.width - 26f, 22f),
                "Price x",
                ref valuablePriceMultiplier,
                0.1f,
                10f,
                "0.0x"
            );

            if (Mathf.Abs(valuablePriceMultiplier - prevMult) > 0.001f)
                ApplyValuablePriceMultiplier();

            if (DrawGearButton(
                    new Rect(priceRow.xMax - 20f, priceRow.y + 1f, 20f, 20f),
                    ref priceGearHover, priceT))
            {
                priceDrawerOpen = !priceDrawerOpen;
                featureStatus = priceDrawerOpen
                    ? "Price x settings opened."
                    : "Price x settings closed.";
            }
            DrawHostBadge(priceRow);

            if (priceT > 0.004f)
                DrawPriceDrawer(valCard, row1Y + 24f, priceT);

            // Balanced 3-button triad: Set to 0 | Reset x1 | Set to Max.
            const float triGap = 8f;
            float triW = (valInnerW - triGap * 2f) / 3f;
            float triY = valCard.y + 66f + priceExtra;

            Rect setPricesZeroBtn = HostSlot(new Rect(valInnerX, triY, triW, 26f));
            if (DrawActionButton(setPricesZeroBtn, "Set Prices to 0", UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                SetAllValuablesPrice(false);
            }
            DrawHostBadge(setPricesZeroBtn);

            Rect resetMultBtn = HostSlot(new Rect(valInnerX + triW + triGap, triY, triW, 26f));
            if (DrawActionButton(resetMultBtn, "Reset x1", UIThemeStyleRender.TextMuted))
            {
                valuablePriceMultiplier = 1f;
                ApplyValuablePriceMultiplier();
            }
            DrawHostBadge(resetMultBtn);

            Rect setPricesMaxBtn = HostSlot(new Rect(valInnerX + (triW + triGap) * 2f, triY, triW, 26f));
            if (DrawActionButton(setPricesMaxBtn, "Set Prices to Max", UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                SetAllValuablesPrice(true);
            }
            DrawHostBadge(setPricesMaxBtn);

            // ---- BOTTOM ROW: SHOP (left) + TAX TOKENS (right) ----
            float bottomY = valY + valCard.height + EconomyGap;
            float bottomLeftW = Mathf.Floor((area.width - EconomyGap) * 0.50f);
            float bottomRightW = area.width - bottomLeftW - EconomyGap;

            Rect shopCard = new Rect(
                area.x,
                bottomY,
                bottomLeftW,
                EconomyBottomBaseHeight + tokenExtra
            );
            DrawCard(shopCard, "SHOP");

            float shopInnerX = shopCard.x + 12f;
            float shopInnerW = shopCard.width - 24f;

            Rect freeShopRow = HostSlot(new Rect(shopInnerX, shopCard.y + 36f, shopInnerW, 24f));
            DrawToggle(freeShopRow, "Free Shop", ref freeShop);
            DrawHostBadge(freeShopRow);

            Rect buyWithoutFundsRow = HostSlot(new Rect(shopInnerX, shopCard.y + 65f, shopInnerW, 24f));
            DrawToggle(buyWithoutFundsRow, "Buy Without Funds", ref shopBuyWithoutFunds);
            DrawHostBadge(buyWithoutFundsRow);

            Rect fastTokenRow = HostSlot(new Rect(shopInnerX, shopCard.y + 94f, shopInnerW, 24f));
            DrawToggle(
                new Rect(fastTokenRow.x, fastTokenRow.y, fastTokenRow.width - 26f, 24f),
                "Fast Token Spend",
                ref fastTokenSpend
            );
            DrawHostBadge(fastTokenRow);

            if (DrawGearButton(
                    new Rect(fastTokenRow.xMax - 20f, fastTokenRow.y + 2f, 20f, 20f),
                    ref tokenGearHover, tokenT))
            {
                tokenDrawerOpen = !tokenDrawerOpen;
                featureStatus = tokenDrawerOpen
                    ? "Token spending settings opened."
                    : "Token spending settings closed.";
            }

            if (tokenT > 0.004f)
                DrawTokenDrawer(shopCard, fastTokenRow.y + 26f, tokenT);

            // TAX TOKENS: local profile only, header stepper + 2x2 rarity deck.
            Rect tokenCard = new Rect(
                shopCard.xMax + EconomyGap,
                bottomY,
                bottomRightW,
                EconomyBottomBaseHeight
            );
            DrawCard(tokenCard, "TAX TOKENS");

            // Compact [-][qty][+] stepper in the top-right header.
            const float stepBtnW = 22f;
            const float stepFieldW = 44f;
            const float stepGap = 3f;
            float stepTotalW = stepBtnW * 2f + stepFieldW + stepGap * 2f;
            float stepX = tokenCard.xMax - 12f - stepTotalW;
            float stepY = tokenCard.y + 6f;

            if (DrawStepButton(new Rect(stepX, stepY, stepBtnW, 22f), false, UIThemeStyleRender.Accent))
                StepTaxTokenAmount(-1);

            taxTokenAmountInput = DrawCenteredTextField(
                new Rect(stepX + stepBtnW + stepGap, stepY, stepFieldW, 22f),
                taxTokenAmountInput
            );

            if (DrawStepButton(new Rect(stepX + stepBtnW + stepFieldW + stepGap * 2f, stepY, stepBtnW, 22f), true, UIThemeStyleRender.Accent))
                StepTaxTokenAmount(1);

            // 2x2 rarity action grid.
            const float gridColGap = 8f;
            const float gridRowGap = 6f;
            float tokInnerX = tokenCard.x + 12f;
            float tokInnerW = tokenCard.width - 24f;
            float tokBtnW = (tokInnerW - gridColGap) * 0.5f;
            float tokGridY = tokenCard.y + 36f;

            for (int i = 0; i < taxTokenLabels.Length; i++)
            {
                int col = i & 1;
                int row = i >> 1;
                Rect tokenBtn = new Rect(
                    tokInnerX + col * (tokBtnW + gridColGap),
                    tokGridY + row * (28f + gridRowGap),
                    tokBtnW,
                    28f
                );
                if (DrawActionButton(tokenBtn, taxTokenLabels[i], UIThemeStyleRender.Accent))
                    GiveTaxTokens(i);
            }

            DrawRestrictionNote(
                new Rect(tokInnerX, tokenCard.y + 106f, tokInnerW, 14f),
                "Grants to self · local profile only."
            );

            float statusY = bottomY - area.y + EconomyBottomBaseHeight + tokenExtra + EconomyGap;
            DrawStatus(area, statusY);
        }

        // Price x gear drawer: scope of the multiplier and the minimum item
        // value that is left untouched. Changing either re-applies at once.
        private void DrawPriceDrawer(Rect card, float top, float t)
        {
            bool cartBefore = priceOnlyCart;
            float minBefore = priceMinValue;

            DrawGearDrawerHost(card, top, t, OverviewPriceDrawerHeight, true, (slide, width) =>
            {
                DrawToggle(new Rect(12f, 6f + slide, width - 24f, 20f), "Only Items In Cart", ref priceOnlyCart);
                DrawSlider(new Rect(12f, 32f + slide, width - 24f, 22f), 0f, "Skip Below $", ref priceMinValue, 0f, 500f, "0");
            });

            if (cartBefore != priceOnlyCart || !Mathf.Approximately(minBefore, priceMinValue))
                ApplyValuablePriceMultiplier();
        }

        // Fast Token Spend gear drawer: spends every Tax Token in three small
        // steps over 1.7 seconds so the game never freezes.
        private void DrawTokenDrawer(Rect card, float top, float t)
        {
            DrawGearDrawerHost(card, top, t, OverviewTokenDrawerHeight, true, (slide, width) =>
            {
                Rect spendBtn = new Rect(12f, 7f + slide, width - 24f, 24f);
                string spendLabel = tokenSpendAllActive
                    ? "Spending " + tokenSpendAllDone + " / " + tokenSpendAllTotal + " ..."
                    : "Spend All Tokens Now";
                if (DrawActionButton(spendBtn, spendLabel, UIThemeStyleRender.Accent, !tokenSpendAllActive))
                    StartSpendAllTokens();

                GUI.Label(
                    new Rect(12f, 34f + slide, width - 24f, 16f),
                    Loc.T("3 steps / 1.7s — prevents freezes."),
                    featureStatusStyle ?? bodyStyle);
            });
        }

        // The Self page grows with the Rapid Fire drawer and the taller
        // STATS card (Anti-Knockback moved here from Movement).
        private float GetSelfContentHeight()
        {
            return 606f + RapidFireDrawerHeight * Anim.Smooth01(rapidFireDrawerT);
        }

        // Keep this sequence identical to DrawEconomyTab(): page header (49) +
        // Hero row (124) + Valuables (104) + Bottom row (130) + gaps (27) +
        // status bar (28) + margin (6) = 468, plus the two expanding drawers.
        private float GetEconomyContentHeight()
        {
            return 468f +
                   OverviewPriceDrawerHeight * Anim.Smooth01(priceDrawerT) +
                   OverviewTokenDrawerHeight * Anim.Smooth01(tokenDrawerT);
        }

        // ============================================================
        // SUB-TAB STATE
        // ============================================================

        private const int LevelSubTabRun = 0;
        private const int LevelSubTabLevel = 1;
        private const int LevelSubTabTools = 2;

        private static readonly string[] LevelSubTabLabels = { "Run", "Level", "Tools" };

        private int levelSubTab = LevelSubTabRun;

        // Shared metrics so the header, content and GetContentHeight stay in sync.
        private const float LevelPageHeaderHeight = 49f;   // title + subtitle + divider
        private const float LevelSubTabStripHeight = 30f;
        private const float LevelSubTabStripGap = 12f;
        private const float LevelCardGap = 12f;
        private const float LevelStatusHeight = 28f;

        // ============================================================
        // LEVEL — horizontal level scrolling
        // ============================================================
        private void DrawLevelTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Level",
                "Run progression, level selection, generation and world tools."
            );

            if (levelEntries.Count == 0)
                RefreshLevelCatalog();

            float y = area.y + LevelPageHeaderHeight;

            DrawLevelSubTabs(new Rect(area.x, y, area.width, LevelSubTabStripHeight));
            y += LevelSubTabStripHeight + LevelSubTabStripGap;

            switch (levelSubTab)
            {
                case LevelSubTabLevel:
                    DrawLevelSubTab_Level(area, ref y);
                    break;

                case LevelSubTabTools:
                    DrawLevelSubTab_Tools(area, ref y);
                    break;

                default:
                    DrawLevelSubTab_Run(area, ref y);
                    break;
            }

            DrawStatus(area, y - area.y);
        }

        // Height of the visible sub-tab only, so a sub-tab that fits never scrolls.
        private float GetLevelTabContentHeight()
        {
            float top = LevelPageHeaderHeight + LevelSubTabStripHeight + LevelSubTabStripGap;

            switch (levelSubTab)
            {
                case LevelSubTabLevel:
                    // LEVEL SELECTOR + LEVEL GENERATION + status
                    return top + 206f + LevelCardGap + LevelGenCardHeight + LevelCardGap + LevelStatusHeight;

                case LevelSubTabTools:
                    // MAP EXPLORATION + ITEM TOOLS + status
                    return top + 76f + LevelCardGap + 86f + LevelCardGap + LevelStatusHeight;

                default:
                    // PROGRESS + MOON MANAGEMENT + RUN RULES + status
                    return top + 130f + LevelCardGap + 114f + LevelCardGap +
                           LevelRunCardHeight + LevelCardGap + LevelStatusHeight;
            }
        }

        // ============================================================
        // SUB-TAB STRIP
        // ============================================================

        private void DrawLevelSubTabs(Rect strip)
        {
            int selected = DrawSubTabStrip(strip, LevelSubTabLabels, levelSubTab);
            if (selected == levelSubTab)
                return;

            levelSubTab = selected;
            // Reset transient scroll only when it belongs to the previous
            // sub-tab; the horizontal level scroll is shared and stays.
            contentScroll = Vector2.zero;
        }

        // Shared by Level and Settings. Returns the selected index.
        private int DrawSubTabStrip(Rect strip, string[] labels, int selectedIndex)
        {
            const float gap = 6f;
            const float buttonHeight = 26f;

            // The strip is drawn on a subtle plate so it reads as a header, not as
            // another card. Rounded surface is reused from the shared theme.
            if (statusBackground != null)
            {
                Color prev = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.55f);
                DrawRoundedSurface(strip, statusBackground);
                GUI.color = prev;
            }

            float buttonY = strip.y + (strip.height - buttonHeight) * 0.5f;
            float buttonWidth = (strip.width - gap * (labels.Length - 1)) / labels.Length;
            int result = selectedIndex;

            for (int i = 0; i < labels.Length; i++)
            {
                Rect buttonRect = new Rect(
                    strip.x + i * (buttonWidth + gap),
                    buttonY,
                    buttonWidth,
                    buttonHeight
                );

                bool selected = selectedIndex == i;

                if (DrawLevelSubTabButton(buttonRect, labels[i], selected))
                    result = i;

                if (selected)
                    DrawAccentUnderline(new Rect(buttonRect.x, buttonRect.yMax - 1f, buttonRect.width, 2f));
            }

            return result;
        }

        private bool DrawLevelSubTabButton(Rect rect, string label, bool selected)
        {
            Color tint = selected
                ? UIThemeStyleRender.Accent
                : UIThemeStyleRender.TextMuted;

            bool clicked = DrawActionButton(rect, label, tint);

            if (selected && buttonStyle != null)
            {
                // Redraw the label in a brighter tone so the active tab stands out
                // even on themes where Accent is close to TextHeader.
                Color prev = GUI.color;
                GUI.color = UIThemeStyleRender.TextHeader;
                GUI.Label(rect, Loc.T(label), buttonStyle);
                GUI.color = prev;
            }

            return clicked;
        }

        private void DrawAccentUnderline(Rect rect)
        {
            Color accent = UIThemeStyleRender.Accent;
            Color prev = GUI.color;
            GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            GUI.color = prev;
        }

        // ============================================================
        // SUB-TAB: RUN
        // ============================================================

        private void DrawLevelSubTab_Run(Rect area, ref float y)
        {
            RunManager run = RunManager.instance;

            // ---- PROGRESS ----
            const float progressHeight = 130f;
            Rect progressCard = new Rect(area.x, y, area.width, progressHeight);
            DrawCard(progressCard, "PROGRESS");

            int currentCompleted = run != null
                ? run.levelsCompleted
                : requestedCompletedLevels;

            if (!completedLevelsInitialized && run != null)
            {
                requestedCompletedLevels = Mathf.Clamp(currentCompleted, 0, MaxCompletedLevels);
                completedLevelsInitialized = true;
            }

            DrawLevelsCompletedControl(
                new Rect(progressCard.x + 12f, progressCard.y + 35f, progressCard.width - 24f, 26f)
            );

            const float progressButtonGap = 8f;
            float maxButtonWidth = HostSlotWidth(118f);
            float progressButtonX = progressCard.x + 12f;
            float progressButtonY = progressCard.y + 66f;
            float progressButtonWidth = progressCard.width - 24f - maxButtonWidth - progressButtonGap;

            Rect applyCompletedBtn = HostSlot(new Rect(progressButtonX, progressButtonY, progressButtonWidth, 25f));
            if (DrawActionButton(
                applyCompletedBtn,
                "Apply completed level count",
                UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                ApplyCompletedLevels();
            }
            DrawHostBadge(applyCompletedBtn);

            Rect setMaxLevelsBtn = HostSlot(new Rect(progressButtonX + progressButtonWidth + progressButtonGap, progressButtonY, maxButtonWidth, 25f));
            if (DrawActionButton(
                setMaxLevelsBtn,
                "Set MAX (9999)",
                UIThemeStyleRender.Accent))
            {
                requestedCompletedLevels = int.MaxValue;
                completedLevelsInitialized = true;
                RefreshHostState(true);
                ApplyCompletedLevels();
            }
            DrawHostBadge(setMaxLevelsBtn);

            Rect nextLevelBtn = HostSlot(new Rect(progressCard.x + 12f, progressCard.y + 94f, progressCard.width - 24f, 25f));
            if (DrawActionButton(
                nextLevelBtn,
                "Go to Next Level",
                UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                NextLevel();
            }
            DrawHostBadge(nextLevelBtn);

            DrawRestrictionNote(
                new Rect(progressCard.x + 12f, progressCard.y + 119f, progressCard.width - 24f, 10f),
                "No fixed final level; practical cap: 9,999. Host / solo only."
            );

            y += progressHeight + LevelCardGap;

            // ---- MOON MANAGEMENT ----
            const float moonHeight = 114f;
            Rect moonCard = new Rect(area.x, y, area.width, moonHeight);
            DrawCard(moonCard, "MOON MANAGEMENT");

            int maxMoonLevel = run != null && run.moons != null && run.moons.Count > 0
                ? run.moons.Count
                : 10;
            int actualMoonLevel = run != null
                ? Mathf.Clamp(run.CalculateMoonLevel(run.levelsCompleted), 0, maxMoonLevel)
                : requestedMoonLevel;

            if (!moonLevelInitialized && run != null)
            {
                requestedMoonLevel = actualMoonLevel;
                moonLevelInitialized = true;
            }

            DrawSliderInt(
                new Rect(moonCard.x + 12f, moonCard.y + 31f, moonCard.width - 24f, 25f),
                0f,
                "Moon Level",
                ref requestedMoonLevel,
                0,
                maxMoonLevel
            );

            const float moonButtonGap = 8f;
            float moonButtonWidth = (moonCard.width - 24f - moonButtonGap) * 0.5f;
            float moonButtonY = moonCard.y + 61f;

            Rect applyMoonBtn = HostSlot(new Rect(moonCard.x + 12f, moonButtonY, moonButtonWidth, 24f));
            if (DrawActionButton(
                applyMoonBtn,
                "Apply Moon Level",
                UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                ApplyMoonLevel();
            }
            DrawHostBadge(applyMoonBtn);

            Rect setMaxMoonBtn = HostSlot(new Rect(moonCard.x + 12f + moonButtonWidth + moonButtonGap, moonButtonY, moonButtonWidth, 24f));
            if (DrawActionButton(
                setMaxMoonBtn,
                "Set MAX MOON",
                UIThemeStyleRender.Accent))
            {
                requestedMoonLevel = maxMoonLevel;
                moonLevelInitialized = true;
                RefreshHostState(true);
                ApplyMoonLevel();
            }
            DrawHostBadge(setMaxMoonBtn);

            string currentMoonName = actualMoonLevel > 0 && run != null
                ? run.MoonGetName(actualMoonLevel)
                : "No moon tier";
            GUI.Label(
                new Rect(moonCard.x + 12f, moonCard.y + 88f, moonCard.width - 24f, 14f),
                Loc.T("Current moon tier: ") + actualMoonLevel + Loc.T(" — ") + currentMoonName,
                featureStatusStyle
            );

            DrawRestrictionNote(
                new Rect(moonCard.x + 12f, moonCard.y + 102f, moonCard.width - 24f, 10f),
                "Each tier corresponds to a 5-level progression milestone. Host / solo only."
            );

            y += moonHeight + LevelCardGap;

            // ---- RUN RULES ----
            DrawLevelRunCard(new Rect(area.x, y, area.width, LevelRunCardHeight));
            y += LevelRunCardHeight + LevelCardGap;
        }

        // ============================================================
        // SUB-TAB: LEVEL
        // ============================================================
        // Slider + editable number. Click the number to type a value, Enter / focus loss
        // applies it, Escape cancels. Keeps the slider and the editor in sync.
        private void DrawLevelsCompletedControl(Rect area)
        {
            const float labelW = 112f;
            const float valueW = 64f;
            const float gap = 6f;

            GUI.Label(
                new Rect(area.x, area.y, labelW, 22f),
                Loc.T("Levels Completed"),
                bodyStyle
            );

            float sliderX = area.x + labelW + gap;
            float sliderW = Mathf.Max(40f, area.width - labelW - valueW - gap * 2f);
            float sliderY = area.y + 6f;

            // Slider is disabled while editing so it cannot steal the value or the focus.
            float sliderValue = GUI.HorizontalSlider(
                new Rect(sliderX, sliderY, sliderW, 12f),
                requestedCompletedLevels,
                0f,
                MaxCompletedLevels,
                modernSliderStyle,
                modernSliderThumbStyle
            );

            if (!completedLevelsEditing)
            {
                int rounded = Mathf.RoundToInt(sliderValue);
                if (rounded != requestedCompletedLevels)
                    requestedCompletedLevels = rounded;
            }

            Rect valueRect = new Rect(area.xMax - valueW, area.y, valueW, 22f);

            if (!completedLevelsEditing)
            {
                if (DrawActionButton(
                    valueRect,
                    requestedCompletedLevels.ToString(),
                    UIThemeStyleRender.Accent))
                {
                    completedLevelsEditing = true;
                    completedLevelsEditText = requestedCompletedLevels.ToString();

                    // Register the control name *before* asking for focus; otherwise
                    // FocusControl targets a name that does not exist yet and the field
                    // never receives keyboard input.
                    GUI.SetNextControlName(CompletedLevelsFieldName);
                    GUI.FocusControl(CompletedLevelsFieldName);
                }
            }
            else
            {
                Event e = Event.current;

                GUI.SetNextControlName(CompletedLevelsFieldName);
                completedLevelsEditText = GUI.TextField(
                    valueRect,
                    completedLevelsEditText,
                    9
                );

                // Keep only digits so the field cannot receive garbage.
                string digits = "";
                for (int i = 0; i < completedLevelsEditText.Length; i++)
                {
                    char c = completedLevelsEditText[i];
                    if (c >= '0' && c <= '9')
                        digits += c;
                }
                if (digits != completedLevelsEditText)
                    completedLevelsEditText = digits;

                bool commit =
                    e != null &&
                    e.type == EventType.KeyDown &&
                    (e.keyCode == KeyCode.Return ||
                     e.keyCode == KeyCode.KeypadEnter);

                bool cancel =
                    e != null &&
                    e.type == EventType.KeyDown &&
                    e.keyCode == KeyCode.Escape;

                // Commit when focus leaves the field (the game's own focus tracking),
                // not on every mouse-down outside it.
                if (!commit && !cancel &&
                    GUI.GetNameOfFocusedControl() != CompletedLevelsFieldName)
                {
                    // Focus was moved away (clicked elsewhere) -> commit.
                    commit = true;
                }

                if (cancel)
                {
                    completedLevelsEditing = false;
                    completedLevelsEditText = "";
                    GUI.FocusControl(null);
                    if (e != null)
                        e.Use();
                }
                else if (commit)
                {
                    int parsed;
                    if (int.TryParse(completedLevelsEditText, out parsed))
                    {
                        // Text field is intentionally not capped by MaxCompletedLevels;
                        // only the slider uses that cap.
                        requestedCompletedLevels = Mathf.Max(0, parsed);
                        completedLevelsInitialized = true;
                    }

                    completedLevelsEditing = false;
                    completedLevelsEditText = "";
                    GUI.FocusControl(null);
                    if (e != null)
                        e.Use();
                }
            }
        }


        private void DrawLevelSubTab_Level(Rect area, ref float y)
        {
            // ---- LEVEL SELECTOR ----
            const float selectorHeight = 206f;
            Rect selectorCard = new Rect(area.x, y, area.width, selectorHeight);
            DrawCard(selectorCard, "LEVEL SELECTOR");

            GUI.Label(
                new Rect(selectorCard.x + 12f, selectorCard.y + 30f, selectorCard.width - 24f, 16f),
                Loc.T("Levels (horizontal scroll; click to select):"),
                featureStatusStyle
            );

            DrawHorizontalLevelSelector(
                new Rect(selectorCard.x + 12f, selectorCard.y + 50f, selectorCard.width - 24f, 34f)
            );

            string selectedName =
                (selectedMapIndex >= 0 && selectedMapIndex < levelLabels.Count)
                    ? levelLabels[selectedMapIndex]
                    : "(none)";

            GUI.Label(
                new Rect(selectorCard.x + 12f, selectorCard.y + 90f, selectorCard.width - 24f, 20f),
                Loc.T("Selected: ") + selectedName,
                bodyStyle
            );

            Rect gotoSelectedBtn = HostSlot(new Rect(selectorCard.x + 12f, selectorCard.y + 116f, selectorCard.width - 24f, 25f));
            if (DrawActionButton(
                gotoSelectedBtn,
                "Go to Selected Level",
                UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                JumpToSelectedLevel();
            }
            DrawHostBadge(gotoSelectedBtn);

            Rect mapPoolBtn = HostSlot(new Rect(selectorCard.x + 12f, selectorCard.y + 144f, selectorCard.width - 24f, 24f));
            if (DrawActionButton(
                mapPoolBtn,
                IsSelectedMapBanned() ? "Add Back to Map Pool" : "Remove from Map Pool",
                UIThemeStyleRender.Accent))
            {
                ToggleSelectedMapBan();
            }
            DrawHostBadge(mapPoolBtn);

            Rect mapFilterRow = HostSlot(new Rect(selectorCard.x + 12f, selectorCard.y + 172f, selectorCard.width - 24f, 22f));
            mapFilterEnabled = DrawModernToggleButton(
                mapFilterRow,
                "Enable Map Filter",
                mapFilterEnabled
            );
            DrawHostBadge(mapFilterRow);

            DrawRestrictionNote(
                new Rect(selectorCard.x + 12f, selectorCard.y + 194f, selectorCard.width - 24f, 10f),
                "Level selection / map pool filter: host / solo only."
            );

            y += selectorHeight + LevelCardGap;

            // ---- LEVEL GENERATION ----
            DrawLevelGenerationCard(new Rect(area.x, y, area.width, LevelGenCardHeight));
            y += LevelGenCardHeight + LevelCardGap;
        }

        // ============================================================
        // SUB-TAB: TOOLS
        // ============================================================

        private void DrawLevelSubTab_Tools(Rect area, ref float y)
        {
            // ---- MAP EXPLORATION ----
            const float mapHeight = 76f;
            Rect mapCard = new Rect(area.x, y, area.width, mapHeight);
            DrawCard(mapCard, "MAP EXPLORATION");

            if (DrawActionButton(
                new Rect(mapCard.x + 12f, mapCard.y + 31f, mapCard.width - 24f, 24f),
                "Reveal Entire Map (local only)",
                UIThemeStyleRender.Accent))
            {
                RevealEntireMap();
            }

            DrawRestrictionNote(
                new Rect(mapCard.x + 12f, mapCard.y + 57f, mapCard.width - 24f, 12f),
                "Marks all rooms as explored and fills in the local floor/wall layout."
            );

            y += mapHeight + LevelCardGap;

            // ---- ITEM TOOLS ----
            const float toolsHeight = 86f;
            DrawLevelItemToolsCard(new Rect(area.x, y, area.width, toolsHeight));
            y += toolsHeight + LevelCardGap;
        }

        // ============================================================
        // ITEM TOOLS CARD (unchanged behaviour)
        // ============================================================

        private void DrawLevelItemToolsCard(Rect toolsCard)
        {
            DrawCard(toolsCard, "ITEM TOOLS");

            const float toolGap = 10f;
            float toolW = (toolsCard.width - 24f - toolGap * 2f) / 3f;

            Rect teleportAllItemsBtn = HostSlot(new Rect(toolsCard.x + 12f, toolsCard.y + 35f, toolW, 26f));
            if (DrawActionButton(
                teleportAllItemsBtn,
                "Teleport All Items",
                UIThemeStyleRender.Accent))
            {
                TeleportAllItemsToPlayer();
            }
            DrawHostBadge(teleportAllItemsBtn);

            Rect removeLookedAtBtn = HostSlot(new Rect(toolsCard.x + 12f + toolW + toolGap, toolsCard.y + 35f, toolW, 26f));
            if (DrawActionButton(
                removeLookedAtBtn,
                "Remove Looked At",
                UIThemeStyleRender.Accent))
            {
                RemoveLookedAtObject();
            }
            DrawHostBadge(removeLookedAtBtn);

            Rect removeAllLootBtn = HostSlot(new Rect(toolsCard.x + 12f + (toolW + toolGap) * 2f, toolsCard.y + 35f, toolW, 26f));
            if (DrawActionButton(
                removeAllLootBtn,
                "Remove All Loot",
                UIThemeStyleRender.Accent))
            {
                RemoveAllLoot();
            }
            DrawHostBadge(removeAllLootBtn);

            DrawRestrictionNote(
                new Rect(toolsCard.x + 12f, toolsCard.y + 63f, toolsCard.width - 24f, 12f),
                "Teleport All Items / Remove Looked At / Remove All Loot: host / solo only."
            );
        }

        // ============================================================
        // HORIZONTAL LEVEL SELECTOR (unchanged behaviour)
        // ============================================================

        private void DrawHorizontalLevelSelector(Rect area)
        {
            if (levelLabels.Count == 0)
            {
                GUI.Label(area, Loc.T("No levels found."), bodyStyle);
                return;
            }

            const float minButtonWidth = 150f;
            const float maxButtonWidth = 460f;
            const float buttonHeight = 28f;
            const float buttonGap = 6f;

            levelButtonWidths.Clear();
            float contentWidth = 0f;
            for (int i = 0; i < levelLabels.Count; i++)
            {
                string label = levelLabels[i];
                if (bannedMapIndexes.Contains(i))
                    label = "✕ " + label;

                float width = GetLevelButtonWidth(label, minButtonWidth, maxButtonWidth);
                levelButtonWidths.Add(width);
                contentWidth += width;
                if (i > 0)
                    contentWidth += buttonGap;
            }

            float viewWidth = Mathf.Max(area.width, contentWidth);
            levelHorizontalScroll = GUI.BeginScrollView(
                area,
                levelHorizontalScroll,
                new Rect(0f, 0f, viewWidth, buttonHeight + 4f),
                false,
                false
            );

            float buttonX = 0f;
            for (int i = 0; i < levelLabels.Count; i++)
            {
                bool selected = i == selectedMapIndex;
                bool banned = bannedMapIndexes.Contains(i);
                string label = levelLabels[i];
                if (banned)
                    label = "✕ " + label;

                Color tint = selected
                    ? new Color(0.30f, 0.72f, 1.00f, 1f)
                    : (banned
                        ? new Color(0.55f, 0.28f, 0.30f, 1f)
                        : UIThemeStyleRender.Accent);

                float width = levelButtonWidths[i];
                Rect buttonRect = new Rect(buttonX, 2f, width, buttonHeight);
                if (DrawActionButton(buttonRect, label, tint))
                {
                    selectedMapIndex = i;
                    featureStatus = "Selected level: " + levelLabels[i] + ".";
                }

                buttonX += width + buttonGap;
            }

            GUI.EndScrollView();
        }

        private float GetLevelButtonWidth(string label, float minWidth, float maxWidth)
        {
            if (string.IsNullOrEmpty(label))
                return minWidth;

            float cachedWidth;
            if (levelButtonWidthCache.TryGetValue(label, out cachedWidth))
                return cachedWidth;

            GUIStyle measureStyle = buttonStyle != null ? buttonStyle : GUI.skin.label;
            float measuredWidth = measureStyle.CalcSize(new GUIContent(label)).x + 18f;
            float width = Mathf.Clamp(measuredWidth, minWidth, maxWidth);

            if (levelButtonWidthCache.Count >= 512)
                levelButtonWidthCache.Clear();

            levelButtonWidthCache[label] = width;
            return width;
        }

        // ============================================================
        // STATUS / CONTROLS
        // ============================================================

        // Labels, textures and styles only produce pixels on Repaint. Purely decorative
        // helpers use this to skip their work on the Layout and input passes.
        private static bool IsRepaintEvent()
        {
            Event e = Event.current;
            return e != null && e.type == EventType.Repaint;
        }

        private void DrawStatus(Rect area, float y)
        {
            if (!IsRepaintEvent())
                return;

            Rect rect = new Rect(area.x, area.y + y, area.width, 28f);

            if (statusBackground != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.80f);
                DrawRoundedSurface(rect, statusBackground);
                GUI.color = Color.white;
            }

            GUI.Label(
                new Rect(rect.x + 10f, rect.y + 3f, rect.width - 20f, 22f),
                Loc.T(featureStatus),
                featureStatusStyle
            );
        }

        private void DrawSliderValueChip(Rect rect, string value)
        {
            if (!IsRepaintEvent())
                return;

            if (statusBackground != null)
            {
                Color previous = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.88f);
                DrawRoundedSurface(rect, statusBackground);
                GUI.color = previous;
            }

            GUI.Label(rect, value, sliderValueStyle ?? featureStatusStyle);
        }

        private void DrawSlider(
            Rect area,
            float y,
            string label,
            ref float value,
            float min,
            float max,
            string format)
        {
            GUI.Label(
                new Rect(area.x, area.y + y, 112f, 22f),
                Loc.T(label),
                bodyStyle
            );

            value = GUI.HorizontalSlider(
                new Rect(area.x + 108f, area.y + y + 6f, area.width - 162f, 12f),
                value,
                min,
                max,
                modernSliderStyle,
                modernSliderThumbStyle
            );

            if (IsRepaintEvent())
            {
                DrawSliderValueChip(
                    new Rect(area.x + area.width - 50f, area.y + y + 1f, 50f, 20f),
                    value.ToString(format)
                );
            }
        }

        private void DrawSliderInt(
            Rect area,
            float y,
            string label,
            ref int value,
            int min,
            int max)
        {
            GUI.Label(
                new Rect(area.x, area.y + y, 112f, 22f),
                Loc.T(label),
                bodyStyle
            );

            float slider = GUI.HorizontalSlider(
                new Rect(area.x + 108f, area.y + y + 6f, area.width - 162f, 12f),
                value,
                min,
                max,
                modernSliderStyle,
                modernSliderThumbStyle
            );

            value = Mathf.RoundToInt(slider);

            if (IsRepaintEvent())
            {
                DrawSliderValueChip(
                    new Rect(area.x + area.width - 50f, area.y + y + 1f, 50f, 20f),
                    value.ToString()
                );
            }
        }

        private void DrawToggle(
            Rect rect,
            string label,
            ref bool value)
        {
            bool next = DrawModernToggleButton(rect, label, value);

            if (next == value)
                return;

            value = next;

            ApplyToggleEffects(label, value);
        }

        // Status text + host-only guards shared by all feature toggles.
        private void ApplyToggleEffects(string label, bool value)
        {
            featureStatus = label + (value ? " enabled." : " disabled.");

            if (value &&
                (label == "Rapid Fire" ||
                 label == "Hold to Fire" ||
                 label == "Extra Bullets" ||
                 label == "Silent Shots" ||
                 label == "No Misfire"))
            {
                RefreshHostState(true);
                if (!cachedHostOrSolo)
                    featureStatus = label + " enabled (works only for host / solo).";
            }

            // Every function starts switched off in default.cfg, so enabling a
            // master for the first time must still produce a visible result:
            // if none of its elements is selected yet, the basic elements are
            // turned on. The stored defaults themselves stay off.
            if (value && label == "Show Session Plaque" &&
                !(plaqueShowTime || plaqueShowFps || plaqueShowPing ||
                  plaqueShowCart || plaqueShowKills || plaqueShowDeaths))
            {
                plaqueShowTime = true;
                plaqueShowFps = true;
                plaqueShowPing = true;
                plaqueShowCart = true;
            }

            if (value && label == "Monster Labels" &&
                !(espShowName || espShowDistance || espMonsterSnaplines ||
                  espMonsterBox || espMonsterRing || espMonsterHealth))
            {
                espShowName = true;
                espShowDistance = true;
            }

            if (value && label == "Show Players Through Walls" &&
                !(espPlayerShowName || espPlayerShowDistance || espPlayerShowBox ||
                  espPlayerSnaplines || espPlayerRing || espPlayerHealth))
            {
                espPlayerShowName = true;
                espPlayerShowDistance = true;
            }

            if (value && label == "Item Labels" &&
                !(espItemShowName || espItemShowValue || espItemShowDistance ||
                  espItemRing || espItemSnaplines || espItemShowRegular || espItemShowValuables))
            {
                espItemShowName = true;
                espItemShowValue = true;
                espItemShowRegular = true;
                espItemShowValuables = true;
            }

            if (label.StartsWith("Immortality", StringComparison.Ordinal))
                invincible = value;

            if (label.StartsWith("High Strength", StringComparison.Ordinal))
            {
                if (value)
                {
                    RefreshHostState(true);
                    if (!cachedHostOrSolo)
                    {
                        highStrength = false;
                        featureStatus = "High Strength is available only for host/solo.";
                    }
                }
                else
                {
                    highStrength = false;
                }
            }

            if (label.Contains("Unlimited Range"))
                unlimitedGrabDistance = value;

            if (label.StartsWith("No Overload", StringComparison.Ordinal))
                noOverload = value;

            if (label.StartsWith("No Fall Damage", StringComparison.Ordinal))
                noFallDamage = value;

            if (label.StartsWith("No Aggro", StringComparison.Ordinal))
            {
                if (value)
                {
                    RefreshHostState(true);
                    if (!cachedHostOrSolo)
                    {
                        enemyNoAggro = false;
                        featureStatus = "No Aggro is available only for host/solo.";
                    }
                }
                else
                {
                    enemyNoAggro = false;
                }
            }
        }

        // Action button that can be disabled: a disabled button is drawn greyed out,
        // shows no hover/press feedback and never reports a click.
        private static Color MonochromeAccent(Color color)
        {
            if (UIThemeStyleRender.SchemeIndex != UIThemeStyleRender.SchemeMono)
                return color;

            bool chromatic = Mathf.Abs(color.r - color.g) > 0.06f ||
                            Mathf.Abs(color.g - color.b) > 0.06f;
            if (!chromatic)
                return color;

            // Semantic actions (including resets) remain distinct by value and
            // label, but never introduce a red/green hue into the monochrome UI.
            float gray = Mathf.Clamp01(color.r * 0.2126f + color.g * 0.7152f + color.b * 0.0722f);
            gray = Mathf.Clamp(gray, 0.48f, 0.76f);
            return new Color(gray, gray, gray, color.a);
        }

        private bool DrawActionButton(Rect rect, string label, Color accent, bool enabled)
        {
            accent = MonochromeAccent(accent);
            if (enabled)
                return DrawActionButton(rect, label, accent);

            Event e = Event.current;
            if (e != null && e.type == EventType.Repaint)
            {
                Color previous = GUI.color;
                Color muted = UIThemeStyleRender.TextMuted;

                if (buttonBackground != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.38f);
                    DrawRoundedSurface(rect, buttonBackground);
                }

                GUI.color = new Color(muted.r, muted.g, muted.b, 0.45f);
                GUI.DrawTexture(
                    new Rect(rect.x + RadiusControl, rect.yMax - 2f, Mathf.Max(0f, rect.width - RadiusControl * 2f), 2f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

                GUI.color = new Color(1f, 1f, 1f, 0.42f);
                GUI.Label(
                    new Rect(rect.x + 8f, rect.y + 1f, rect.width - 16f, rect.height - 2f),
                    Loc.T(label),
                    buttonStyle);

                GUI.color = previous;
            }

            return false;
        }

        private bool DrawActionButton(Rect rect, string label, Color accent)
        {
            accent = MonochromeAccent(accent);
            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);
            bool clicked = false;

            if (e != null && e.type == EventType.MouseDown && hover && e.button == 0)
            {
                e.Use();
                clicked = true;
                Anim.TriggerPress(rect, label, Anim.KindButtonPress);
            }

            if (e != null && e.type == EventType.Repaint)
            {
                float hoverBlend = Anim.HoverProgress(rect, label, hover, Anim.KindButtonHover);
                float pressBlend = Anim.PressProgress(rect, label, Anim.KindButtonPress);

                // Tactile press: the button dips in by a couple of pixels while
                // its press flash decays, then settles back. Idle buttons draw
                // at the untouched rect, so hit areas never change.
                float pressInset = pressBlend * 1.5f;
                Rect drawRect = pressInset > 0.01f
                    ? new Rect(
                        rect.x + pressInset,
                        rect.y + pressInset * 0.6f,
                        Mathf.Max(1f, rect.width - pressInset * 2f),
                        Mathf.Max(1f, rect.height - pressInset * 1.2f))
                    : rect;

                GUI.color = Color.white;
                DrawRoundedSurface(drawRect, buttonBackground);

                if (hoverBlend > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hoverBlend);
                    DrawRoundedSurface(drawRect, buttonHoverBackground);
                }

                if (pressBlend > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, pressBlend);
                    DrawRoundedSurface(drawRect, buttonActiveBackground);
                }

                // A single soft specular line reads as glass while keeping the
                // text and the action hierarchy crisp.
                GUI.color = new Color(1f, 1f, 1f, 0.09f + hoverBlend * 0.08f);
                GUI.DrawTexture(
                    new Rect(drawRect.x + RadiusControl, drawRect.y + 1f,
                        Mathf.Max(0f, drawRect.width - RadiusControl * 2f), 1f),
                    Texture2D.whiteTexture,
                    ScaleMode.StretchToFill,
                    true);

                // Accent wash and hairline ring keep the button's own colour (danger, success, ...).
                float accentAlpha = Mathf.Clamp01(hoverBlend * 0.075f + pressBlend * 0.18f);
                if (accentAlpha > 0.001f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, accentAlpha);
                    DrawRoundedSurface(drawRect, surfaceFillControl);
                }

                float ringAlpha = Mathf.Clamp01(hoverBlend * 0.30f + pressBlend * 0.35f);
                if (ringAlpha > 0.001f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, ringAlpha);
                    DrawRoundedSurface(drawRect, surfaceRingControl);
                }

                // Underline is inset by the corner radius so it never pokes outside the curve.
                GUI.color = new Color(accent.r, accent.g, accent.b,
                    Mathf.Lerp(0.13f, 0.28f, Mathf.Max(hoverBlend, pressBlend * 0.6f)));
                GUI.DrawTexture(
                    new Rect(drawRect.x + RadiusControl, drawRect.yMax - 2f, Mathf.Max(0f, drawRect.width - RadiusControl * 2f), 2f),
                    Texture2D.whiteTexture,
                    ScaleMode.StretchToFill,
                    true
                );

                GUI.color = Color.white;

                GUI.Label(
                    new Rect(drawRect.x + 8f, drawRect.y + 1f, Mathf.Max(1f, drawRect.width - 16f), Mathf.Max(1f, drawRect.height - 2f)),
                    Loc.T(label),
                    buttonStyle
                );

                GUI.color = Color.white;
            }

            return clicked;
        }

        private bool DrawModernToggleButton(Rect rect, string label, bool value)
        {
            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);

            if (e != null && e.type == EventType.MouseDown && hover && e.button == 0)
            {
                e.Use();
                value = !value;
            }

            if (e != null && e.type == EventType.Repaint)
            {
                float hoverBlend = Anim.HoverProgress(rect, label, hover, Anim.KindToggleHover);
                float toggleBlend = Anim.ValueProgress(rect, label, value, Anim.KindToggleValue, 0.16f);
                Color accent = UIThemeStyleRender.Accent;

                GUI.color = Color.white;
                DrawRoundedSurface(rect, toggleBackground);

                if (hoverBlend > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hoverBlend * 0.38f);
                    DrawRoundedSurface(rect, panelHoverBackground);
                }

                if (toggleBlend > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, toggleBlend);
                    DrawRoundedSurface(rect, toggleOnBackground);
                }

                float ringAlpha = Mathf.Max(0.12f * hoverBlend, 0.20f * toggleBlend);
                if (ringAlpha > 0.003f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, ringAlpha);
                    DrawRoundedSurface(rect, surfaceRingControl);
                }

                GUI.color = value
                    ? UIThemeStyleRender.TextHeader
                    : Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, hoverBlend);

                GUI.Label(
                    new Rect(rect.x + 10f, rect.y, rect.width - 64f, rect.height),
                    Loc.T(label),
                    bodyStyle
                );

                // State and thumb travel are interpolated by Anim.cs, independently of GUI events.
                Rect trackRect = new Rect(
                    rect.xMax - 43f,
                    rect.y + rect.height * 0.5f - 7f,
                    34f,
                    14f
                );

                GUI.color = Color.white;
                UIThemeStyleRender.DrawNineSlice(trackRect, toggleTrackOffBackground, 7);

                if (toggleBlend > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, toggleBlend);
                    UIThemeStyleRender.DrawNineSlice(trackRect, toggleTrackOnBackground, 7);
                }

                float knobX = Mathf.Lerp(trackRect.x + 1f, trackRect.xMax - 13f, toggleBlend);
                Rect knobRect = new Rect(knobX, trackRect.y + 1f, 12f, 12f);

                if (toggleThumbBackground != null)
                {
                    GUI.color = Color.white;
                    GUI.DrawTexture(knobRect, toggleThumbBackground, ScaleMode.StretchToFill, true);
                }

                // The knob colour follows the scheme (Mono turns it dark on the light track).
                if (toggleThumbOnBackground != null && toggleBlend > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, toggleBlend);
                    GUI.DrawTexture(knobRect, toggleThumbOnBackground, ScaleMode.StretchToFill, true);
                }

                GUI.color = Color.white;
            }

            return value;
        }

        private string DrawModernTextField(Rect rect, string value)
        {
            if (modernFieldStyle == null)
                return GUI.TextField(rect, value);

            Rect expanded = new Rect(rect.x, rect.y + 1f, rect.width, rect.height - 2f);
            return GUI.TextField(expanded, value, modernFieldStyle);
        }

        private void DrawTopStatusPill(Rect rect, string label)
        {
            if (!IsRepaintEvent())
                return;

            if (statusBackground != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.72f);
                DrawRoundedSurface(rect, statusBackground);
                GUI.color = Color.white;
            }

            GUI.color = label == "CLIENT"
                ? UIThemeStyleRender.TextMuted
                : UIThemeStyleRender.Accent;

            GUI.Label(rect, label, keyStyle);
            GUI.color = Color.white;
        }

        // ============================================================
        // SECTION / CARD DRAWING
        // ============================================================

        private static void DrawSectionLabel(Rect rect, string text)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;

            GUI.color = UIThemeStyleRender.Accent;
            GUI.DrawTexture(
                new Rect(rect.x, rect.y + 5f, 2f, rect.height - 10f),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true
            );

            GUI.Label(
                new Rect(rect.x + 8f, rect.y, rect.width - 8f, rect.height),
                text,
                UIThemeStyleRender.Section
            );

            GUI.color = previous;
        }

        private void DrawSettingsTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Settings",
                settingsSubTab == SettingsSubTabConfigs
                    ? "Save the menu settings and choose what is loaded with the game."
                    : "Minimal Insightware interface settings."
            );

            DrawSettingsSubTabs(new Rect(
                area.x, area.y + LevelPageHeaderHeight, area.width, LevelSubTabStripHeight));

            if (settingsSubTab == SettingsSubTabConfigs)
            {
                DrawConfigsPage(area);
                return;
            }

            float cardTop = area.y + SettingsPageTop;

            Rect card = new Rect(
                area.x,
                cardTop,
                area.width,
                SettingsInterfaceCardHeight
            );

            DrawCard(card, "INTERFACE");

            DrawToggle(
                new Rect(
                    card.x + 14f,
                    card.y + 36f,
                    card.width - 28f,
                    22f
                ),
                "Show Watermark",
                ref showWatermark
            );

            Rect watermarkSlider = new Rect(
                card.x + 14f,
                card.y + 67f,
                card.width - 28f,
                22f
            );

            DrawSlider(
                watermarkSlider,
                0f,
                "Watermark opacity",
                ref watermarkOpacity,
                0f,
                1f,
                "0%"
            );

            Rect menuSlider = new Rect(
                card.x + 14f,
                card.y + 101f,
                card.width - 28f,
                22f
            );

            DrawSlider(
                menuSlider,
                0f,
                "Menu opacity",
                ref menuOpacity,
                0.55f,
                1f,
                "0%"
            );

            // Colour scheme: Frost / Mono / Violet. The Aurora switch and its
            // accent picker were removed from the theme selector.
            // Applied between GUI events (RequestScheme).
            DrawSchemePicker(
                new Rect(
                    card.x + 14f,
                    card.y + 138f,
                    card.width - 28f,
                    26f
                )
            );

            // Language: English (default) or Russian. The choice is stored
            // with the other interface settings.
            DrawLanguagePicker(
                new Rect(
                    card.x + 14f,
                    card.y + 172f,
                    card.width - 28f,
                    26f
                )
            );

            GUI.Label(
                new Rect(
                    card.x + 14f,
                    card.y + 208f,
                    card.width - 28f,
                    52f
                ),
                Loc.T("Watermark controls the small top-left overlay.\nMenu opacity affects the complete menu surface.\nColor scheme recolors the whole interface. Language switches all menu text. Both are remembered."),
                bodyStyle
            );

            float extrasBottom = DrawSettingsExtras(area, card.yMax + 12f);

            DrawStatus(area, extrasBottom - area.y + 10f);
        }

        private void DrawCard(Rect rect, string title)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;

            Event current = Event.current;
            bool hovered = current != null && rect.Contains(current.mousePosition);
            float hoverBlend = Anim.HoverProgress(rect, title, hovered, Anim.KindCardHover);
            float hoverEase = Anim.EaseOutCubic(hoverBlend);

            if (panelBackground != null)
            {
                float panelAlpha = Mathf.Clamp01(menuOpacity / 0.96f);
                GUI.color = new Color(1f, 1f, 1f, panelAlpha);
                DrawRoundedSurface(rect, panelBackground);

                // Quiet glass rim keeps cards legible against the blurred window
                // without outlining every control like a neon panel.
                GUI.color = new Color(1f, 1f, 1f, 0.045f + hoverEase * 0.035f);
                DrawRoundedSurface(rect, surfaceRingCard);
            }

            if (hoverBlend > 0.001f)
            {
                // Soft lift on hover instead of a bright square border.
                GUI.color = new Color(1f, 1f, 1f, 0.35f * hoverEase);
                DrawRoundedSurface(rect, panelHoverBackground);

                GUI.color = new Color(accent.r, accent.g, accent.b, 0.22f * hoverEase);
                DrawRoundedSurface(rect, surfaceRingCard);
            }

            GUI.color = UIThemeStyleRender.TextHeader;
            GUI.Label(
                new Rect(rect.x + 12f, rect.y + 6f, rect.width - 24f, 20f),
                Loc.T(title),
                UIThemeStyleRender.Section
            );

            // A short accent marker creates hierarchy without outlining every control.
            GUI.color = new Color(
                accent.r,
                accent.g,
                accent.b,
                    Mathf.Lerp(0.30f, 0.46f, hoverEase)
            );
            GUI.DrawTexture(
                new Rect(rect.x + 12f, rect.y + 28f, Mathf.Lerp(24f, 32f, hoverEase), 1.5f),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true
            );

            GUI.color = previous;
        }

        private static void DrawCardDivider(Rect rect)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.055f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            GUI.color = previous;
        }

        private void DrawRestrictionNote(Rect rect, string text)
        {
            GUI.Label(rect, Loc.T(text), featureStatusStyle ?? bodyStyle);
        }

        // ============================================================
        // HOST BADGES  --  small (!) circles next to every function that
        // needs host. Hover smoothly reveals a tooltip; badges hide in
        // solo mode (multiplayer only).
        //
        // Layout rule: the badge always sits HostBadgeGap to the right of its
        // control, vertically centred, never on top of it. The room for it is
        // cut out of the control's own area:
        //     Rect btn = HostSlot(new Rect(...));
        //     DrawActionButton(btn, ...);
        //     DrawHostBadge(btn);
        //
        // The tooltip is drawn by the window that owns the badge, at the end of
        // its callback. GUI.Window contents run after OnGUI in their own
        // coordinate space, so a tooltip drawn from OnGUI ends up in the wrong
        // place and underneath the window.
        // ============================================================

        private const float HostBadgeSize = 14f;
        private const float HostBadgeGap = 4f;
        private const string HostBadgeTip = "This function requires host.";

        private sealed class HostTipState
        {
            public bool Hovered;
            public Rect Anchor;     // hovered badge, in window coordinates
            public float Alpha;
            public int LastFrame;
        }

        private readonly HostTipState mainHostTip = new HostTipState();
        private readonly HostTipState enemyPopupHostTip = new HostTipState();
        private HostTipState currentHostTip;
        private Vector2 hostBadgeWindowOrigin;
        private Rect hostBadgeClip;     // where badges can be hovered, in window coordinates

        private static Texture2D hostBadgeCrownTex;
        private static Texture2D hostBadgeGlowTex;
        private GUIStyle hostBadgeTipStyle;

        // Per-badge animated hover state (keyed by the badge's rounded centre).
        private struct HostBadgeAnim
        {
            public float Glow;       // 0..1 smoothed hover amount
            public float LastSeen;   // unscaled time of the last paint
            public float ShakeStart; // unscaled time of hover-begin, or 0
        }

        private readonly Dictionary<Vector2, HostBadgeAnim> hostBadgeAnims
            = new Dictionary<Vector2, HostBadgeAnim>();

        // Anti-aliased line-icon crown. The outline is stroked on a 4x
        // supersampled grid (distance-to-segment field, round joins for free)
        // and box-averaged down, so the hairline stays crisp at 14 px.
        private static Texture2D HostBadgeCrownTexture()
        {
            if (hostBadgeCrownTex != null)
                return hostBadgeCrownTex;

            const int size = 16;    // logical canvas
            const int ss = 4;       // supersample factor
            const int res = size * ss;
            const float stroke = 1.5f;

            // Closed outline: base-left, left spike, valley, centre spike,
            // valley, right spike, base-right, straight base back to start.
            // Upright crown, Lucide-style: straight bottom band, three spikes
            // rising to one line, valleys between them. (SetPixels row 0 is
            // the bottom of the texture, so larger y renders higher.)
            Vector2[] path =
            {
                new Vector2(2.4f, 12.2f),
                new Vector2(4.6f, 4.2f),
                new Vector2(11.4f, 4.2f),
                new Vector2(13.6f, 12.2f),
                new Vector2(11.0f, 6.8f),
                new Vector2(8.0f, 12.2f),
                new Vector2(5.0f, 6.8f),
                new Vector2(2.4f, 12.2f)
            };

            float[] minDist = new float[res * res];
            for (int i = 0; i < minDist.Length; i++)
                minDist[i] = 1e6f;

            for (int i = 0; i < path.Length - 1; i++)
            {
                Vector2 a = path[i] * ss;
                Vector2 b = path[i + 1] * ss;
                Vector2 ab = b - a;
                float abLenSq = Mathf.Max(ab.sqrMagnitude, 1e-6f);
                for (int yy = 0; yy < res; yy++)
                {
                    for (int xx = 0; xx < res; xx++)
                    {
                        Vector2 pt = new Vector2(xx + 0.5f, yy + 0.5f);
                        float t = Mathf.Clamp01(Vector2.Dot(pt - a, ab) / abLenSq);
                        float d = Vector2.Distance(pt, a + ab * t);
                        int idx = yy * res + xx;
                        if (d < minDist[idx])
                            minDist[idx] = d;
                    }
                }
            }

            Color[] px = new Color[res * res];
            float half = stroke * 0.5f * ss;
            for (int i = 0; i < px.Length; i++)
                px[i] = new Color(1f, 1f, 1f, Mathf.Clamp01(half + 0.9f - minDist[i]));

            // Box-downsample the supersampled grid.
            Color[] down = new Color[size * size];
            for (int yy = 0; yy < size; yy++)
            {
                for (int xx = 0; xx < size; xx++)
                {
                    float r = 0f, g = 0f, b = 0f, a = 0f;
                    for (int sy = 0; sy < ss; sy++)
                    {
                        for (int sx = 0; sx < ss; sx++)
                        {
                            Color c = px[(yy * ss + sy) * res + (xx * ss + sx)];
                            r += c.r; g += c.g; b += c.b; a += c.a;
                        }
                    }
                    float n = ss * ss;
                    down[yy * size + xx] = new Color(r / n, g / n, b / n, a / n);
                }
            }

            hostBadgeCrownTex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            hostBadgeCrownTex.wrapMode = TextureWrapMode.Clamp;
            hostBadgeCrownTex.filterMode = FilterMode.Bilinear;
            hostBadgeCrownTex.SetPixels(down);
            hostBadgeCrownTex.Apply();
            return hostBadgeCrownTex;
        }

        // Soft radial halo for the hover glow (cubic falloff, no hard edge).
        private static Texture2D HostBadgeGlowTexture()
        {
            if (hostBadgeGlowTex != null)
                return hostBadgeGlowTex;

            const int size = 48;
            hostBadgeGlowTex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            hostBadgeGlowTex.wrapMode = TextureWrapMode.Clamp;
            hostBadgeGlowTex.filterMode = FilterMode.Bilinear;

            float r = size * 0.5f;
            Color[] px = new Color[size * size];
            for (int yy = 0; yy < size; yy++)
            {
                for (int xx = 0; xx < size; xx++)
                {
                    float dx = xx - r + 0.5f;
                    float dy = yy - r + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) / r;
                    float a = Mathf.Clamp01(1f - d);
                    a *= a * a;
                    px[yy * size + xx] = new Color(1f, 1f, 1f, a);
                }
            }
            hostBadgeGlowTex.SetPixels(px);
            hostBadgeGlowTex.Apply();
            return hostBadgeGlowTex;
        }

        // Badges only appear in multiplayer: in solo nothing needs host.
        private static bool HostBadgesVisible()
        {
            try { return SemiFunc.IsMultiplayer(); }
            catch { return false; }
        }

        // Cuts the badge gutter off the right side of a control's area.
        // Without visible badges the control keeps its full width.
        private static Rect HostSlot(Rect area)
        {
            if (HostBadgesVisible())
                area.width = Mathf.Max(1f, area.width - HostBadgeGap - HostBadgeSize);

            return area;
        }

        // Area width that leaves controlWidth for the control itself after HostSlot().
        private static float HostSlotWidth(float controlWidth)
        {
            return HostBadgesVisible()
                ? controlWidth + HostBadgeGap + HostBadgeSize
                : controlWidth;
        }

        // Call at the start of a GUI.Window callback, before any badge is drawn.
        private void BeginHostBadges(HostTipState tip, Rect window)
        {
            currentHostTip = tip;
            hostBadgeWindowOrigin = GUIUtility.GUIToScreenPoint(Vector2.zero);
            hostBadgeClip = window;
        }

        // Limits badge hover to a visible area given in the current GUI space.
        // Returns the previous clip so nested scroll views can restore it.
        private Rect SetHostBadgeClip(Rect visible)
        {
            Rect previous = hostBadgeClip;
            Vector2 origin = GUIUtility.GUIToScreenPoint(visible.position) - hostBadgeWindowOrigin;
            hostBadgeClip = Rect.MinMaxRect(
                Mathf.Max(previous.xMin, origin.x),
                Mathf.Max(previous.yMin, origin.y),
                Mathf.Min(previous.xMax, origin.x + visible.width),
                Mathf.Min(previous.yMax, origin.y + visible.height));
            return previous;
        }

        // Small minimalist crown to the right of a control laid out with HostSlot().
        // Hover is fully animated: the colour melts from the theme's muted tone
        // into the scheme accent, a soft glow blooms behind the glyph, it
        // gently scales up and gives one small shudder the moment the cursor
        // lands. No hard-coded colour anywhere.
        private void DrawHostBadge(Rect control)
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.Repaint || !HostBadgesVisible())
                return;

            Rect badge = new Rect(
                Mathf.Round(control.xMax + HostBadgeGap),
                Mathf.Round(control.center.y - HostBadgeSize * 0.5f),
                HostBadgeSize,
                HostBadgeSize);

            TrackHostBadgeHover(badge, e.mousePosition);

            const float hoverPad = 3f;
            bool hovered = new Rect(
                badge.x - hoverPad, badge.y - hoverPad,
                badge.width + hoverPad * 2f, badge.height + hoverPad * 2f)
                .Contains(e.mousePosition);

            float now = Time.unscaledTime;
            Vector2 key = new Vector2(Mathf.Round(badge.center.x), Mathf.Round(badge.center.y));

            // Trim stale state occasionally (rows scroll, keys change).
            if (hostBadgeAnims.Count > 256)
            {
                Vector2[] keys = new Vector2[hostBadgeAnims.Count];
                hostBadgeAnims.Keys.CopyTo(keys, 0);
                foreach (Vector2 k in keys)
                {
                    HostBadgeAnim old;
                    if (hostBadgeAnims.TryGetValue(k, out old) && now - old.LastSeen > 3f)
                        hostBadgeAnims.Remove(k);
                }
            }

            HostBadgeAnim anim;
            hostBadgeAnims.TryGetValue(key, out anim);

            // Landing on a resting crown triggers the little shudder.
            if (hovered && anim.Glow < 0.03f && now - anim.ShakeStart > 0.5f)
                anim.ShakeStart = now;

            anim.Glow = Mathf.MoveTowards(
                anim.Glow, hovered ? 1f : 0f, Time.unscaledDeltaTime * 6.5f);
            anim.LastSeen = now;
            hostBadgeAnims[key] = anim;

            // Shudder: a damped wiggle over ~0.45 s, visual only (the hover
            // rect and the tooltip anchor stay on the resting badge).
            float t = now - anim.ShakeStart;
            Vector2 offset = Vector2.zero;
            if (t >= 0f && t < 0.45f)
            {
                float decay = Mathf.Exp(-t * 9f);
                offset = new Vector2(
                    1.3f * Mathf.Sin(t * 34f) * decay,
                    0.55f * Mathf.Sin(t * 43f + 1.6f) * decay);
            }

            // While the opening cascade fades the page in, GUI.color already
            // carries the tier alpha — inherit it so the crown never pops.
            float inheritedAlpha = GUI.color.a;

            Color muted = UIThemeStyleRender.TextMuted;
            Color accent = UIThemeStyleRender.Accent;
            Color prev = GUI.color;

            // Soft glow blooming behind the glyph (quadratic ease-in).
            if (anim.Glow > 0.01f)
            {
                const float glowHalf = 12f;
                GUI.color = new Color(
                    accent.r, accent.g, accent.b,
                    0.38f * anim.Glow * anim.Glow * inheritedAlpha);
                GUI.DrawTexture(
                    new Rect(
                        badge.center.x - glowHalf, badge.center.y - glowHalf,
                        glowHalf * 2f, glowHalf * 2f),
                    HostBadgeGlowTexture(), ScaleMode.StretchToFill, true);
            }

            // Glyph: colour melt + gentle scale-up.
            Color tint = Color.Lerp(muted, accent, anim.Glow);
            tint.a = Mathf.Lerp(0.85f, 1f, anim.Glow);
            float size = HostBadgeSize * (1f + 0.09f * anim.Glow);
            GUI.color = new Color(tint.r, tint.g, tint.b, tint.a * inheritedAlpha);
            GUI.DrawTexture(
                new Rect(
                    badge.center.x - size * 0.5f + offset.x,
                    badge.center.y - size * 0.5f + offset.y,
                    size, size),
                HostBadgeCrownTexture(), ScaleMode.StretchToFill, true);
            GUI.color = prev;
        }

        private void TrackHostBadgeHover(Rect badge, Vector2 mouse)
        {
            // Slightly larger than the circle, but still clear of the control.
            const float hoverPad = 3f;
            Rect hoverArea = new Rect(
                badge.x - hoverPad, badge.y - hoverPad,
                badge.width + hoverPad * 2f, badge.height + hoverPad * 2f);

            if (currentHostTip == null || !hoverArea.Contains(mouse))
                return;

            Vector2 screenMouse = GUIUtility.GUIToScreenPoint(mouse);
            if (!hostBadgeClip.Contains(screenMouse - hostBadgeWindowOrigin))
                return;

            // The enemy popup covers part of the page beneath it.
            if (currentHostTip == mainHostTip && activeTab == TAB_ENEMIES &&
                enemyPopupTarget != null && enemyPopupRect.Contains(screenMouse))
                return;

            Vector2 origin = GUIUtility.GUIToScreenPoint(badge.position) - hostBadgeWindowOrigin;
            currentHostTip.Hovered = true;
            currentHostTip.Anchor = new Rect(origin.x, origin.y, badge.width, badge.height);
        }

        // Call at the end of the GUI.Window callback that called BeginHostBadges(),
        // outside of any group, so the tooltip lies above the window contents.
        // It is anchored to the badge and does not follow the mouse.
        private void DrawHostBadgeTooltip(Vector2 windowSize, float windowAlpha)
        {
            Event e = Event.current;
            HostTipState tip = currentHostTip;
            if (tip == null || e == null || e.type != EventType.Repaint)
                return;

            // The window was closed in between: do not resume an old fade.
            if (Time.frameCount - tip.LastFrame > 1)
                tip.Alpha = 0f;
            tip.LastFrame = Time.frameCount;

            tip.Alpha = Mathf.MoveTowards(
                tip.Alpha,
                tip.Hovered ? 1f : 0f,
                Time.unscaledDeltaTime * 7f);
            tip.Hovered = false;

            if (tip.Alpha <= 0.01f || !HostBadgesVisible())
                return;

            const float margin = 8f;
            const float offset = 6f;
            const float w = 190f;
            const float h = 26f;

            // Centred under the badge, kept inside the window; flips above near the bottom.
            float x = Mathf.Clamp(
                tip.Anchor.center.x - w * 0.5f,
                margin,
                Mathf.Max(margin, windowSize.x - w - margin));
            float y = tip.Anchor.yMax + offset;
            if (y + h > windowSize.y - margin)
                y = tip.Anchor.y - offset - h;

            Rect box = new Rect(Mathf.Round(x), Mathf.Round(y), w, h);
            float alpha = tip.Alpha * windowAlpha;
            Color prev = GUI.color;

            // Themed glass plate with a 1 px hairline border.
            Color panel = UIThemeStyleRender.Palette.PanelA;
            GUI.color = new Color(1f, 1f, 1f, 0.12f * alpha);
            GUI.DrawTexture(box, Texture2D.whiteTexture);

            GUI.color = new Color(
                panel.r, panel.g, panel.b,
                Mathf.Clamp01(panel.a + 0.30f) * alpha);
            GUI.DrawTexture(
                new Rect(box.x + 1f, box.y + 1f, box.width - 2f, box.height - 2f),
                Texture2D.whiteTexture);

            // A small accent crown anchors the tip to the badge glyph.
            Color accent = UIThemeStyleRender.Accent;
            GUI.color = new Color(accent.r, accent.g, accent.b, alpha);
            GUI.DrawTexture(
                new Rect(Mathf.Round(box.x + 9f), Mathf.Round(box.center.y - 6f), 12f, 12f),
                HostBadgeCrownTexture(), ScaleMode.StretchToFill, true);

            if (hostBadgeTipStyle == null)
            {
                hostBadgeTipStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 10,
                    alignment = TextAnchor.MiddleCenter
                };
            }

            Color text = UIThemeStyleRender.TextHeader;
            GUI.color = new Color(text.r, text.g, text.b, alpha);
            GUI.Label(
                new Rect(box.x + 25f, box.y, box.width - 32f, box.height),
                Loc.T(HostBadgeTip), hostBadgeTipStyle);

            GUI.color = prev;
        }

        private void DrawCardDescription(Rect rect, string text)
        {
            GUI.Label(rect, Loc.T(text), bodyStyle);
        }

        private static void DrawDivider(Rect rect)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.075f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            GUI.color = previous;
        }

        // ============================================================
        // MENU VISIBILITY / CURSOR
        // ============================================================

        private void SetMenuVisible(bool visible)
        {
            if (visible && (authorization == null || !authorization.IsAuthorized ||
                            !authorization.HasValidNickname ||
                            !Sentinel_Cicada_Cerbe.SCC.GroupAllowed(SccGroup.Menu)))
            {
                if (authorization != null && !authorization.HasValidNickname)
                    authorization.EnforceNicknameBlock("menu_missing_nickname");
                return;
            }

            if (visible == menuTargetVisible && (!visible || showMenu))
                return;

            if (visible)
            {
                SaveCursorState();
                CenterWindowOnce();

                menuTargetVisible = true;
                menuCloseProgress = 1f;
                Anim.SetMenuTarget(true);
                showMenu = true;

                // Hide Unity's system cursor; Cursor.cs draws our custom arrow.
                Cursor.visible = false;
                Cursor.lockState = CursorLockMode.None;

                UIThemeStyleRender.NotifyWindowOpened();
            }
            else
            {
                if (activeTab == TAB_UPGRADES)
                    FinishUpgradeLevelEdit(true);

                // Preserve a smooth closing fade, but finish in about 0.12 seconds.
                menuTargetVisible = false;
                menuCloseProgress = 1f;
                Anim.SetMenuTarget(false);
            }
        }

        private void CenterWindowOnce()
        {
            if (windowPositionInitialized ||
                Screen.width <= 0 ||
                Screen.height <= 0)
            {
                return;
            }

            // Scale the workspace to the active resolution while keeping a usable
            // minimum for the fixed-size controls on compact 16:9 displays.
            float preferredWidth = Mathf.Clamp(Screen.width * 0.54f, 840f, 1000f);
            float preferredHeight = Mathf.Clamp(Screen.height * 0.70f, 570f, 700f);
            mainWindowRect.width = Mathf.Min(preferredWidth, Mathf.Max(1f, Screen.width - 20f));
            mainWindowRect.height = Mathf.Min(preferredHeight, Mathf.Max(1f, Screen.height - 20f));

            mainWindowRect.x = Mathf.Max(
                10f,
                (Screen.width - mainWindowRect.width) * 0.5f
            );

            mainWindowRect.y = Mathf.Max(
                10f,
                (Screen.height - mainWindowRect.height) * 0.5f
            );

            windowPositionInitialized = true;
        }

        private Vector2 ClampWindowPosition(Vector2 position)
        {
            float width = Mathf.Max(1f, mainWindowRect.width);
            float height = Mathf.Max(1f, mainWindowRect.height);
            float sideOverflow = Mathf.Min(110f, Mathf.Max(0f, width - 80f));
            float bottomOverflow = Mathf.Min(110f, Mathf.Max(0f, height - 80f));

            float minX = -sideOverflow;
            float maxX = Screen.width - width + sideOverflow;
            if (maxX < minX)
                minX = maxX = (Screen.width - width) * 0.5f;

            // Keep the top edge and title bar on-screen; allow only a controlled
            // amount of the window to pass below the bottom edge.
            float minY = 0f;
            float maxY = Mathf.Max(minY, Screen.height - height + bottomOverflow);

            return new Vector2(
                Mathf.Clamp(position.x, minX, maxX),
                Mathf.Clamp(position.y, minY, maxY));
        }

        private void ClampWindowToScreen()
        {
            Vector2 clamped = ClampWindowPosition(
                new Vector2(mainWindowRect.x, mainWindowRect.y));
            mainWindowRect.x = clamped.x;
            mainWindowRect.y = clamped.y;
        }

        private bool cursorStateSaved;
        private bool previousCursorVisible;
        private CursorLockMode previousCursorLockState;

        private void SaveCursorState()
        {
            if (cursorStateSaved)
                return;

            previousCursorVisible = Cursor.visible;
            previousCursorLockState = Cursor.lockState;
            cursorStateSaved = true;
        }

        private void RestoreCursorState()
        {
            if (!cursorStateSaved)
                return;

            Cursor.visible = previousCursorVisible;
            Cursor.lockState = previousCursorLockState;
            cursorStateSaved = false;
        }

        // ============================================================
        // PATCH ACCESSORS
        // ============================================================

        private bool RuntimeLicenseAuthorized
        {
            get
            {
                if (authorization == null || !authorization.HasValidNickname)
                {
                    authorization?.EnforceNicknameBlock("runtime_license_missing_nickname");
                    return false;
                }

                return authorization.IsAuthorized;
            }
        }

        // Per-group SCC capability. IsAuthorized already requires the SCC Core grant
        // and the mandatory loader nickname; each feature family additionally asks for
        // its own group at the helper level, so an admin ban can deny one family and
        // patching a single getter is not enough.
        private bool RuntimeGroupAuthorized(SccGroup group)
        {
            if (authorization == null || !authorization.HasValidNickname)
            {
                authorization?.EnforceNicknameBlock("group_missing_nickname");
                return false;
            }

            return authorization.IsAuthorized &&
                   Sentinel_Cicada_Cerbe.SCC.GroupAllowed(group);
        }

        public bool InvincibleEnabled => RuntimeGroupAuthorized(SccGroup.Player) && invincible;
        public bool InfiniteStaminaEnabled => RuntimeGroupAuthorized(SccGroup.Player) && infiniteStamina;
        public bool InfiniteJumpsEnabled => RuntimeGroupAuthorized(SccGroup.Player) && infiniteJumps;
        public bool AntiKnockbackEnabled => RuntimeGroupAuthorized(SccGroup.Player) && antiKnockback;
        public bool NoTumbleEnabled => RuntimeGroupAuthorized(SccGroup.Player) && noTumble;
        public bool NoFallDamageEnabled => RuntimeGroupAuthorized(SccGroup.Player) && noFallDamage;
        public float WalkSpeedMultiplier => RuntimeGroupAuthorized(SccGroup.Player) ? walkSpeedMultiplier : 1f;
        public float CrouchSpeedMultiplier => RuntimeGroupAuthorized(SccGroup.Player) ? crouchSpeedMultiplier : 1f;
        public float SprintSpeedMultiplier => RuntimeGroupAuthorized(SccGroup.Player) ? sprintSpeedMultiplier : 1f;
        public float JumpForceMultiplier => RuntimeGroupAuthorized(SccGroup.Player) ? jumpForceMultiplier : 1f;
        public float GravityMultiplier => RuntimeGroupAuthorized(SccGroup.Player) ? gravityMultiplier : 1f;
        public bool UnlimitedGrabDistanceEnabled => RuntimeGroupAuthorized(SccGroup.Player) && unlimitedGrabDistance;
        public bool UnlimitedCosmeticBoxesEnabled => RuntimeGroupAuthorized(SccGroup.World) && unlimitedCosmeticBoxes;
        public bool HighStrengthEnabled => RuntimeGroupAuthorized(SccGroup.Player) && highStrength;
        public bool NoOverloadEnabled => RuntimeGroupAuthorized(SccGroup.Player) && noOverload;
        public bool EnemyNoHoldTimeEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && enemyNoHoldTime;
        public bool EnemyNoAggroEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && enemyNoAggro;
        public bool InfiniteDeadHeadBatteryEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && infiniteDeadHeadBattery;
        public bool BetterVisionEnabled => RuntimeGroupAuthorized(SccGroup.Visuals) && betterVision;
        public bool MaxWeaponBatteryEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && maxWeaponBattery;
        public bool WeaponLaserEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && weaponLaser;
        public bool GunRapidFireEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunRapidFire;
        public float GunRapidFireCooldown => Mathf.Clamp(gunRapidFireCooldown, 0.001f, 0.1f);
        public bool GunHoldFireEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunHoldFire && gunRapidFire && !menuTargetVisible;
        public bool GunExtraBulletsEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunExtraBullets;
        public int GunBulletCount => Mathf.Clamp(gunBulletCount, 1, 10);
        public bool GunSilentShotsEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunSilentShots;
        public bool GunNoMisfireEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunNoMisfire;
        public bool GunNoRecoilEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunNoRecoil;
        public bool GunNoEffectsEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && gunNoEffects;
        public bool FlashlightCrawlEnabled => RuntimeGroupAuthorized(SccGroup.Player) && flashlightCrawl;
        // "Works While Crawling" gear settings, read by the flashlight patch:
        // which movement states keep the light on and whether the vanilla
        // low-battery flicker is left alone.
        public bool FlashlightKeepCrouchEnabled => RuntimeGroupAuthorized(SccGroup.Player) && flashlightKeepCrouch;
        public bool FlashlightKeepCrawlEnabled => RuntimeGroupAuthorized(SccGroup.Player) && flashlightKeepCrawl;
        public bool FlashlightKeepFallEnabled => RuntimeGroupAuthorized(SccGroup.Player) && flashlightKeepFall;
        public bool FlashlightKeepSlideEnabled => RuntimeGroupAuthorized(SccGroup.Player) && flashlightKeepSlide;

        // Session Plaque "Deaths" counter: called from the player death patch
        // whenever the local player actually dies (not when Immortality skips it).
        internal void NotifyLocalPlayerDeath()
        {
            sessionDeaths++;
        }
        public bool ValuableNoDamageEnabled => RuntimeGroupAuthorized(SccGroup.World) && valuableNoDamage;
        public bool MapFilterEnabled => RuntimeGroupAuthorized(SccGroup.World) && mapFilterEnabled;
        public bool HostOrSoloCached => cachedHostOrSolo;
        public PlayerAvatar LocalPlayer => localPlayer;
        public bool FreeShopEnabled => RuntimeGroupAuthorized(SccGroup.World) && freeShop;
        public bool ShopPurchaseWithoutFundsEnabled => RuntimeGroupAuthorized(SccGroup.World) && shopBuyWithoutFunds;
        public bool FastTokenSpendEnabled => RuntimeGroupAuthorized(SccGroup.World) && fastTokenSpend;
        public bool DamageMultiplierEnabled => RuntimeGroupAuthorized(SccGroup.Combat) && damageMultiplierEnabled;
        public float DamageMultiplierValue => RuntimeGroupAuthorized(SccGroup.Combat) ? damageMultiplierValue : 1f;

        public bool IsLocalPlayerController(PlayerController controller)
        {
            if (controller == null)
                return false;

            try
            {
                return
                    PlayerController.instance == controller ||
                    (
                        localPlayer != null &&
                        controller.GetComponentInParent<PlayerAvatar>() ==
                        localPlayer
                    );
            }
            catch
            {
                return PlayerController.instance == controller;
            }
        }

        public bool IsMapBanned(int index)
        {
            return
                RuntimeGroupAuthorized(SccGroup.World) &&
                mapFilterEnabled &&
                bannedMapIndexes.Contains(index);
        }

        // ============================================================
        // GUI STYLES
        // ============================================================

        private void EnsureStyles()
        {
            if (stylesInitialized)
                return;

            UIThemeStyleRender.EnsureInitialized();
            EnsureCustomCursor();

            modernWindowStyle = new GUIStyle(UIThemeStyleRender.Window())
            {
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };

            // Every colour comes from the active scheme (Frost / Mono / Violet). Surfaces are
            // created at a size derived from their corner radius, so DrawRoundedSurface can
            // 9-slice them and the corners stay perfectly round at any control size.
            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;
            Color white = Color.white;

            windowBackground = CreateSurface(
                RadiusWindow, pal.WindowA, BlendEdge(pal.WindowA, pal.Keyline, 0.22f));

            // Liquid Glass: every surface inside the window is the same translucent
            // light layer, so cards, toggles, fields and buttons share one material
            // and differ only in strength (rest < hover < active).
            panelBackground = CreateGlass(RadiusCard, 0.050f, 0.11f);
            panelHoverBackground = CreateGlass(RadiusCard, 0.080f, 0.18f);
            fieldBackground = CreateGlass(RadiusControl, 0.045f, 0.10f);
            fieldFocusBackground = CreateGlass(RadiusControl, 0.100f, 0.28f);
            buttonBackground = CreateGlass(RadiusControl, 0.070f, 0.13f);
            buttonHoverBackground = CreateGlass(RadiusControl, 0.120f, 0.22f);
            buttonActiveBackground = CreateGlass(RadiusControl, 0.170f, 0.32f);
            toggleBackground = CreateGlass(RadiusControl, 0.055f, 0.11f);
            toggleOnBackground = CreateGlass(RadiusControl, 0.120f, 0.24f);
            statusBackground = CreateGlass(RadiusControl, 0.050f, 0.10f);

            // Tooltips, toasts and HUD plates float over arbitrary content and
            // therefore keep a denser smoked glass to stay readable.
            Color popupFill = new Color(pal.WindowA.r, pal.WindowA.g, pal.WindowA.b, 0.90f);
            popupBackground = CreateSurface(
                RadiusCard, popupFill, BlendEdge(popupFill, white, 0.16f));

            // Switch track: 28x14 at radius 7 maps 1:1 onto the 34x14 track (nine-slice cap 7).
            toggleTrackOffBackground = UIThemeStyleRender.CreateRoundedTexture(
                28, 14, 7, GlassColor(0.170f), GlassColor(0.220f));
            toggleTrackOnBackground = UIThemeStyleRender.CreateRoundedTexture(
                28, 14, 7, pal.SwitchOn, pal.SwitchOn);
            toggleThumbBackground = UIThemeStyleRender.CreateRoundedTexture(
                24, 24, 12, pal.SwitchKnob, pal.SwitchKnob);
            toggleThumbOnBackground = UIThemeStyleRender.CreateRoundedTexture(
                24, 24, 12, pal.SwitchKnobOn, pal.SwitchKnobOn);

            sliderTrack = UIThemeStyleRender.CreateRoundedTexture(
                256, 32, 16, GlassColor(0.160f), GlassColor(0.200f));
            // A dedicated layered thumb gives the small slider handles a crisp
            // silhouette, inner ring and subtle highlights instead of a flat dot.
            sliderThumb = UIThemeStyleRender.CreateDetailedSliderThumbTexture(
                pal.Accent, 0f);
            sliderThumbHover = UIThemeStyleRender.CreateDetailedSliderThumbTexture(
                pal.AccentGlow, 0.35f);
            sliderThumbActive = UIThemeStyleRender.CreateDetailedSliderThumbTexture(
                pal.AccentActive, 0.75f);

            // Shared rounded fill/ring surfaces and scheme chips (SidebarRail.cs).
            EnsureRailResources();

            // Draw the window background manually in MainWindow so the Settings
            // slider can actually control its opacity.
            modernWindowStyle.normal.background = null;
            modernWindowStyle.hover.background = null;
            modernWindowStyle.active.background = null;
            modernWindowStyle.focused.background = null;

            modernFieldStyle = new GUIStyle(GUI.skin.textField)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 11,
                border = new RectOffset(8, 8, 8, 8),
                padding = new RectOffset(9, 9, 2, 2),
                margin = new RectOffset(0, 0, 0, 0),
                normal = { textColor = UIThemeStyleRender.TextHeader, background = fieldBackground },
                hover = { textColor = UIThemeStyleRender.TextHeader, background = fieldFocusBackground },
                focused = { textColor = UIThemeStyleRender.TextHeader, background = fieldFocusBackground },
                active = { textColor = UIThemeStyleRender.TextHeader, background = fieldFocusBackground }
            };

            modernSliderStyle = new GUIStyle(GUI.skin.horizontalSlider)
            {
                fixedHeight = 8f,
                margin = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(0, 0, 0, 0)
            };

            modernSliderStyle.normal.background = sliderTrack;
            modernSliderStyle.hover.background = sliderTrack;
            modernSliderStyle.active.background = sliderTrack;
            modernSliderStyle.focused.background = sliderTrack;

            modernSliderThumbStyle = new GUIStyle(GUI.skin.horizontalSliderThumb)
            {
                // Slightly larger than the old dot so the rim and highlight survive
                // downsampling and stay legible in Movement and every other tab.
                fixedWidth = 18f,
                fixedHeight = 18f,
                margin = new RectOffset(0, 0, -5, 0),
                padding = new RectOffset(0, 0, 0, 0),
                stretchWidth = false,
                stretchHeight = false
            };

            modernSliderThumbStyle.normal.background = sliderThumb;
            modernSliderThumbStyle.hover.background = sliderThumbHover;
            modernSliderThumbStyle.active.background = sliderThumbActive;
            modernSliderThumbStyle.focused.background = sliderThumbHover;

            brandStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            brandStyle.normal.textColor = UIThemeStyleRender.TextHeader;
            brandStyle.richText = true;

            keyStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 9,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            keyStyle.normal.textColor = UIThemeStyleRender.TextMuted;

            watermarkLiveStyle = new GUIStyle(keyStyle)
            {
                alignment = TextAnchor.MiddleRight,
                fontSize = 7
            };
            watermarkLiveStyle.normal.textColor = UIThemeStyleRender.TextMuted;

            watermarkIconStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 7,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            watermarkIconStyle.normal.textColor = Color.white;

            watermarkBrandStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 9,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            watermarkBrandStyle.normal.textColor = Color.white;

            watermarkRepoStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 8,
                fontStyle = FontStyle.Normal,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            watermarkRepoStyle.normal.textColor = Color.white;

            buttonStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(8, 8, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                wordWrap = false,
                clipping = TextClipping.Clip
            };
            buttonStyle.normal.textColor = UIThemeStyleRender.TextHeader;

            versionStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 8,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            versionStyle.normal.textColor = UIThemeStyleRender.TextMuted;

            featureStatusStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 9,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            featureStatusStyle.normal.textColor = UIThemeStyleRender.TextMuted;

            sliderValueStyle = new GUIStyle(featureStatusStyle)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 9,
                fontStyle = FontStyle.Bold
            };
            sliderValueStyle.normal.textColor = UIThemeStyleRender.TextHeader;

            bodyStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 11,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            bodyStyle.normal.textColor = UIThemeStyleRender.TextMuted;

            sectionStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 9,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            sectionStyle.normal.textColor = UIThemeStyleRender.Accent;

            expiryStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 10,
                fontStyle = FontStyle.Normal,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Clip
            };
            expiryStyle.normal.textColor = pal.ExpiryText;

            sidebarStyle = CreateSidebarStyle(null);
            sidebarSelectedStyle = CreateSidebarStyle(null);

            categorySelfIcon = CreateCategoryIconTexture(0);
            categoryPlayersIcon = CreateCategoryIconTexture(1);
            categoryVisualIcon = CreateCategoryIconTexture(2);
            categoryWorldIcon = CreateCategoryIconTexture(3);
            categoryMiscIcon = CreateCategoryIconTexture(4);

            selfCardBackground = panelBackground;

            EnsureEspLabelStyle(false);
            EnsureEspItemLabelStyle(false);

            // ESP label plates follow the scheme too (ESPStyle is shared by the ESP overlays).
            ESPStyle.Panel = new Color(pal.WindowB.r, pal.WindowB.g, pal.WindowB.b, 1f);
            ESPStyle.Text = pal.TextHeader;

            builtThemeVersion = UIThemeStyleRender.ThemeVersion;
            stylesInitialized = true;
        }

        // White glass with a light scheme tint (Mono stays neutral: its accent is white).
        private static Color GlassColor(float alpha)
        {
            Color c = Color.Lerp(Color.white, UIThemeStyleRender.Palette.Accent, 0.25f);
            c.a = alpha;
            return c;
        }

        private static Texture2D CreateGlass(float radius, float fillAlpha, float edgeAlpha)
        {
            return CreateSurface(radius, GlassColor(fillAlpha), GlassColor(edgeAlpha));
        }

        private GUIStyle CreateSidebarStyle(Texture2D background)
        {
            GUIStyle style = new GUIStyle(GUI.skin.button)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 6, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                fixedHeight = 25f
            };

            style.normal.background = background;
            style.hover.background = background;
            style.active.background = background;
            style.focused.background = background;

            style.normal.textColor = UIThemeStyleRender.TextMuted;
            style.hover.textColor = UIThemeStyleRender.TextHeader;
            style.active.textColor = UIThemeStyleRender.TextHeader;
            style.focused.textColor = UIThemeStyleRender.TextHeader;

            return style;
        }

        private void EnsureEspLabelStyle(bool forceRebuild)
        {
            if (!forceRebuild &&
                espLabelStyle != null &&
                espLabelStyle.fontSize == EspLabelFontSize)
            {
                return;
            }

            espLabelStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = EspLabelFontSize,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                wordWrap = false
            };

            espLabelStyle.normal.textColor = Color.white;
        }

        private void EnsureEspItemLabelStyle(bool forceRebuild)
        {
            if (!forceRebuild &&
                espItemLabelStyle != null &&
                espItemLabelStyle.fontSize == espItemFontSize)
            {
                return;
            }

            espItemLabelStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = espItemFontSize,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                wordWrap = false
            };

            espItemLabelStyle.normal.textColor = Color.white;
        }

        // ============================================================
        // WORLD MASS ACTION
        // ============================================================
        // В MainController (partial)
        public bool MenuInputBlocked => showMenu || menuTargetVisible;
        private void RemoveAllLoot()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Loot removal is available only in host/solo.";
                return;
            }

            GameObject[] taggedItems;
            try
            {
                taggedItems = GameObject.FindGameObjectsWithTag("Phys Grab Object");
            }
            catch
            {
                featureStatus = "Tag 'Phys Grab Object' not found.";
                return;
            }

            HashSet<PhysGrabObject> uniqueObjects =
                new HashSet<PhysGrabObject>();

            for (int i = 0; i < taggedItems.Length; i++)
            {
                GameObject root = taggedItems[i];
                if (root == null || !root.activeInHierarchy)
                    continue;

                if (root.GetComponentInParent<PlayerAvatar>() != null)
                    continue;

                if (root.GetComponentInParent<EnemyParent>() != null)
                    continue;

                PhysGrabObject phys = root.GetComponent<PhysGrabObject>();
                if (phys == null)
                    phys = root.GetComponentInChildren<PhysGrabObject>(true);
                if (phys == null)
                    continue;

                uniqueObjects.Add(phys);
            }

            int removed = 0;

            foreach (PhysGrabObject phys in uniqueObjects)
            {
                if (phys == null)
                    continue;

                try
                {
                    phys.DestroyPhysGrabObject();
                    removed++;
                }
                catch { }
            }

            featureStatus = "Loot removed: " + removed + ".";
        }

    }
}