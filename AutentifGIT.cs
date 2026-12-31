using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Insightware.Styles;
using RepoInsighware;
using RepoInsighware.Design;
using S = Sentinel_Cicada_Cerbe.SCC;
using C = Sentinel_Cicada_Cerbe.SccCheckpointState;
using G = Sentinel_Cicada_Cerbe.SccFeatureGroup;

namespace Insightware
{
    /// <summary>
    /// Insightware license runtime v4 (lifetime + timed keys, HWID binding, GitHub storage).
    ///
    /// GitHub layout
    ///   LICENSE repo  (public, written ONLY by the admin panel)
    ///       registry.dat : signed (RSA-2048 / SHA-256) list of key records.
    ///                      Only SHA-256 hashes of keys are stored, never the keys.
    ///           IWREG|2|SEQ|UPDATED_UNIX
    ///           R|ID|MODE|DURATION_SEC|FIXED_UNIX|FLAGS|CREATED_UNIX|PREFIX
    ///           #SIG|base64
    ///       MODE  L = lifetime
    ///             D = timed, the countdown STARTS AT FIRST ACTIVATION
    ///                 (FIXED_UNIX, if > 0, is an "activate before" deadline)
    ///             F = timed, absolute expiry FIXED_UNIX
    ///       FLAGS R = revoked, - = normal
    ///   BINDINGS repo (public, the only repo the embedded token can write)
    ///       b/BID.txt : IWB1|HWID_HASH|ACTIVATED_UNIX   (one file per key)
    ///       scc_bans.dat : SCC admin ban list, signed with this same RSA key (PAN1/daw4e)
    ///           IWBANS|2|SEQ|UPDATED_UNIX ; B|MATCH|LIC|MASK|REASON|CREATED|BANID ; #SIG|base64
    ///           SCC denies the MASK feature groups (0 = all) for matched devices/licenses.
    ///
    /// Why this is safer than a shared licenses.txt:
    ///   * Creating a binding file is atomic: the first device wins, a second
    ///     one gets HTTP 422. No SHA races, no rewriting a shared file.
    ///   * Duration, expiry, revocation live in the SIGNED registry. The token
    ///     inside the DLL cannot forge or extend a license, it can only create
    ///     binding files.
    ///   * "Now" comes from GitHub's HTTP Date header, not from the PC clock,
    ///     and a rollback guard + replay guard (SEQ) protect the offline cache.
    ///   * Temporary GitHub outages no longer log people out: a verified
    ///     license keeps working for OFFLINE_GRACE_HOURS.
    ///
    /// Public API is unchanged: Attach, Initialize, IsAuthorized, LicenseKey,
    /// LicenseExpiresAtUtc, GetExpiryLabel, GetMaskedLicense.
    /// </summary>
    public sealed class AutentifGIT : MonoBehaviour
    {
        // ------------------------------------------------------------
        // CONFIGURATION
        // ------------------------------------------------------------
        private const string GITHUB_OWNER = "insert-T";
        private const string LICENSE_REPO = "Insightware-License";
        private const string BINDINGS_REPO = "Insightware-Bindings";
        private const string BRANCH = "main";
        private const string REGISTRY_PATH = "registry.dat";
        private const string BANS_PATH = "scc_bans.dat";
        private const string BINDINGS_DIR = "b";

        // Handoff file written by the Windows WPF loader next to the game exe:
        // it carries the key typed into the loader so the game activates without
        // its own key window. The mod still verifies online as usual (and binds
        // HWID with its own token); the file is deleted once the license is stored.
        private const string HANDOFF_FILE = ".insightware_handoff.dat";

        // Paste both values from PAN1 > Setup > "Client constants".
        private static readonly string REGISTRY_PUBLIC_MODULUS = "2fGaQj1nGC+lxvMK3ZwQdiWrpdTEeivyKaRUGyps/odErqpDNB0CZg5lo0N1k9i1ePZFa9msIMKu/BnI6QFl/CkmchZwp3akwi53qlBpjOT+9ZsORJNUW9m19Y1j42At69yuC952A0Vt/TwGzh23epd2gA4UxrAdbsOVbfUKWIH7UDNMyNIW7CFqCDgnlVVpjfioxrxyU2Sol4vd1KjJ6Rfk3fSNK7UC7lDffaIGjG3eDzxFSROZFMI4q+drkFuDOxoHsksWJMhCzVCjnfLKpITWrmK5v9IKmUnsQOyyqwQSfDptDV27Q4H3h+kIEUPRu0yCqv7L0XsC5gSqMNLHRw==";
        private static readonly string REGISTRY_PUBLIC_EXPONENT = "AQAB";

        // Optional. Packed (IWENC1) FINE-GRAINED token with Contents read/write on
        // Insightware-Bindings ONLY. Empty = manual activation: the player sends
        // the HWID shown in the window and you bind it in PAN1.
        private static readonly string BLOB = "IWENC1:AXXNmoKBpg9USEp5TO0u/RzxoXaMGFWw9/LkOAo3AvUXT8rDeQSnTrRmIMnGN3Lv7idVFbyWzUNarnO6bHHdkKlXHC/yaoa9ntw7k4Lb4OSbBAMkz4YpvDNw482bNvQaDfOnUAQuUaBBlwLN+/jetrwtLCkjEyK3MAGAyk3TUGN5z8bpgj3gLEFm0ZYzlUV8FQ==";

        private const string CREDENTIAL_SEED_A = "Insightware";
        private const string CREDENTIAL_SEED_B = "LicenseRuntime";
        private const string CREDENTIAL_SEED_C = "2026-v1";

        private const string PREFS_KEY = "Insightware.Authorization.License.v4";
        private const string OLD_PREFS_V3 = "Insightware.Authorization.License.v3";
        private const string OLD_PREFS_V2 = "Insightware.Authorization.License.v2";

        private const int PBKDF2_ITERATIONS = 120000;
        private const int REQUEST_TIMEOUT_MS = 15000;
        private const float RECHECK_SECONDS = 180f;         // revocation poll (with jitter)
        private const long OFFLINE_GRACE_SECONDS = 72L * 3600L;
        // Returning users whose license was verified within this window open instantly
        // (provisional CP08 grant) while the online verdict runs in the background.
        private const long FAST_LOCAL_MAX_AGE_SECONDS = 24L * 3600L;
        private const long CLOCK_TOLERANCE_SECONDS = 600L;
        private const long PERSIST_INTERVAL_SECONDS = 3600L;
        private const long MAX_UNIX = 253402300799L;

        private static readonly byte[] STORAGE_SALT =
        {
            0x49, 0x57, 0x2A, 0x91, 0x17, 0x5C, 0xD3, 0x68, 0xA4, 0x20, 0x7E, 0xB1, 0x0F, 0x4A, 0xCC, 0x35,
            0x61, 0xD8, 0x2B, 0x90, 0xEE, 0x14, 0x73, 0x5A, 0xC7, 0x31, 0x8D, 0x46, 0xB0, 0x29, 0xFA, 0x63
        };

        // ------------------------------------------------------------
        // PUBLIC STATE
        // ------------------------------------------------------------
        public const int MAX_NICKNAME_LENGTH = 24;
        public const int UID_LENGTH = 10;

        private bool _authorized;
        private bool _nicknameValid;
        private bool nicknameBlockActive;
        private bool nicknameBlockLogged;
        private bool bootCompleted;

        // A license verdict alone is not enough: SCC must also have latched a grant
        // (CP07 with the full CP03-CP06 chain, or CP08 offline grace), no signed
        // admin ban may deny the Core group, and the mandatory loader nickname must
        // be present. The host re-checks SCC per feature group at its logic tick,
        // UI switch and patch helpers, so patching this getter alone no longer
        // unlocks the menu features.
        public bool IsAuthorized
        {
            get { return _authorized && HasValidNickname && S.GroupAllowed(G.Core); }
            private set { _authorized = value; }
        }
        public string UserNickname { get; private set; } = "";
        public string UserUid { get; private set; } = "";
        public bool HasValidUid { get { return IsValidUid(UserUid); } }
        public bool HasValidNickname
        {
            get { return !nicknameBlockActive && _nicknameValid && !string.IsNullOrEmpty(UserNickname); }
        }
        public bool IsNicknameBlocked { get { return nicknameBlockActive; } }
        public string LicenseKey { get; private set; } = "";
        /// <summary>Unix seconds (UTC). 0 = lifetime.</summary>
        public long LicenseExpiresAtUtc { get; private set; }
        public bool IsLifetime { get { return IsAuthorized && LicenseExpiresAtUtc <= 0L; } }
        public bool IsOfflineSession { get; private set; }
        public string HardwareId { get { return hwid ?? ""; } }

        // ------------------------------------------------------------
        // PRIVATE STATE
        // ------------------------------------------------------------
        private static string hwid;          // new binding hash (main-thread computed)
        private static string legacyHwid;    // pre-v4 binding hash, still accepted
        private static byte[] storageEncKey, storageMacKey;
        private static readonly object keyLock = new object();

        private bool initialized, checking, showWindow;
        private bool sccScheduleStarted;
        private bool _banFreshPass;
        private bool expiryRecheckDone;
        private volatile bool cryptoReady;
        private string licenseInput = "", statusMessage = "";
        private bool statusError;
        private Rect windowRect = new Rect(0f, 0f, 450f, 318f);

        // trusted clock
        private bool anchorSet;
        private long anchorServerUnix;
        private float anchorRealtime;

        // persisted snapshot
        private long pLastVerified, pLastSeen, pSeq, pExpiry = -1L;
        private string pKey = "";
        private string pNick = "";
        private string pUid = "";

        private string cachedLabel = "";
        private string identityLabel = "";
        private float labelRefreshAt;

        private enum Verdict { Valid, Invalid, Network }

        private sealed class Outcome
        {
            public volatile bool Done;
            public Verdict Verdict = Verdict.Network;
            public string Message = "";
            public long ExpiresAt, ServerNow, ActivatedAt, Seq;
        }

        private sealed class Http
        {
            public int Status;
            public string Text = "";
            public string Error;
            public long ServerUnix;
        }

        private sealed class Record
        {
            public string Mode = "L";
            public long Duration, Fixed, Created;
            public bool Revoked;
        }

        private sealed class Binding
        {
            public string Hwid = "";
            public long At;
        }

        // ============================================================
        // LIFECYCLE
        // ============================================================
        public static AutentifGIT Attach(GameObject host)
        {
            if (host == null) throw new ArgumentNullException("host");
            AutentifGIT existing = host.GetComponent<AutentifGIT>();
            return existing != null ? existing : host.AddComponent<AutentifGIT>();
        }

        public void Initialize()
        {
            if (initialized) return;
            initialized = true;
            CenterWindow();

            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            ServicePointManager.Expect100Continue = false;
            try { ServicePointManager.DefaultConnectionLimit = 8; } catch { }

            // Unity APIs (SystemInfo) must be touched on the main thread.
            if (string.IsNullOrEmpty(hwid))
            {
                hwid = Sha256Hex("Insightware|HWID4|" + ReadHardwareFingerprint());
                legacyHwid = Sha256Hex("Insightware|HWID|" + ReadLegacyHardwareId());
            }

            // Start the local SCC session context. SCC stores only derived references.
            try { S.B("InsightwareSN", hwid); }
            catch (Exception ex) { Debug.LogWarning("[SCC] Session initialization failed: " + ex.Message); }

            // The SCC ban list (scc_bans.dat) is signed with the same PAN1 key as registry.dat.
            try
            {
                if (PublicKeyConfigured())
                    S.SetTrustedKey(REGISTRY_PUBLIC_MODULUS, REGISTRY_PUBLIC_EXPONENT);
            }
            catch { }

            // Report context for SCC assessments (main thread: SystemInfo/Application).
            try
            {
                S.Info("os", SystemInfo.operatingSystem);
                S.Info("unity", Application.unityVersion);
                S.Info("model", SystemInfo.deviceModel);
                S.Info("cpu", SystemInfo.processorType);
                S.Info("ram", SystemInfo.systemMemorySize + "MB");
            }
            catch { }

            // PBKDF2 is expensive: derive local-storage keys off the game thread.
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { DeriveStorageKeys(); } catch (Exception ex) { Debug.LogWarning("[Insightware/Auth] crypto warm-up: " + ex.Message); }
                cryptoReady = true;
            });

            StartCoroutine(Boot());
        }

        private IEnumerator Boot()
        {
            while (!cryptoReady) yield return null;

            PlayerPrefs.DeleteKey(OLD_PREFS_V3);
            PlayerPrefs.DeleteKey(OLD_PREFS_V2);

            string saved = LoadStored();
            string handoffKey, handoffNick, handoffUid;
            ReadHandoff(out handoffKey, out handoffNick, out handoffUid);

            string activeNick = pNick;
            string activeUid = pUid;
            if (!string.IsNullOrEmpty(handoffKey))
            {
                if (string.Equals(handoffKey, saved, StringComparison.Ordinal))
                {
                    if (IsValidNickname(handoffNick))
                        activeNick = handoffNick;
                    if (IsValidUid(handoffUid))
                        activeUid = handoffUid;
                }
                else
                {
                    saved = handoffKey;
                    activeNick = handoffNick;
                    activeUid = handoffUid;
                    pKey = ""; pExpiry = -1L; pLastVerified = 0L; pSeq = 0L; pNick = ""; pUid = "";
                }
            }

            if (string.IsNullOrEmpty(saved))
            {
                bootCompleted = true;
                EngageCicadaNicknameBlock("boot_no_license", false);
                ShowWindow("Launch via Insightware Loader and enter your nickname and license key.", false);
                StartCoroutine(RecheckLoop());
                StartCoroutine(BanPollLoop());
                StartSccSchedule();
                yield break;
            }

            // Mandatory loader nickname check: if no valid nickname was passed from
            // the loader (or persisted in encrypted storage), activate Cicada
            // block-only protection without issuing a ban.
            if (!IsValidNickname(activeNick))
            {
                bootCompleted = true;
                EngageCicadaNicknameBlock("boot_missing_nickname", true);
                StartCoroutine(RecheckLoop());
                StartCoroutine(BanPollLoop());
                StartSccSchedule();
                yield break;
            }

            checking = true;
            SetStatus("Checking saved license...", false);
            // Fast path: a recently verified local license opens now (provisional CP08);
            // the online verdict below still runs and revokes the session if it fails.
            bool provisional = TryProvisionalGrant(saved, activeNick, activeUid);
            Outcome o = null;
            yield return StartCoroutine(RunVerify(saved, activeNick, activeUid, delegate (Outcome r) { o = r; }));
            checking = false;

            if (o.Verdict == Verdict.Valid) Accept(saved, activeNick, activeUid, o);
            else if (o.Verdict == Verdict.Invalid)
            {
                try { S.NoteInvalidAttempt(); } catch { }
                ClearStored();
                ShowWindow(o.Message, true);
            }
            else if (!provisional && !TryOfflineGrace(saved, activeNick, activeUid, o.Message))
            {
                ShowWindow("Could not verify the license online. " + Short(o.Message), true);
            }
            else if (provisional && !InsideGrace())
            {
                ShowWindow("Could not verify the license online. " + Short(o.Message), true);
            }

            bootCompleted = true;
            StartCoroutine(RecheckLoop());
            StartCoroutine(BanPollLoop());
            StartSccSchedule();
        }

        // Start the SCC assessments only after Boot has completed its initial setup.
        private void StartSccSchedule()
        {
            if (sccScheduleStarted)
                return;

            sccScheduleStarted = true;

            try
            {
                S.T();
                StartCoroutine(SccScheduleRoutine());
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SCC] Schedule initialization failed: " + ex.Message);
            }
        }

        // SCC owns the deadlines; this Unity coroutine only polls on the main thread
        // so Unity logging is never called from a worker thread.
        private IEnumerator SccScheduleRoutine()
        {
            WaitForSecondsRealtime wait = new WaitForSecondsRealtime(0.25f);

            while (!S.Z())
            {
                yield return wait;

                string report = S.U();
                if (!string.IsNullOrEmpty(report))
                    Debug.Log(report);
            }
        }

        private IEnumerator RecheckLoop()
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(RECHECK_SECONDS * (0.8f + UnityEngine.Random.value * 0.5f));
                if (!IsAuthorized || checking || string.IsNullOrEmpty(LicenseKey)) continue;

                if (!HasValidNickname)
                {
                    EngageCicadaNicknameBlock("recheck_missing_nickname", true);
                    continue;
                }

                checking = true;
                string key = LicenseKey;
                string nick = UserNickname;
                string uid = UserUid;
                Outcome o = null;
                yield return StartCoroutine(RunVerify(key, nick, uid, delegate (Outcome r) { o = r; }));
                checking = false;

                if (o.Verdict == Verdict.Valid) { Accept(key, nick, uid, o); continue; }

                if (o.Verdict == Verdict.Invalid)
                {
                    try { S.NoteInvalidAttempt(); } catch { }
                    Debug.LogWarning("[Insightware/Auth] License rejected: " + o.Message);
                    ClearStored();
                    ShowWindow(o.Message, true);
                    continue;
                }

                // Network problem: keep running inside the offline grace window.
                if (!InsideGrace())
                    ShowWindow("License could not be re-verified for a long time. Connect to the internet.", true);
            }
        }

        private void Update()
        {
            // Anti-bypass guard: if authorization is claimed or SCC holds a grant
            // while the mandatory loader nickname is missing, activate Cicada
            // block-only mode (revoke all groups, do NOT ban).
            if ((_authorized || S.GroupAllowed(G.Core)) && !HasValidNickname)
            {
                EngageCicadaNicknameBlock("runtime_missing_nickname", bootCompleted);
            }

            // SCC Para 1/2 signal: this client currently claims to be authorized.
            try { S.Heartbeat(IsAuthorized); } catch { }

            if (IsAuthorized && Input.GetKeyDown(KeyCode.F9))
            {
                showWindow = !showWindow;
                licenseInput = "";
                statusError = false;
                statusMessage = showWindow ? "Enter a new key. The current key stays active until the new one verifies." : "";
                if (showWindow) CenterWindow();
            }

            // Expiry is enforced every frame against the trusted clock.
            // If the key just reached expiry, run one immediate online re-check first
            // so a live admin extension applies seamlessly without kicking the player out.
            if (IsAuthorized && LicenseExpiresAtUtc > 0L && LicenseExpiresAtUtc <= TrustedNow())
            {
                if (!checking)
                {
                    if (!expiryRecheckDone)
                    {
                        expiryRecheckDone = true;
                        StartCoroutine(ExpiryRecheckRoutine());
                    }
                    else
                    {
                        ClearStored();
                        ShowWindow("This license has expired.", true);
                    }
                }
            }

            UpdateAuthWindowVisuals();
        }

        private IEnumerator ExpiryRecheckRoutine()
        {
            if (checking || string.IsNullOrEmpty(LicenseKey))
                yield break;

            checking = true;
            string key = LicenseKey;
            string nick = UserNickname;
            string uid = UserUid;
            Outcome o = null;
            yield return StartCoroutine(RunVerify(key, nick, uid, delegate (Outcome r) { o = r; }));
            checking = false;

            if (o != null && o.Verdict == Verdict.Valid)
            {
                Accept(key, nick, uid, o);
                yield break;
            }

            ClearStored();
            ShowWindow(o != null && !string.IsNullOrEmpty(o.Message) ? o.Message : "This license has expired.", true);
        }

        // ============================================================
        // TRUSTED TIME
        // ============================================================
        private static long LocalUnix()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private long TrustedNow()
        {
            if (anchorSet)
                return anchorServerUnix + (long)(Time.realtimeSinceStartup - anchorRealtime);
            return Math.Max(LocalUnix(), pLastSeen);
        }

        private void SetAnchor(long serverUnix)
        {
            anchorSet = true;
            anchorServerUnix = serverUnix;
            anchorRealtime = Time.realtimeSinceStartup;
        }

        // ============================================================
        // NICKNAME VALIDATION & CICADA BLOCK-ONLY PROTECTION (NO BAN)
        // ============================================================
        public static string NormalizeNickname(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            string trimmed = raw.Trim();
            StringBuilder sb = new StringBuilder(trimmed.Length);
            bool prevSpace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (char.IsControl(c) || c == '|')
                    continue;
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                sb.Append(c);
                prevSpace = false;
                if (sb.Length >= MAX_NICKNAME_LENGTH)
                    break;
            }
            return sb.ToString().Trim();
        }

        public static bool IsValidNickname(string raw)
        {
            string nick = NormalizeNickname(raw);
            return nick.Length >= 1 && nick.Length <= MAX_NICKNAME_LENGTH;
        }

        public static string NormalizeUid(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            string upper = raw.Trim().ToUpperInvariant();
            StringBuilder sb = new StringBuilder(UID_LENGTH);
            for (int i = 0; i < upper.Length; i++)
            {
                char ch = upper[i];
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
                {
                    sb.Append(ch);
                    if (sb.Length >= UID_LENGTH)
                        break;
                }
            }
            return sb.ToString();
        }

        public static bool IsValidUid(string raw)
        {
            return NormalizeUid(raw).Length == UID_LENGTH;
        }

        /// <summary>
        /// Called by MainController / feature gates when a missing nickname is detected.
        /// Activates Cicada feature blocking via SCC.Revoke() WITHOUT issuing any ban
        /// or invalid-attempt storm (safe if caused by an error or outdated handoff).
        /// </summary>
        public void EnforceNicknameBlock(string reason)
        {
            if (HasValidNickname)
                return;

            bool bypassClaimed = _authorized || S.GroupAllowed(G.Core);
            if (!bootCompleted && !bypassClaimed)
            {
                // Still finishing Boot(): silently keep SCC revoked without flashing
                // the auth error window prematurely.
                try { S.Revoke(); } catch { }
                _authorized = false;
                return;
            }

            // Already blocked, window visible (or not needed), and no bypass grant active:
            // avoid repeating SCC dictionary writes every frame.
            if (nicknameBlockActive && !bypassClaimed && showWindow)
                return;

            EngageCicadaNicknameBlock(reason, showAuthWindow: !showWindow);
        }

        private void EngageCicadaNicknameBlock(string reason, bool showAuthWindow)
        {
            // Block EVERY feature group through Sentinel Cicada Cerbe by clearing
            // the grant. Deliberately do NOT call NoteInvalidAttempt() or apply any
            // ban so a legitimate error only blocks features and never bans the user.
            try { S.Revoke(); } catch { }
            try
            {
                S.Info("user", "missing");
                S.Info("nick_block", string.IsNullOrEmpty(reason) ? "missing" : reason);
            }
            catch { }

            _authorized = false;
            nicknameBlockActive = true;
            _nicknameValid = false;
            UserNickname = "";
            UserUid = "";
            LicenseKey = "";
            LicenseExpiresAtUtc = 0L;
            IsOfflineSession = false;
            cachedLabel = "";
            identityLabel = "";

            if (!nicknameBlockLogged)
            {
                nicknameBlockLogged = true;
                Debug.LogWarning("[Insightware/Auth] Nickname not detected (" + (reason ?? "missing") +
                                 ") — Cicada block active (all features blocked, no ban). Launch via Insightware Loader and enter your nickname.");
            }

            if (showAuthWindow)
            {
                showWindow = true;
                SetStatus("Nickname not detected from loader. Open Insightware Loader, enter your nickname and license key, then restart the game.", true);
                CenterWindow();
            }
        }

        // ============================================================
        // AUTHORIZATION STATE
        // ============================================================
        private void Accept(string key, string nickname, string uid, Outcome o)
        {
            string cleanNick = NormalizeNickname(nickname);
            if (!IsValidNickname(cleanNick))
            {
                EngageCicadaNicknameBlock("accept_missing_nickname", true);
                return;
            }
            string cleanUid = NormalizeUid(uid);

            SetAnchor(o.ServerNow);
            IsOfflineSession = false;
            UserNickname = cleanNick;
            UserUid = cleanUid;
            _nicknameValid = true;
            nicknameBlockActive = false;
            nicknameBlockLogged = false;
            try
            {
                S.Info("user", cleanNick);
                if (!string.IsNullOrEmpty(cleanUid))
                    S.Info("uid", cleanUid);
            }
            catch { }

            S.P("CP07", C.Passed); // latch the SCC grant before the flag goes live
            IsAuthorized = true;
            LicenseKey = key;
            LicenseExpiresAtUtc = Math.Max(0L, o.ExpiresAt);
            expiryRecheckDone = false;
            showWindow = false;
            statusMessage = "";
            statusError = false;
            cachedLabel = "";
            identityLabel = "";
            labelRefreshAt = 0f;

            bool changed = pKey != key || pNick != cleanNick || pUid != cleanUid ||
                           pExpiry != LicenseExpiresAtUtc || pSeq != o.Seq ||
                           o.ServerNow - pLastVerified >= PERSIST_INTERVAL_SECONDS;
            if (changed && SaveStored(key, LicenseExpiresAtUtc, o.ServerNow, o.ServerNow, o.Seq, cleanNick, cleanUid))
            {
                pKey = key; pNick = cleanNick; pUid = cleanUid; pExpiry = LicenseExpiresAtUtc;
                pLastVerified = o.ServerNow; pLastSeen = o.ServerNow; pSeq = o.Seq;
            }

            // The loader handoff did its job: the license, nickname, and UID are now local.
            DeleteHandoff();

            // If Boot has already completed, report a changed session state immediately.
            if (sccScheduleStarted)
            {
                try
                {
                    string report = S.R();
                    if (!string.IsNullOrEmpty(report)) Debug.Log(report);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[SCC] Summary unavailable: " + ex.Message);
                }
            }
        }

        private bool InsideGrace()
        {
            if (!HasValidNickname) return false;
            if (LocalUnix() + CLOCK_TOLERANCE_SECONDS < pLastSeen) return false; // clock rolled back
            long now = TrustedNow();
            if (LicenseExpiresAtUtc > 0L && LicenseExpiresAtUtc <= now) return false;
            return pLastVerified > 0L && now - pLastVerified <= OFFLINE_GRACE_SECONDS;
        }

        // Instant start for returning users: same checks as the offline grace, but only
        // for licenses verified within FAST_LOCAL_MAX_AGE_SECONDS. The background online
        // verdict in Boot remains authoritative and revokes (ClearStored+ShowWindow).
        private bool TryProvisionalGrant(string key, string nickname, string uid)
        {
            string cleanNick = NormalizeNickname(nickname);
            if (!IsValidNickname(cleanNick))
            {
                EngageCicadaNicknameBlock("provisional_missing_nickname", false);
                return false;
            }
            string cleanUid = NormalizeUid(uid);

            long now = Math.Max(LocalUnix(), pLastSeen);
            bool clockOk = LocalUnix() + CLOCK_TOLERANCE_SECONDS >= pLastSeen;
            bool notExpired = !(pExpiry > 0L && pExpiry <= now);
            bool fresh = pLastVerified > 0L &&
                         now - pLastVerified <= FAST_LOCAL_MAX_AGE_SECONDS &&
                         pLastVerified <= now + CLOCK_TOLERANCE_SECONDS;
            if (!clockOk || !notExpired || !fresh) return false;

            SetAnchor(now);
            IsOfflineSession = true;
            UserNickname = cleanNick;
            UserUid = cleanUid;
            _nicknameValid = true;
            nicknameBlockActive = false;
            try
            {
                S.Info("user", cleanNick);
                if (!string.IsNullOrEmpty(cleanUid))
                    S.Info("uid", cleanUid);
            }
            catch { }

            S.P("CP08", C.Passed);
            LicenseKey = key;
            LicenseExpiresAtUtc = Math.Max(0L, pExpiry);
            IsAuthorized = true;
            showWindow = false;
            return true;
        }

        private bool TryOfflineGrace(string key, string nickname, string uid, string reason)
        {
            string cleanNick = NormalizeNickname(nickname);
            if (!IsValidNickname(cleanNick))
            {
                EngageCicadaNicknameBlock("offline_missing_nickname", true);
                return false;
            }
            string cleanUid = NormalizeUid(uid);

            long now = Math.Max(LocalUnix(), pLastSeen);
            bool clockOk = LocalUnix() + CLOCK_TOLERANCE_SECONDS >= pLastSeen;
            bool notExpired = !(pExpiry > 0L && pExpiry <= now);
            bool fresh = pLastVerified > 0L && now - pLastVerified <= OFFLINE_GRACE_SECONDS;
            if (!clockOk || !notExpired || !fresh) return false;

            SetAnchor(now);
            IsOfflineSession = true;
            UserNickname = cleanNick;
            UserUid = cleanUid;
            _nicknameValid = true;
            nicknameBlockActive = false;
            try
            {
                S.Info("user", cleanNick);
                if (!string.IsNullOrEmpty(cleanUid))
                    S.Info("uid", cleanUid);
            }
            catch { }

            S.P("CP08", C.Passed); // latch the SCC grant before the flag goes live
            IsAuthorized = true;
            LicenseKey = key;
            LicenseExpiresAtUtc = Math.Max(0L, pExpiry);
            showWindow = false;

            if ((pNick != cleanNick || pUid != cleanUid) &&
                SaveStored(key, LicenseExpiresAtUtc, pLastVerified, Math.Max(pLastSeen, now), pSeq, cleanNick, cleanUid))
            {
                pNick = cleanNick;
                pUid = cleanUid;
                DeleteHandoff();
            }

            Debug.LogWarning("[Insightware/Auth] Offline grace session: " + Short(reason));

            // If Boot has already completed, report a changed session state immediately.
            if (sccScheduleStarted)
            {
                try
                {
                    string report = S.R();
                    if (!string.IsNullOrEmpty(report)) Debug.Log(report);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[SCC] Summary unavailable: " + ex.Message);
                }
            }

            return true;
        }

        // ============================================================
        // LOADER HANDOFF (file written by the Windows WPF loader)
        // ============================================================

        private static string HandoffPath()
        {
            try
            {
                // Application.dataPath = <game>/R.E.P.O._Data, so ".." is the game root.
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", HANDOFF_FILE));
            }
            catch
            {
                return "";
            }
        }

        // Reads (but does not consume) the key, mandatory nickname, and 10-char UID written by the loader.
        private static void ReadHandoff(out string key, out string nickname, out string uid)
        {
            key = "";
            nickname = "";
            uid = "";
            try
            {
                string p = HandoffPath();
                if (string.IsNullOrEmpty(p) || !File.Exists(p))
                    return;

                string[] lines = File.ReadAllLines(p);
                if (lines.Length >= 5 && lines[0] == "IWH3")
                {
                    string k = NormalizeKey(Encoding.UTF8.GetString(Convert.FromBase64String(lines[1].Trim())));
                    string n = NormalizeNickname(Encoding.UTF8.GetString(Convert.FromBase64String(lines[2].Trim())));
                    string u = NormalizeUid(Encoding.UTF8.GetString(Convert.FromBase64String(lines[3].Trim())));
                    string check = lines[4].Trim();
                    if (!IsValidFormat(k) || !IsValidNickname(n) || !IsValidUid(u))
                        return;
                    if (!string.Equals(Sha256Hex("IWH3|" + k + "|" + n + "|" + u).Substring(0, 16), check, StringComparison.OrdinalIgnoreCase))
                        return;
                    key = k;
                    nickname = n;
                    uid = u;
                    return;
                }

                // Legacy IWH2 handoff (key + nickname, no UID yet).
                if (lines.Length >= 4 && lines[0] == "IWH2")
                {
                    string k = NormalizeKey(Encoding.UTF8.GetString(Convert.FromBase64String(lines[1].Trim())));
                    string n = NormalizeNickname(Encoding.UTF8.GetString(Convert.FromBase64String(lines[2].Trim())));
                    string check = lines[3].Trim();
                    if (!IsValidFormat(k) || !IsValidNickname(n))
                        return;
                    if (!string.Equals(Sha256Hex("IWH2|" + k + "|" + n).Substring(0, 16), check, StringComparison.OrdinalIgnoreCase))
                        return;
                    key = k;
                    nickname = n;
                    uid = "";
                    return;
                }

                // Legacy IWH1 handoff (key without nickname): return key with empty
                // nickname so Boot() detects the missing nickname and engages the
                // Cicada block-only mode with a clear instruction to update via loader.
                if (lines.Length >= 3 && lines[0] == "IWH1")
                {
                    string k = NormalizeKey(Encoding.UTF8.GetString(Convert.FromBase64String(lines[1].Trim())));
                    string check = lines[2].Trim();
                    if (!IsValidFormat(k))
                        return;
                    if (!string.Equals(Sha256Hex("IWH1|" + k).Substring(0, 16), check, StringComparison.OrdinalIgnoreCase))
                        return;
                    key = k;
                    nickname = "";
                    uid = "";
                }
            }
            catch
            {
                key = "";
                nickname = "";
                uid = "";
            }
        }

        private static void DeleteHandoff()
        {
            try
            {
                string p = HandoffPath();
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                    File.Delete(p);
            }
            catch
            {
                // Never let a handoff problem break the license flow.
            }
        }

        private void ShowWindow(string message, bool isError)
        {
            try { S.Revoke(); } catch { }
            IsAuthorized = false;
            LicenseKey = "";
            LicenseExpiresAtUtc = 0L;
            IsOfflineSession = false;
            showWindow = true;
            SetStatus(message, isError);
            CenterWindow();
        }

        private void SetStatus(string message, bool isError)
        {
            statusMessage = message ?? "";
            statusError = isError;
        }

        private void ClearStored()
        {
            PlayerPrefs.DeleteKey(PREFS_KEY);
            PlayerPrefs.Save();
            pKey = ""; pNick = ""; pUid = ""; pExpiry = -1L; pLastVerified = 0L; pSeq = 0L;
            // pLastSeen is kept in memory so the rollback guard survives a re-login.
            try { S.Revoke(); S.K(""); } catch { }
            DeleteHandoff();
            IsAuthorized = false;
            _nicknameValid = false;
            UserNickname = "";
            UserUid = "";
            LicenseKey = "";
            LicenseExpiresAtUtc = 0L;
            cachedLabel = "";
            identityLabel = "";
        }

        // ============================================================
        // LABELS (header license status plaque)
        // ============================================================
        public string GetExpiryLabel()
        {
            if (!IsAuthorized || !HasValidNickname) return "";

            float t = Time.unscaledTime;
            if (!string.IsNullOrEmpty(cachedLabel) && t < labelRefreshAt) return cachedLabel;

            string offline = IsOfflineSession ? " (offline)" : "";
            string remaining = LicenseExpiresAtUtc <= 0L
                ? "Lifetime"
                : FormatRemainingTime(LicenseExpiresAtUtc - TrustedNow());

            cachedLabel = "User: " + UserNickname + "  Key Valid: " + remaining + offline;
            labelRefreshAt = t + 1f;
            return cachedLabel;
        }

        // Header chip: only the loader's username and the license term, nothing else.
        // No "User:"/"Key Valid:" wording: on a narrow menu the long text wrapped to a
        // second line. The chip is one line, refreshed once a second.
        public string GetIdentityLabel()
        {
            if (!IsAuthorized || !HasValidNickname) return "";

            string nick = UserNickname ?? "";
            if (nick.Length == 0) return "";

            float t = Time.unscaledTime;
            if (!string.IsNullOrEmpty(identityLabel) && t < labelRefreshAt) return identityLabel;

            string remaining = LicenseExpiresAtUtc <= 0L
                ? "Lifetime"
                : FormatRemainingTime(LicenseExpiresAtUtc - TrustedNow());
            string offline = IsOfflineSession ? " (offline)" : "";

            identityLabel = nick + "  " + remaining + offline;
            labelRefreshAt = t + 1f;
            return identityLabel;
        }

        private static string FormatRemainingTime(long secondsLeft)
        {
            if (secondsLeft < 0L) secondsLeft = 0L;

            const long MonthSec = 30L * 86400L;
            long months = secondsLeft / MonthSec;
            long rem = secondsLeft % MonthSec;
            long days = rem / 86400L;
            long hours = (rem % 86400L) / 3600L;
            long mins = (rem % 3600L) / 60L;

            if (months >= 1L)
                return months.ToString(CultureInfo.InvariantCulture) + "m " +
                       days.ToString(CultureInfo.InvariantCulture) + "d " +
                       hours.ToString(CultureInfo.InvariantCulture) + "h";

            if (days >= 1L)
                return days.ToString(CultureInfo.InvariantCulture) + "d " +
                       hours.ToString(CultureInfo.InvariantCulture) + "h " +
                       mins.ToString(CultureInfo.InvariantCulture) + "min";

            if (hours >= 1L)
                return hours.ToString(CultureInfo.InvariantCulture) + "h " +
                       mins.ToString(CultureInfo.InvariantCulture) + "min";

            if (mins >= 1L)
                return mins.ToString(CultureInfo.InvariantCulture) + "min";

            return secondsLeft > 0L ? "<1min" : "0min";
        }

        public string GetMaskedLicense()
        {
            if (!IsAuthorized || string.IsNullOrEmpty(LicenseKey)) return "License — not authorized";
            string[] p = LicenseKey.Split('-');
            return p.Length < 2 ? "License — ••••" : "License — " + p[0] + "-" + p[1] + "-••••-••••-••••";
        }

        // ============================================================
        // VERIFICATION (worker thread)
        // ============================================================
        private IEnumerator RunVerify(string key, string nickname, string uid, Action<Outcome> callback)
        {
            Outcome o = new Outcome();
            long knownSeq = pSeq;
            string normalized = NormalizeKey(key);
            string cleanNick = NormalizeNickname(nickname);
            string cleanUid = NormalizeUid(uid);

            ThreadPool.QueueUserWorkItem(delegate
            {
                try { VerifyWorker(normalized, cleanNick, cleanUid, knownSeq, o); }
                catch (Exception ex) { o.Verdict = Verdict.Network; o.Message = ex.Message; }
                finally { o.Done = true; }
            });

            float deadline = Time.realtimeSinceStartup + 45f;
            while (!o.Done && Time.realtimeSinceStartup < deadline) yield return null;

            if (!o.Done) { o.Verdict = Verdict.Network; o.Message = "GitHub request timed out."; }
            callback(o);
        }

        private static void Fail(Outcome o, Verdict v, string message)
        {
            o.Verdict = v;
            o.Message = message;
        }

        private static void VerifyWorker(string key, string nickname, string uid, long knownSeq, Outcome o)
        {
            // SCC records which stages of this verification attempt actually ran.
            try { S.V(); S.K(key); }
            catch { /* SCC diagnostics must never change the license verdict. */ }

            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }

            if (!IsValidFormat(key))
            {
                S.P("CP03", C.Unavailable);
                S.P("CP04", C.Unavailable);
                Fail(o, Verdict.Invalid, "Invalid license format.");
                return;
            }
            if (!PublicKeyConfigured())
            {
                S.P("CP03", C.Unavailable);
                S.P("CP04", C.Unavailable);
                Fail(o, Verdict.Invalid, "Client is not configured: registry public key is missing.");
                return;
            }

            string id = Sha256Hex("IWK1|" + key);
            string bid = Sha256Hex("IWB1|" + key);
            string token = GetGitHubCredential();
            long serverNow = 0L;

            // ---- 1+2. signed registry record + HWID binding, fetched in parallel ----
            // Both are derivable from the key upfront, so each pass requests them
            // concurrently instead of sequentially. Pass order is 1 (fresh API) then
            // 0 (raw CDN): the API copy is authoritative when it parses, so a stale
            // raw copy can never resurrect a deleted key. The registry API call goes
            // WITHOUT the client token on purpose: the repo is public and the client
            // token is scoped to the bindings repo only (sending it can yield 404).
            // Raw remains the fallback when the API is unreachable/rate-limited.
            // Binding creation still happens only after the registry record is
            // known-good, further below.
            Record rec = null;
            bool parsedOnce = false;
            bool registrySignatureVerified = false;
            bool registryParseRejected = false;
            string lastError = "Registry unavailable.";
            long seq = 0L;
            Http[] bindFetches = new Http[2];
            int[] passes = { 1, 0 };

            for (int pi = 0; pi < passes.Length && rec == null; pi++)
            {
                int pass = passes[pi];
                Http regHttp = null;
                Http bindHttp = null;
                Task<Http> regTask = Task.Run(delegate { return FetchRegistry(pass == 1, null); });
                Task<Http> bindTask = Task.Run(delegate { return FetchBinding(bid, pass == 1, token); });
                try { regHttp = regTask.Result; }
                catch (Exception ex) { regHttp = new Http(); regHttp.Error = ex.Message; }
                try { bindHttp = bindTask.Result; }
                catch (Exception ex) { bindHttp = new Http(); bindHttp.Error = ex.Message; }
                bindFetches[pass] = bindHttp;

                if (regHttp != null && regHttp.ServerUnix > 0L) serverNow = regHttp.ServerUnix;
                if (bindHttp != null && bindHttp.ServerUnix > serverNow) serverNow = bindHttp.ServerUnix;

                if (regHttp == null || !string.IsNullOrEmpty(regHttp.Error) || regHttp.Status != 200)
                {
                    lastError = regHttp == null ? "Registry unavailable." : (regHttp.Error ?? ("HTTP " + regHttp.Status));
                    continue;
                }

                Dictionary<string, Record> map;
                string perr;
                if (!TryReadRegistry(regHttp.Text, out seq, out map, out perr))
                {
                    registryParseRejected = true;
                    S.P("CP03", C.Failed);
                    lastError = perr;
                    continue;
                }

                registrySignatureVerified = true;
                S.P("CP03", C.Passed);

                if (seq < knownSeq) { lastError = "Registry is older than the last one seen (stale cache)."; continue; }

                parsedOnce = true;
                map.TryGetValue(id, out rec);
                if (rec != null)
                    S.P("CP04", C.Passed);
                if (pass == 1) break; // fresh API parsed: authoritative even when rec == null (key deleted)
            }

            if (rec == null)
            {
                if (!registrySignatureVerified)
                {
                    S.P("CP03", registryParseRejected
                        ? C.Failed
                        : C.Unavailable);
                }

                S.P("CP04", parsedOnce
                    ? C.Failed
                    : C.Unavailable);

                if (parsedOnce) Fail(o, Verdict.Invalid, "This license key does not exist.");
                else Fail(o, Verdict.Network, lastError);
                return;
            }

            if (serverNow <= 0L) serverNow = LocalUnix();
            if (rec.Revoked)
            {
                S.P("CP04", C.Failed);
                Fail(o, Verdict.Invalid, "This license has been revoked.");
                return;
            }

            // ---- 2. HWID binding (reuse the parallel fetch where possible) ----
            Binding bind = null;
            bool netFail = false;
            for (int pi = 0; pi < passes.Length && bind == null; pi++)
            {
                int pass = passes[pi];
                Http h = bindFetches[pass];
                if (h == null) h = FetchBinding(bid, pass == 1, token);
                if (h.ServerUnix > 0L) serverNow = h.ServerUnix;
                if (h.Status == 404) continue;
                if (h.Status == 200 && string.IsNullOrEmpty(h.Error))
                {
                    bind = ParseBinding(h.Text);
                    if (bind == null)
                    {
                        S.P("CP05", C.Failed);
                        Fail(o, Verdict.Invalid, "The binding record is corrupted. Ask the seller to reset it.");
                        return;
                    }
                    continue;
                }
                netFail = true;
                lastError = h.Error ?? ("HTTP " + h.Status);
            }

            if (bind == null)
            {
                if (netFail)
                {
                    S.P("CP05", C.Unavailable);
                    Fail(o, Verdict.Network, lastError);
                    return;
                }

                // Unbound key => first activation.
                if (rec.Mode == "D" && rec.Fixed > 0L && serverNow >= rec.Fixed)
                {
                    S.P("CP06", C.Failed);
                    Fail(o, Verdict.Invalid, "This key was not activated before its deadline.");
                    return;
                }
                if (rec.Mode == "F" && rec.Fixed > 0L && serverNow >= rec.Fixed)
                {
                    S.P("CP06", C.Failed);
                    Fail(o, Verdict.Invalid, "This license has expired.");
                    return;
                }

                if (string.IsNullOrEmpty(token))
                {
                    S.P("CP05", C.Unavailable);
                    Fail(o, Verdict.Invalid, "Manual activation: send this HWID to the seller, then try again.\n" + hwid);
                    return;
                }

                Http c = CreateBinding(token, bid, hwid, serverNow, uid, nickname);
                if (c.ServerUnix > 0L) serverNow = c.ServerUnix;
                if (c.Status == 200 || c.Status == 201)
                    bind = new Binding { Hwid = hwid, At = serverNow };
                else if (c.Status == 422) // somebody created it first: read the winner
                {
                    Http again = FetchBinding(bid, true, token);
                    bind = again.Status == 200 ? ParseBinding(again.Text) : null;
                    if (bind == null)
                    {
                        S.P("CP05", again.Status == 200
                            ? C.Failed
                            : C.Unavailable);
                        Fail(o, Verdict.Network, "Could not read the binding after a conflict.");
                        return;
                    }
                }
                else
                {
                    S.P("CP05", C.Unavailable);
                    Fail(o, Verdict.Network, ExplainGitHub(c));
                    return;
                }
            }

            if (!SameHwid(bind.Hwid))
            {
                S.P("CP05", C.Failed);
                Fail(o, Verdict.Invalid, "This license is bound to another device.");
                return;
            }

            S.P("CP05", C.Passed);

            // ---- 3. expiry --------------------------------------------------
            long expires = 0L;
            if (rec.Mode == "F")
            {
                if (rec.Fixed <= 0L)
                {
                    S.P("CP06", C.Failed);
                    Fail(o, Verdict.Invalid, "The license record is invalid.");
                    return;
                }
                expires = rec.Fixed;
            }
            else if (rec.Mode == "D")
            {
                if (rec.Duration <= 0L)
                {
                    S.P("CP06", C.Failed);
                    Fail(o, Verdict.Invalid, "The license record is invalid.");
                    return;
                }
                if (bind.At > serverNow + 300L)
                {
                    S.P("CP06", C.Failed);
                    Fail(o, Verdict.Invalid, "The activation time is invalid. Ask the seller to reset the binding.");
                    return;
                }
                expires = bind.At + rec.Duration;
            }
            else if (rec.Mode != "L")
            {
                S.P("CP06", C.Failed);
                Fail(o, Verdict.Invalid, "Unknown license type.");
                return;
            }

            if (expires > 0L && expires <= serverNow)
            {
                S.P("CP06", C.Failed);
                Fail(o, Verdict.Invalid, "This license has expired.");
                return;
            }

            S.P("CP06", C.Passed);
            o.Verdict = Verdict.Valid;
            o.ExpiresAt = expires;
            o.ServerNow = serverNow;
            o.ActivatedAt = bind.At;
            o.Seq = seq;
        }

        private static bool SameHwid(string stored)
        {
            string s = (stored ?? "").Trim().ToLowerInvariant();
            return s == hwid || s == legacyHwid;
        }

        // ============================================================
        // REGISTRY + BINDING PARSING
        // ============================================================
        private static bool PublicKeyConfigured()
        {
            return !string.IsNullOrEmpty(REGISTRY_PUBLIC_MODULUS) &&
                   REGISTRY_PUBLIC_MODULUS.IndexOf("REPLACE_WITH", StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static bool TryReadRegistry(string text, out long seq, out Dictionary<string, Record> map, out string error)
        {
            seq = 0L;
            map = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
            error = "";

            const string marker = "\n#SIG|";
            string t = (text ?? "").Replace("\r", "");
            int idx = t.LastIndexOf(marker, StringComparison.Ordinal);
            if (idx < 0) { error = "Registry has no signature."; return false; }

            string payload = t.Substring(0, idx);
            try
            {
                byte[] sig = Convert.FromBase64String(t.Substring(idx + marker.Length).Trim());
                RSAParameters p = new RSAParameters();
                p.Modulus = Convert.FromBase64String(REGISTRY_PUBLIC_MODULUS);
                p.Exponent = Convert.FromBase64String(REGISTRY_PUBLIC_EXPONENT);
                using (RSA rsa = RSA.Create())
                {
                    rsa.ImportParameters(p);
                    if (!rsa.VerifyData(Encoding.UTF8.GetBytes(payload), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    { error = "Registry signature is invalid."; return false; }
                }
            }
            catch (Exception ex) { error = "Registry signature check failed: " + ex.Message; return false; }

            string[] lines = payload.Split('\n');
            string[] head = lines[0].Split('|');
            if (head.Length < 3 || head[0] != "IWREG" || head[1] != "2" ||
                !long.TryParse(head[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out seq))
            { error = "Unsupported registry version."; return false; }

            for (int i = 1; i < lines.Length; i++)
            {
                string[] f = lines[i].Split('|');
                if (f.Length < 8 || f[0] != "R" || f[1].Length != 64) continue;

                Record r = new Record();
                r.Mode = f[2];
                long.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out r.Duration);
                long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out r.Fixed);
                long.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out r.Created);
                r.Revoked = f[5].IndexOf('R') >= 0;
                if (r.Duration < 0L || r.Duration > MAX_UNIX || r.Fixed < 0L || r.Fixed > MAX_UNIX) continue;
                map[f[1]] = r;
            }
            return true;
        }

        private static Binding ParseBinding(string text)
        {
            string[] f = (text ?? "").Trim().Split('|');
            long at;
            if (f.Length < 3 || f[0] != "IWB1" || f[1].Length != 64 ||
                !long.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out at) || at < 0L || at > MAX_UNIX)
                return null;
            return new Binding { Hwid = f[1].ToLowerInvariant(), At = at };
        }

        // ============================================================
        // GITHUB IO
        // ============================================================
        private static string ExtractBranchShaFromInfoRefs(string body, string branch)
        {
            if (string.IsNullOrEmpty(body))
                return "";
            string needle = " refs/heads/" + branch;
            int pos = 0;
            while (pos < body.Length)
            {
                int idx = body.IndexOf(needle, pos, StringComparison.Ordinal);
                if (idx < 0)
                    break;
                int after = idx + needle.Length;
                bool boundary = after >= body.Length || body[after] == '\n' || body[after] == '\r' || body[after] == '\0';
                if (boundary && idx >= 40)
                {
                    string candidate = body.Substring(idx - 40, 40).ToLowerInvariant();
                    bool isHex = true;
                    for (int i = 0; i < 40; i++)
                    {
                        char ch = candidate[i];
                        if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
                        {
                            isHex = false;
                            break;
                        }
                    }
                    if (isHex)
                        return candidate;
                }
                pos = idx + needle.Length;
            }
            return "";
        }

        // Resolves the exact latest commit SHA of refs/heads/<BRANCH> via Git's smart-HTTP
        // info/refs endpoint (Cache-Control: no-cache, max-age=0; zero REST API rate limit).
        private static string FetchHeadCommitSha(string repo, out long serverUnix)
        {
            serverUnix = 0L;
            Http h = Send("https://github.com/" + GITHUB_OWNER + "/" + repo +
                          ".git/info/refs?service=git-upload-pack",
                          "GET", null, null, "*/*");
            if (h != null && h.ServerUnix > 0L)
                serverUnix = h.ServerUnix;
            if (h == null || h.Status != 200 || !string.IsNullOrEmpty(h.Error))
                return "";
            return ExtractBranchShaFromInfoRefs(h.Text, BRANCH);
        }

        private static Http FetchByCommitSha(string repo, string path)
        {
            long headNow;
            string sha = FetchHeadCommitSha(repo, out headNow);
            if (string.IsNullOrEmpty(sha))
                return null;

            Http h = Send("https://raw.githubusercontent.com/" + GITHUB_OWNER + "/" + repo + "/" + sha + "/" + path,
                          "GET", null, null, null);
            if (h != null && headNow > h.ServerUnix)
                h.ServerUnix = headNow;
            return h;
        }

        private static Http FetchRegistry(bool fresh, string token)
        {
            if (!fresh)
                return Send("https://raw.githubusercontent.com/" + GITHUB_OWNER + "/" + LICENSE_REPO + "/" + BRANCH + "/" +
                            REGISTRY_PATH + "?cb=" + DateTime.UtcNow.Ticks, "GET", null, null, null);

            // Primary fresh path: resolve exact HEAD commit SHA (0ms staleness, never hits
            // the 60/hr unauthenticated GitHub REST API rate limit or 60s/300s edge caches).
            Http byCommit = FetchByCommitSha(LICENSE_REPO, REGISTRY_PATH);
            if (byCommit != null && byCommit.Status == 200 && string.IsNullOrEmpty(byCommit.Error))
                return byCommit;

            return Send("https://api.github.com/repos/" + GITHUB_OWNER + "/" + LICENSE_REPO + "/contents/" + REGISTRY_PATH +
                        "?ref=" + BRANCH + "&_=" + DateTime.UtcNow.Ticks, "GET", token, null, "application/vnd.github.raw");
        }

        private static Http FetchBinding(string bid, bool fresh, string token)
        {
            string file = BINDINGS_DIR + "/" + bid + ".txt";
            if (!fresh)
                return Send("https://raw.githubusercontent.com/" + GITHUB_OWNER + "/" + BINDINGS_REPO + "/" + BRANCH + "/" +
                            file + "?cb=" + DateTime.UtcNow.Ticks, "GET", null, null, null);

            Http api = Send("https://api.github.com/repos/" + GITHUB_OWNER + "/" + BINDINGS_REPO + "/contents/" + file +
                            "?ref=" + BRANCH + "&_=" + DateTime.UtcNow.Ticks, "GET", token, null, "application/vnd.github.raw");
            if (api != null && (api.Status == 200 || api.Status == 404))
                return api;

            Http byCommit = FetchByCommitSha(BINDINGS_REPO, file);
            if (byCommit != null && (byCommit.Status == 200 || byCommit.Status == 404))
                return byCommit;
            return api;
        }

        private static Http CreateBinding(string token, string bid, string hardware, long activatedAt, string uid, string nickname)
        {
            string cleanUid = NormalizeUid(uid);
            string cleanNick = NormalizeNickname(nickname);
            string line = "IWB1|" + hardware + "|" + activatedAt.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(cleanUid) || !string.IsNullOrEmpty(cleanNick))
                line += "|" + cleanUid + "|" + cleanNick;
            string content = Convert.ToBase64String(Encoding.UTF8.GetBytes(line));
            // No "sha" field: GitHub refuses to overwrite an existing file (HTTP 422).
            string json = "{\"message\":\"bind\",\"content\":\"" + content + "\",\"branch\":\"" + BRANCH + "\"}";
            return Send("https://api.github.com/repos/" + GITHUB_OWNER + "/" + BINDINGS_REPO + "/contents/" + BINDINGS_DIR + "/" + bid + ".txt",
                        "PUT", token, json, "application/vnd.github+json");
        }

        // ============================================================
        // SCC ADMIN BAN LIST (signed scc_bans.dat in the license repo)
        // ============================================================
        private sealed class BanFetch
        {
            public Http Result;
            public volatile bool Done;
        }

        private IEnumerator BanPollLoop()
        {
            var wait = new WaitForSecondsRealtime(300f);
            while (true)
            {
                var box = new BanFetch();
                bool fresh = _banFreshPass;
                _banFreshPass = !_banFreshPass;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { box.Result = FetchBans(fresh, null); }
                    catch { }
                    finally { box.Done = true; }
                });

                float deadline = Time.realtimeSinceStartup + 20f;
                while (!box.Done && Time.realtimeSinceStartup < deadline) yield return null;

                if (box.Done && box.Result != null && box.Result.Status == 200)
                {
                    try { S.ApplyBanList(box.Result.Text); } catch { }
                }

                yield return wait;
            }
        }

        private static Http FetchBans(bool fresh, string token)
        {
            if (!fresh)
                return Send("https://raw.githubusercontent.com/" + GITHUB_OWNER + "/" + LICENSE_REPO + "/" + BRANCH + "/" +
                            BANS_PATH + "?cb=" + DateTime.UtcNow.Ticks, "GET", null, null, null);

            Http byCommit = FetchByCommitSha(LICENSE_REPO, BANS_PATH);
            if (byCommit != null && byCommit.Status == 200 && string.IsNullOrEmpty(byCommit.Error))
                return byCommit;

            return Send("https://api.github.com/repos/" + GITHUB_OWNER + "/" + LICENSE_REPO + "/contents/" + BANS_PATH +
                        "?ref=" + BRANCH + "&_=" + DateTime.UtcNow.Ticks, "GET", token, null, "application/vnd.github.raw");
        }

        private static string ExplainGitHub(Http h)
        {
            if (h.Status == 401) return "GitHub rejected the embedded token (401). Repack a fresh token in PAN1.";
            if (h.Status == 403) return "GitHub denied the request (403): rate limit or the token lacks Contents write on " + BINDINGS_REPO + ".";
            if (h.Status == 404) return "GitHub returned 404: check that " + BINDINGS_REPO + " exists and the token can access it.";
            return h.Error ?? ("GitHub HTTP " + h.Status);
        }

        private static Http Send(string url, string method, string token, string body, string accept)
        {
            Http result = new Http();
            HttpWebRequest request = null;
            bool finished = false;
            try
            {
                request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = method;
                request.Accept = accept ?? "text/plain, */*";
                request.UserAgent = "Insightware-License-Client/4";
                request.Timeout = REQUEST_TIMEOUT_MS;
                request.ReadWriteTimeout = REQUEST_TIMEOUT_MS;
                request.KeepAlive = true; // pooled/reused across verify passes and polls
                request.AllowAutoRedirect = true;
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.BypassCache);
                request.Headers["Cache-Control"] = "no-cache, no-store";
                request.Headers["Pragma"] = "no-cache";
                request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
                if (!string.IsNullOrEmpty(token))
                    request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;

                if (body != null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(body);
                    request.ContentType = "application/json";
                    request.ContentLength = bytes.Length;
                    using (Stream s = request.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    ReadResponse(response, result);
                    finished = true; // body fully read: the connection may return to the pool
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    try { ReadResponse(response, result); }
                    catch { }
                    finally { try { response.Close(); } catch { } }
                    result.Error = "HTTP " + result.Status;
                }
                else result.Error = ex.Message;
            }
            catch (Exception ex) { result.Error = ex.Message; }
            finally { if (request != null && !finished) { try { request.Abort(); } catch { } } }
            return result;
        }

        private static void ReadResponse(HttpWebResponse response, Http result)
        {
            result.Status = (int)response.StatusCode;
            string date = response.Headers["Date"];
            DateTime parsed;
            if (!string.IsNullOrEmpty(date) &&
                DateTime.TryParse(date, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed))
                result.ServerUnix = (long)(parsed - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

            using (Stream s = response.GetResponseStream())
            using (StreamReader r = new StreamReader(s, Encoding.UTF8, true))
                result.Text = r.ReadToEnd() ?? "";

            if (result.Status < 200 || result.Status >= 300) result.Error = "HTTP " + result.Status;
        }

        // ============================================================
        // KEY HELPERS
        // ============================================================
        private static string NormalizeKey(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string key = value.Trim('\uFEFF', ' ', '\t', '\r', '\n').ToUpperInvariant();
            key = key.Replace(" ", "").Replace("\r", "").Replace("\n", "").Replace("\t", "");

            // Accept the compact form PREFIXXXXXXXXXXXXXXXXX (2-4 letters + 16 chars).
            if (key.IndexOf('-') < 0 && key.Length >= 18 && key.Length <= 20)
            {
                int prefixLen = key.Length - 16;
                bool letters = true;
                for (int i = 0; i < prefixLen; i++) if (key[i] < 'A' || key[i] > 'Z') letters = false;
                if (letters)
                {
                    string p = key.Substring(prefixLen);
                    key = key.Substring(0, prefixLen) + "-" + p.Substring(0, 4) + "-" + p.Substring(4, 4) + "-" +
                          p.Substring(8, 4) + "-" + p.Substring(12, 4);
                }
            }
            return key;
        }

        private static bool IsValidFormat(string value)
        {
            string[] g = NormalizeKey(value).Split('-');
            if (g.Length != 5 || g[0].Length < 2 || g[0].Length > 4) return false;
            for (int i = 0; i < g[0].Length; i++) if (g[0][i] < 'A' || g[0][i] > 'Z') return false;
            for (int i = 1; i < 5; i++)
            {
                if (g[i].Length != 4) return false;
                for (int j = 0; j < 4; j++)
                {
                    char c = g[i][j];
                    if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))) return false;
                }
            }
            return true;
        }

        private static string Sha256Hex(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? ""));
                StringBuilder sb = new StringBuilder(64);
                for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length > 140 ? s.Substring(0, 140) + "..." : s;
        }

        // ============================================================
        // HARDWARE ID
        // ============================================================
        // v4: MachineGuid + Unity device id + CPU. Independent of the user name,
        // the Windows build number and drive layout, so ordinary Windows updates
        // no longer break a bound license.
        private static string ReadHardwareFingerprint()
        {
            string guid = "", device = "", cpu = "";
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                    if (k != null) guid = Convert.ToString(k.GetValue("MachineGuid")) ?? "";
            }
            catch { }
#endif
            try { device = SystemInfo.deviceUniqueIdentifier ?? ""; } catch { }
            try { cpu = SystemInfo.processorType ?? ""; } catch { }
            string all = guid + "|" + device + "|" + cpu;
            return all == "||" ? "unknown-device" : all;
        }

        // Exact algorithm of the previous version, so already-bound keys keep working.
        private static string ReadLegacyHardwareId()
        {
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                long totalSize = 0L;
                for (int i = 0; i < drives.Length; i++)
                    if (drives[i].DriveType == DriveType.Fixed) totalSize = drives[i].TotalSize;

                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string userPart = profile.Length > 9 ? profile.Substring(9) : profile;
                string raw = userPart + Environment.OSVersion.VersionString + totalSize.ToString() +
                             "TrydygaAutyaga1488TypicaSykaKaktakKamaz1";
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                    StringBuilder sb = new StringBuilder(64);
                    for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return "unknown-hwid"; }
        }

        // ============================================================
        // LOCAL ENCRYPTED STORAGE (AES-256-CBC + HMAC, key derived from the HWID)
        // ============================================================
        private static void DeriveStorageKeys()
        {
            lock (keyLock)
            {
                if (storageEncKey != null) return;
                byte[] password = Encoding.UTF8.GetBytes("Insightware|LocalLicense|" + hwid + "|v4|" + Convert.ToBase64String(STORAGE_SALT));
                using (Rfc2898DeriveBytes d = new Rfc2898DeriveBytes(password, STORAGE_SALT, PBKDF2_ITERATIONS))
                {
                    storageEncKey = d.GetBytes(32);
                    storageMacKey = d.GetBytes(32);
                }
            }
        }

        private bool SaveStored(string key, long expiry, long verified, long seen, long seq, string nickname, string uid)
        {
            try
            {
                DeriveStorageKeys();
                string plain = string.Join("\n", new string[]
                {
                    key,
                    expiry.ToString(CultureInfo.InvariantCulture),
                    verified.ToString(CultureInfo.InvariantCulture),
                    seen.ToString(CultureInfo.InvariantCulture),
                    seq.ToString(CultureInfo.InvariantCulture),
                    NormalizeNickname(nickname),
                    NormalizeUid(uid)
                });

                byte[] iv = new byte[16];
                using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(iv);

                byte[] cipher;
                using (Aes aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                    aes.Key = storageEncKey; aes.IV = iv;
                    byte[] data = Encoding.UTF8.GetBytes(plain);
                    using (ICryptoTransform t = aes.CreateEncryptor()) cipher = t.TransformFinalBlock(data, 0, data.Length);
                }

                byte[] payload = new byte[1 + 16 + cipher.Length];
                payload[0] = 0x04;
                Buffer.BlockCopy(iv, 0, payload, 1, 16);
                Buffer.BlockCopy(cipher, 0, payload, 17, cipher.Length);

                byte[] mac;
                using (HMACSHA256 h = new HMACSHA256(storageMacKey)) mac = h.ComputeHash(payload);

                byte[] all = new byte[payload.Length + mac.Length];
                Buffer.BlockCopy(payload, 0, all, 0, payload.Length);
                Buffer.BlockCopy(mac, 0, all, payload.Length, mac.Length);

                PlayerPrefs.SetString(PREFS_KEY, Convert.ToBase64String(all));
                PlayerPrefs.Save();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[Insightware/Auth] Could not save the local license: " + ex.Message);
                return false;
            }
        }

        private string LoadStored()
        {
            string encoded = PlayerPrefs.GetString(PREFS_KEY, "");
            if (string.IsNullOrWhiteSpace(encoded)) return "";

            try
            {
                DeriveStorageKeys();
                byte[] all = Convert.FromBase64String(encoded);
                if (all.Length < 1 + 16 + 16 + 32 || all[0] != 0x04) throw new CryptographicException("format");

                int payloadLen = all.Length - 32;
                byte[] payload = new byte[payloadLen], mac = new byte[32];
                Buffer.BlockCopy(all, 0, payload, 0, payloadLen);
                Buffer.BlockCopy(all, payloadLen, mac, 0, 32);

                byte[] calc;
                using (HMACSHA256 h = new HMACSHA256(storageMacKey)) calc = h.ComputeHash(payload);
                if (!FixedTimeEquals(mac, calc)) throw new CryptographicException("mac");

                byte[] iv = new byte[16];
                Buffer.BlockCopy(payload, 1, iv, 0, 16);
                byte[] cipher = new byte[payloadLen - 17];
                Buffer.BlockCopy(payload, 17, cipher, 0, cipher.Length);

                byte[] plain;
                using (Aes aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                    aes.Key = storageEncKey; aes.IV = iv;
                    using (ICryptoTransform t = aes.CreateDecryptor()) plain = t.TransformFinalBlock(cipher, 0, cipher.Length);
                }

                string[] f = Encoding.UTF8.GetString(plain).Split('\n');
                string key = NormalizeKey(f[0]);
                if (f.Length < 5 || !IsValidFormat(key)) throw new CryptographicException("payload");

                long expiry, verified, seen, seq;
                if (!long.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out expiry) ||
                    !long.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out verified) ||
                    !long.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out seen) ||
                    !long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out seq))
                    throw new CryptographicException("numbers");

                string nick = f.Length >= 6 ? NormalizeNickname(f[5]) : "";
                string uid = f.Length >= 7 ? NormalizeUid(f[6]) : "";
                pKey = key; pNick = nick; pUid = uid; pExpiry = expiry; pLastVerified = verified; pLastSeen = seen; pSeq = seq;
                return key;
            }
            catch
            {
                PlayerPrefs.DeleteKey(PREFS_KEY);
                PlayerPrefs.Save();
                return "";
            }
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        // ============================================================
        // EMBEDDED TOKEN (IWENC1, produced by PAN1 > Setup > Credential packer)
        // ============================================================
        private static string GetGitHubCredential()
        {
            const string prefix = "IWENC1:";
            string blob = BLOB;
            if (string.IsNullOrEmpty(blob) || blob.IndexOf("REPLACE_WITH", StringComparison.OrdinalIgnoreCase) >= 0)
                return "";

            try
            {
                if (blob.StartsWith(prefix, StringComparison.Ordinal)) blob = blob.Substring(prefix.Length);
                byte[] data = Convert.FromBase64String(blob);
                if (data.Length < 1 + 16 + 32) return "";

                int payloadLen = data.Length - 32;
                byte[] payload = new byte[payloadLen], mac = new byte[32];
                Buffer.BlockCopy(data, 0, payload, 0, payloadLen);
                Buffer.BlockCopy(data, payloadLen, mac, 0, 32);

                using (HMACSHA256 h = new HMACSHA256(CredentialKey("mac")))
                    if (!FixedTimeEquals(mac, h.ComputeHash(payload))) return "";
                if (payload[0] != 0x01) return "";

                byte[] iv = new byte[16];
                Buffer.BlockCopy(payload, 1, iv, 0, 16);
                byte[] cipher = new byte[payloadLen - 17];
                Buffer.BlockCopy(payload, 17, cipher, 0, cipher.Length);

                using (Aes aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                    aes.Key = CredentialKey("enc"); aes.IV = iv;
                    using (ICryptoTransform t = aes.CreateDecryptor())
                        return Encoding.UTF8.GetString(t.TransformFinalBlock(cipher, 0, cipher.Length)).Trim();
                }
            }
            catch { return ""; }
        }

        private static byte[] CredentialKey(string purpose)
        {
            using (SHA256 sha = SHA256.Create())
                return sha.ComputeHash(Encoding.UTF8.GetBytes(
                    CREDENTIAL_SEED_A + "|" + CREDENTIAL_SEED_B + "|" + CREDENTIAL_SEED_C + "|" + purpose));
        }

        // ============================================================
        // AUTHORIZE WINDOW (Liquid Glass)
        // ============================================================
        // Окно повторяет стиль нового меню (MainWindow): размытая подложка
        // камеры (LiquidGlassBlur) под скруглённой полупрозрачной поверхностью,
        // сдержанный верхний блик и левый кейлайн, стеклянные контролы из
        // палитры активной цветовой схемы (Frost / Mono / Violet).
        //
        // Курсор мыши: пока окно открыто, системный курсор скрыт и разблокирован
        // (состояние удерживается каждый кадр в Update и LateUpdate — игра может
        // перехватывать управление), а поверх окна рисуется та же кастомная
        // стрелка, что и в меню (Cursor.cs) — отдельным слоем IMGUI с глубиной
        // -21000, иначе GUI.Window перекрыл бы её собой.
        // Всё живёт в этом файле, чтобы не пересекаться с работой над другими
        // компонентами (MainController / Cursor.cs / Design).

        private const float AuthWindowWidth = 450f;
        private const float AuthWindowHeight = 318f;
        private const float AuthRadiusWindow = 10f;   // RadiusWindow главного меню
        private const float AuthRadiusControl = 6f;   // RadiusControl главного меню

        private LiquidGlassBlur authGlass;
        private Camera authGlassCamera;
        private bool ownsAuthGlass;

        private float authAlpha;                      // плавное появление/исчезновение
        private int authThemeBuilt = -1;              // ThemeVersion, для которой построены текстуры

        private Texture2D authSurfaceTex;
        private Texture2D authChipTex;
        private Texture2D authButtonTex;
        private Texture2D authButtonHoverTex;
        private Texture2D authButtonActiveTex;
        private Texture2D authButtonDimTex;
        private GUIStyle authWindowStyle;
        private GUIStyle authFieldStyle;

        // Состояние курсора на время окна.
        private bool authCursorSaved;
        private bool authPrevCursorVisible;
        private CursorLockMode authPrevCursorLock;
        private Texture2D authCursorTex;     // стрелка (та же, что в Cursor.cs)

        private void CenterWindow()
        {
            windowRect = new Rect(
                (Screen.width - AuthWindowWidth) * 0.5f,
                (Screen.height - AuthWindowHeight) * 0.5f,
                AuthWindowWidth,
                AuthWindowHeight);
        }

        // Вызывается каждый кадр из Update().
        private void UpdateAuthWindowVisuals()
        {
            authAlpha = Mathf.MoveTowards(
                authAlpha,
                showWindow ? 1f : 0f,
                Time.unscaledDeltaTime / 0.16f);

            if (showWindow)
            {
                // Игра может перехватывать управление курсором каждый кадр —
                // как и меню, удерживаем своё состояние, пока окно открыто.
                if (!authCursorSaved)
                {
                    authPrevCursorVisible = Cursor.visible;
                    authPrevCursorLock = Cursor.lockState;
                    authCursorSaved = true;
                }

                // Системный курсор скрыт; поверх окна рисуется наша стрелка (OnGUI).
                Cursor.visible = false;
                Cursor.lockState = CursorLockMode.None;

                UpdateAuthGlass();
            }
            else
            {
                RestoreAuthCursorState();
                ReleaseAuthGlass();
            }
        }

        private void LateUpdate()
        {
            // Повторно в конце кадра: игра может вернуть курсор в своём
            // LateUpdate уже после нашего Update.
            if (!showWindow)
                return;

            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.None;
        }

        private void UpdateAuthGlass()
        {
            Camera active = Camera.main;
            if (active == null)
            {
                ReleaseAuthGlass();
                return;
            }

            if (authGlassCamera != active)
            {
                ReleaseAuthGlass();
                authGlassCamera = active;
                try
                {
                    authGlass = active.gameObject.AddComponent<LiquidGlassBlur>();
                    ownsAuthGlass = true;
                }
                catch
                {
                    authGlass = null;
                    authGlassCamera = null;
                    ownsAuthGlass = false;
                }
            }

            if (authGlass != null)
                authGlass.Configure(windowRect, true, authAlpha);
        }

        private void ReleaseAuthGlass()
        {
            if (authGlass != null)
            {
                authGlass.Configure(windowRect, false, 0f);
                if (ownsAuthGlass)
                {
                    if (Application.isPlaying) Destroy(authGlass);
                    else DestroyImmediate(authGlass);
                }
            }

            authGlass = null;
            authGlassCamera = null;
            ownsAuthGlass = false;
        }

        private void RestoreAuthCursorState()
        {
            if (!authCursorSaved)
                return;

            // Возвращаем системному курсору стандартный вид.
            try { Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto); } catch { }

            Cursor.visible = authPrevCursorVisible;
            Cursor.lockState = authPrevCursorLock;
            authCursorSaved = false;
        }

        private void OnDisable()
        {
            RestoreAuthCursorState();
            ReleaseAuthGlass();
        }

        private void OnDestroy()
        {
            RestoreAuthCursorState();
            ReleaseAuthGlass();
            AuthDestroyTex(ref authCursorTex);
            ReleaseAuthVisuals();
        }

        // ------------------------------------------------------------
        // LIQUID-GLASS SURFACES (палитра активной схемы)
        // ------------------------------------------------------------
        private static Color AuthGlassColor(float alpha)
        {
            Color c = Color.Lerp(Color.white, UIThemeStyleRender.Palette.Accent, 0.25f);
            c.a = alpha;
            return c;
        }

        private static Color AuthBlendEdge(Color fill, Color toward, float amount)
        {
            Color c = Color.Lerp(fill, toward, amount);
            c.a = fill.a;
            return c;
        }

        private static Texture2D AuthCreateSurface(float radius, Color fill, Color border)
        {
            int size = Mathf.RoundToInt(radius * 2f) + 8;
            return UIThemeStyleRender.CreateRoundedTexture(
                size, size, Mathf.RoundToInt(radius), fill, border);
        }

        private void EnsureAuthVisuals()
        {
            UIThemeStyleRender.EnsureInitialized();

            if (authThemeBuilt == UIThemeStyleRender.ThemeVersion && authSurfaceTex != null)
                return;

            ReleaseAuthVisuals();
            authThemeBuilt = UIThemeStyleRender.ThemeVersion;

            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;

            // Поверхность окна — та же, что у MainWindow: WindowA с кейлайном.
            authSurfaceTex = AuthCreateSurface(
                AuthRadiusWindow, pal.WindowA, AuthBlendEdge(pal.WindowA, pal.Keyline, 0.22f));

            // Стеклянные контролы: чип, поле ввода, кнопки (rest/hover/active/dim).
            authChipTex = AuthCreateSurface(AuthRadiusControl, AuthGlassColor(0.050f), AuthGlassColor(0.11f));
            authButtonTex = AuthCreateSurface(AuthRadiusControl, AuthGlassColor(0.070f), AuthGlassColor(0.13f));
            authButtonHoverTex = AuthCreateSurface(AuthRadiusControl, AuthGlassColor(0.120f), AuthGlassColor(0.22f));
            authButtonActiveTex = AuthCreateSurface(AuthRadiusControl, AuthGlassColor(0.170f), AuthGlassColor(0.32f));
            authButtonDimTex = AuthCreateSurface(AuthRadiusControl, AuthGlassColor(0.035f), AuthGlassColor(0.07f));
        }

        private void ReleaseAuthVisuals()
        {
            AuthDestroyTex(ref authSurfaceTex);
            AuthDestroyTex(ref authChipTex);
            AuthDestroyTex(ref authButtonTex);
            AuthDestroyTex(ref authButtonHoverTex);
            AuthDestroyTex(ref authButtonActiveTex);
            AuthDestroyTex(ref authButtonDimTex);
            authWindowStyle = null;
            authFieldStyle = null;
            authThemeBuilt = -1;
        }

        private static void AuthDestroyTex(ref Texture2D texture)
        {
            if (texture == null)
                return;

            UIThemeStyleRender.ForgetNineSliceTexture(texture);

            if (Application.isPlaying) Destroy(texture);
            else DestroyImmediate(texture);

            texture = null;
        }

        private GUIStyle AuthWindowStyle()
        {
            if (authWindowStyle == null)
            {
                // Как modernWindowStyle в MainController: без фона и отступов,
                // поверхность рисуется вручную ниже.
                authWindowStyle = new GUIStyle(UIThemeStyleRender.Window())
                {
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                authWindowStyle.normal.background = null;
                authWindowStyle.hover.background = null;
                authWindowStyle.active.background = null;
                authWindowStyle.focused.background = null;
            }

            return authWindowStyle;
        }

        private GUIStyle AuthFieldStyle()
        {
            if (authFieldStyle == null)
            {
                authFieldStyle = new GUIStyle(GUI.skin.textField)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 12,
                    border = new RectOffset(8, 8, 8, 8),
                    padding = new RectOffset(10, 8, 4, 4),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                authFieldStyle.normal.background = authChipTex;
                authFieldStyle.hover.background = authButtonHoverTex;
                authFieldStyle.focused.background = authButtonActiveTex;
                authFieldStyle.active.background = authButtonActiveTex;
                authFieldStyle.normal.textColor = UIThemeStyleRender.TextHeader;
                authFieldStyle.hover.textColor = UIThemeStyleRender.TextHeader;
                authFieldStyle.focused.textColor = UIThemeStyleRender.TextHeader;
                authFieldStyle.active.textColor = UIThemeStyleRender.TextHeader;
            }

            return authFieldStyle;
        }

        private static GUIStyle AuthLabel(int size, FontStyle style, TextAnchor anchor, Color color, bool wrap)
        {
            GUIStyle s = new GUIStyle(UIThemeStyleRender.Label);
            s.fontSize = size;
            s.fontStyle = style;
            s.alignment = anchor;
            s.wordWrap = wrap;
            s.padding = new RectOffset(0, 0, 0, 0);
            s.margin = new RectOffset(0, 0, 0, 0);
            s.normal.textColor = color;
            return s;
        }

        // Стеклянная кнопка в стиле меню: поверхность rest/hover/active + подпись.
        private bool AuthGlassButton(Rect rect, string label, bool enabled)
        {
            Event e = Event.current;
            bool hover = enabled && rect.Contains(e.mousePosition);
            bool clicked = enabled && GUI.Button(rect, GUIContent.none, GUIStyle.none);

            if (e.type == EventType.Repaint)
            {
                Texture2D tex = !enabled
                    ? authButtonDimTex
                    : (hover && GUIUtility.hotControl != 0) ? authButtonActiveTex
                    : hover ? authButtonHoverTex
                    : authButtonTex;

                Color previous = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(authAlpha));
                UIThemeStyleRender.DrawNineSliceAuto(rect, tex);
                GUI.color = previous;

                GUI.Label(rect, Loc.T(label), AuthLabel(
                    11, FontStyle.Normal, TextAnchor.MiddleCenter,
                    enabled ? UIThemeStyleRender.TextHeader : UIThemeStyleRender.TextMuted, false));
            }

            return clicked;
        }

        // ------------------------------------------------------------
        // CUSTOM CURSOR (та же стрелка, что рисует Cursor.cs)
        // ------------------------------------------------------------
        private void EnsureAuthCursor()
        {
            if (authCursorTex != null)
                return;

            const int width = 24;
            const int height = 28;
            const int samples = 4;

            Vector2[] polygon =
            {
                new Vector2(2f, 27f),
                new Vector2(2f, 5f),
                new Vector2(8f, 11f),
                new Vector2(12f, 1f),
                new Vector2(16f, 3f),
                new Vector2(12f, 13f),
                new Vector2(21f, 13f)
            };

            Color[] pixels = new Color[width * height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Color pixel = Color.clear;

                    for (int sy = 0; sy < samples; sy++)
                    {
                        for (int sx = 0; sx < samples; sx++)
                        {
                            float px = x + (sx + 0.5f) / samples;
                            float py = y + (sy + 0.5f) / samples;

                            bool inside = AuthPointInside(px, py, polygon);
                            float distance = inside ? 0f : AuthPolygonDistance(px, py, polygon);

                            Color sample;
                            if (inside)
                                sample = new Color(0.97f, 0.98f, 1f, 1f);
                            else if (distance <= 1.1f)
                                sample = new Color(0.035f, 0.04f, 0.05f, 1f);
                            else
                                sample = Color.clear;

                            pixel += sample;
                        }
                    }

                    pixels[y * width + x] = pixel / (samples * samples);
                }
            }

            authCursorTex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            authCursorTex.SetPixels(pixels);
            authCursorTex.filterMode = FilterMode.Bilinear;
            authCursorTex.wrapMode = TextureWrapMode.Clamp;
            // Текстура остаётся читаемой (makeNoLongerReadable = false): она нужна
            // не только GUI.DrawTexture, но и Cursor.SetCursor.
            authCursorTex.Apply(false, false);
        }

        private static bool AuthPointInside(float x, float y, Vector2[] polygon)
        {
            bool inside = false;

            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[j];

                bool intersect =
                    ((a.y > y) != (b.y > y)) &&
                    (x < (b.x - a.x) * (y - a.y) / (b.y - a.y) + a.x);

                if (intersect)
                    inside = !inside;
            }

            return inside;
        }

        private static float AuthPolygonDistance(float x, float y, Vector2[] polygon)
        {
            Vector2 point = new Vector2(x, y);
            float minDistance = float.MaxValue;

            for (int i = 0; i < polygon.Length; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Length];

                Vector2 ab = b - a;
                float length = Vector2.Dot(ab, ab);

                float t = length > 0f
                    ? Mathf.Clamp01(Vector2.Dot(point - a, ab) / length)
                    : 0f;

                Vector2 closest = a + ab * t;
                float distance = Vector2.Distance(point, closest);

                if (distance < minDistance)
                    minDistance = distance;
            }

            return minDistance;
        }

        // Запасная стрелка поверх окна — на случай, если игра каждый кадр
        // прячет/блокирует системный курсор и стрелка ОС не видна.
        // Рисуется последней в OnGUI при GUI.depth = -20000 — поверх окна.
        private void DrawAuthCursor()
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.Repaint)
                return;

            EnsureAuthCursor();
            if (authCursorTex == null)
                return;

            const float cursorWidth = 16f;
            const float cursorHeight = 19f;

            // GUI.matrix намеренно НЕ сбрасывается: игра может рендерить IMGUI
            // в масштабированном пространстве, и сброс в identity рисовал бы
            // стрелку не там, где мышь (как в Cursor.cs — там это и ломало курсор).
            Color oldColor = GUI.color;

            try
            {
                GUI.color = Color.white;

                Vector2 mouse = e.mousePosition;

                // Кончик стрелки точно совпадает с позицией мыши.
                Rect rect = new Rect(
                    mouse.x - 1.33f,
                    mouse.y - 0.68f,
                    cursorWidth,
                    cursorHeight);

                GUI.DrawTexture(rect, authCursorTex, ScaleMode.StretchToFill, true);
            }
            finally
            {
                GUI.color = oldColor;
            }
        }

        // ------------------------------------------------------------
        // DRAW
        // ------------------------------------------------------------
        private void OnGUI()
        {
            if (!showWindow || authAlpha <= 0.003f || Screen.width <= 0 || Screen.height <= 0) return;

            windowRect.x = (Screen.width - windowRect.width) * 0.5f;
            windowRect.y = (Screen.height - windowRect.height) * 0.5f;

            Color oc = GUI.color, occ = GUI.contentColor, obc = GUI.backgroundColor;
            int od = GUI.depth;
            try
            {
                GUI.depth = -20000;
                float a = Mathf.Clamp01(authAlpha);

                // Затемнение как у карточки загрузки: сцена читается, окно в фокусе.
                GUI.color = new Color(0.016f, 0.024f, 0.040f, 0.42f * a);
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
                GUI.color = new Color(1f, 1f, 1f, a);

                windowRect = GUI.Window(9101, windowRect, DrawWindow, GUIContent.none, AuthWindowStyle());

                // Стрелка рисуется ОТДЕЛЬНЫМ слоем с меньшей глубиной (-21000):
                // Unity IMGUI рисует содержимое GUI.Window поверх обычных контролов
                // той же глубины, поэтому на -20000 стрелка оказалась бы под окном.
                GUI.depth = -21000;
                DrawAuthCursor();
            }
            finally { GUI.color = oc; GUI.contentColor = occ; GUI.backgroundColor = obc; GUI.depth = od; }
        }

        private void DrawWindow(int id)
        {
            EnsureAuthVisuals();

            float w = windowRect.width;
            float h = windowRect.height;
            float a = Mathf.Clamp01(authAlpha);

            // 1. Размытая подложка камеры — первой, под контролами (рецепт MainWindow).
            bool glass = authGlass != null && authGlass.HasRecentCapture;
            if (glass)
                authGlass.DrawWindow(new Rect(0f, 0f, w, h), a);

            // 2. Скруглённая полупрозрачная поверхность + верхний блик + левый кейлайн.
            GUI.color = new Color(1f, 1f, 1f, a * (glass ? 0.82f : 1f));
            UIThemeStyleRender.DrawNineSliceAuto(new Rect(0f, 0f, w, h), authSurfaceTex);

            GUI.color = new Color(1f, 1f, 1f, 0.12f * a);
            GUI.DrawTexture(
                new Rect(16f, 1f, Mathf.Max(0f, w - 32f), 1f),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true);
            GUI.color = new Color(1f, 1f, 1f, 0.035f * a);
            GUI.DrawTexture(
                new Rect(1f, 12f, 1f, Mathf.Max(0f, h - 24f)),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true);

            GUI.color = new Color(1f, 1f, 1f, a);

            // 3. Шапка: продуктовый знак + заголовок, как в главном меню.
            ProductBrandStyle.DrawIcon(
                new Rect(20f, 14f, 28f, 28f),
                "IW",
                UIThemeStyleRender.TextHeader);

            GUI.Label(new Rect(58f, 13f, 300f, 20f), Loc.T("Authorize"),
                AuthLabel(15, FontStyle.Bold, TextAnchor.MiddleLeft, UIThemeStyleRender.TextHeader, false));
            GUI.Label(new Rect(58f, 31f, 300f, 14f), Loc.T("Insightware License Access"),
                AuthLabel(10, FontStyle.Normal, TextAnchor.MiddleLeft, UIThemeStyleRender.TextMuted, false));

            // Разделитель + акцентный рельс под шапкой.
            GUI.color = new Color(1f, 1f, 1f, 0.08f * a);
            GUI.DrawTexture(new Rect(20f, 52f, Mathf.Max(0f, w - 40f), 1f), Texture2D.whiteTexture);
            Color accentRail = UIThemeStyleRender.Accent;
            accentRail.a = 0.72f * a;
            GUI.color = accentRail;
            GUI.DrawTexture(new Rect(20f, 51f, 76f, 2f), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, a);

            // 4. Описание.
            GUI.Label(new Rect(20f, 62f, Mathf.Max(0f, w - 40f), 30f),
                Loc.T("Lifetime and timed keys are supported. A timed key starts counting down when you activate it."),
                AuthLabel(10, FontStyle.Normal, TextAnchor.UpperLeft, UIThemeStyleRender.TextMuted, true));

            // 5. HWID в стеклянном чипе.
            Rect chip = new Rect(20f, 98f, Mathf.Max(0f, w - 40f), 24f);
            GUI.color = new Color(1f, 1f, 1f, 0.9f * a);
            UIThemeStyleRender.DrawNineSliceAuto(chip, authChipTex);
            GUI.color = new Color(1f, 1f, 1f, a);

            string shownHwid = string.IsNullOrEmpty(hwid)
                ? "..."
                : hwid.Substring(0, 12) + "..." + hwid.Substring(hwid.Length - 6);
            GUI.Label(new Rect(chip.x + 10f, chip.y, chip.width - 20f, chip.height),
                Loc.T("HWID  ") + shownHwid,
                AuthLabel(10, FontStyle.Normal, TextAnchor.MiddleLeft, UIThemeStyleRender.TextMuted, false));

            // 6. Поле ввода ключа.
            GUI.SetNextControlName("InsightwareLicenseInput");
            licenseInput = GUI.TextField(
                new Rect(20f, 132f, Mathf.Max(0f, w - 40f), 34f),
                licenseInput ?? "",
                AuthFieldStyle());

            // 7. Статус.
            if (!string.IsNullOrEmpty(statusMessage))
            {
                Color c = statusError
                    ? new Color(0.90f, 0.42f, 0.46f, 0.95f)
                    : UIThemeStyleRender.TextMuted;
                GUI.Label(new Rect(20f, 172f, Mathf.Max(0f, w - 40f), 40f), Loc.T(statusMessage),
                    AuthLabel(10, FontStyle.Normal, TextAnchor.MiddleCenter, c, true));
            }

            // 8. Кнопки.
            float half = Mathf.Max(0f, (w - 48f) * 0.5f);
            bool interactable = !checking;

            if (AuthGlassButton(new Rect(20f, 220f, half, 28f), "Paste key", interactable))
                licenseInput = GUIUtility.systemCopyBuffer ?? "";

            if (AuthGlassButton(new Rect(28f + half, 220f, half, 28f), "Copy HWID", interactable))
                GUIUtility.systemCopyBuffer = hwid ?? "";

            Rect authorizeRect = new Rect(20f, 256f, Mathf.Max(0f, w - 40f), 36f);
            bool valid = IsValidFormat(licenseInput);
            if (interactable && valid)
            {
                if (UIThemeStyleRender.DrawButton(authorizeRect, "Authorize", UIThemeStyleRender.Accent))
                    Submit();
            }
            else
            {
                AuthGlassButton(authorizeRect, checking ? "Checking..." : "Authorize", false);
            }

            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.DragWindow(new Rect(0f, 0f, w, 48f));
        }

        private void Submit()
        {
            if (checking) return;
            string key = NormalizeKey(licenseInput);
            if (!IsValidFormat(key))
            {
                try { S.NoteInvalidAttempt(); } catch { }
                SetStatus("Invalid license format.", true);
                return;
            }

            // Require a verified loader nickname (already active from this session or
            // freshly delivered in the loader's IWH3/IWH2 handoff file for this key).
            string nick = UserNickname;
            string uid = UserUid;
            if (!IsValidNickname(nick) || !IsValidUid(uid))
            {
                string hKey, hNick, hUid;
                ReadHandoff(out hKey, out hNick, out hUid);
                if (string.Equals(hKey, key, StringComparison.Ordinal))
                {
                    if (!IsValidNickname(nick) && IsValidNickname(hNick))
                        nick = hNick;
                    if (!IsValidUid(uid) && IsValidUid(hUid))
                        uid = hUid;
                }
            }

            if (!IsValidNickname(nick))
            {
                EngageCicadaNicknameBlock("submit_missing_nickname", true);
                return;
            }

            StartCoroutine(SubmitRoutine(key, nick, uid));
        }

        private IEnumerator SubmitRoutine(string key, string nickname, string uid)
        {
            checking = true;
            SetStatus("Checking license...", false);
            Outcome o = null;
            yield return StartCoroutine(RunVerify(key, nickname, uid, delegate (Outcome r) { o = r; }));
            checking = false;

            if (o.Verdict == Verdict.Valid) { Accept(key, nickname, uid, o); yield break; }
            if (o.Verdict == Verdict.Invalid) { try { S.NoteInvalidAttempt(); } catch { } }
            SetStatus(o.Verdict == Verdict.Network
                ? "Could not reach GitHub: " + Short(o.Message)
                : o.Message, true);
        }
    }
}
