using HarmonyLib;
using RepoInsighware;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Insightware.Bypass.RepoInsighware
{
    /// <summary>
    /// Shared, lazily-resolved reflection state for ModdedCheck bypass.
    /// Failures are swallowed — patches are skipped via Prepare() if resolution fails,
    /// so a broken build never crashes the game.
    /// </summary>
    internal static class ModdedCheckShared
    {
        internal static Type Type;       // ModdedCheck
        internal static Type ModDataListType;
        internal static FieldInfo StateField;   // moddedState
        internal static object VanillaValue;    // boxed ModdedState.Vanilla
        private static bool s_done;

        internal static void Resolve()
        {
            if (s_done) return;
            s_done = true;
            try
            {
                Type = InsightwarePatchUtil.FindType("ModdedCheck")
                       ?? AccessTools.TypeByName("ModdedCheck");
                if (Type == null) return;

                StateField = Type.GetField("moddedState",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

                // Resolve enum by name (not ordinal) so a reordered enum can't break us.
                Type stateEnum = StateField?.FieldType
                                 ?? Type.GetNestedType("ModdedState", BindingFlags.Public | BindingFlags.NonPublic);
                if (stateEnum != null && stateEnum.IsEnum)
                {
                    try { VanillaValue = Enum.Parse(stateEnum, "Vanilla"); }
                    catch { VanillaValue = Enum.ToObject(stateEnum, 1); }
                }

                Type modData = Type.GetNestedType("ModData", BindingFlags.Public | BindingFlags.NonPublic);
                if (modData != null)
                    ModDataListType = typeof(List<>).MakeGenericType(modData);
            }
            catch { /* swallow — Prepare() will report unavailable */ }
        }

        internal static MethodInfo Find(string name, params Type[] args)
        {
            Resolve();
            if (Type == null) return null;
            return Type.GetMethod(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                binder: null, types: args, modifiers: null);
        }

        internal static void ForceVanillaState()
        {
            try { StateField?.SetValue(null, VanillaValue); } catch { }
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    //  IsModded(bool skipCache = false)  →  false
    //  Main fix: the old patch used Type.EmptyTypes and couldn't find the
    //  method because the real signature has one bool parameter.
    // ─────────────────────────────────────────────────────────────────────
    [HarmonyPatch]
    internal static class IW_ModdedCheckIsModdedPatch
    {
        private static MethodBase s_target;

        static bool Prepare()
        {
            s_target = ModdedCheckShared.Find("IsModded", typeof(bool))
                       ?? ModdedCheckShared.Find("IsModded");
            return s_target != null;
        }

        static MethodBase TargetMethod() => s_target;

        static bool Prefix(ref bool __result)
        {
            __result = false;
            // Keep the cached enum in sync in case the game reads it directly.
            ModdedCheckShared.ForceVanillaState();
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    //  GetModdedState(bool skipCache = false)  →  ModdedState.Vanilla
    //  Without this, GetModdedState returns the untouched cache and the
    //  game still sees Modded/Unknown even with IsModded patched.
    // ─────────────────────────────────────────────────────────────────────
    [HarmonyPatch]
    internal static class IW_ModdedCheckGetModdedStatePatch
    {
        private static MethodBase s_target;

        static bool Prepare()
        {
            s_target = ModdedCheckShared.Find("GetModdedState", typeof(bool))
                       ?? ModdedCheckShared.Find("GetModdedState");
            return s_target != null && ModdedCheckShared.VanillaValue != null;
        }

        static MethodBase TargetMethod() => s_target;

        static bool Prefix(ref object __result)
        {
            __result = ModdedCheckShared.VanillaValue;
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    //  GetLoadedMods()  →  empty List<ModData>
    // ─────────────────────────────────────────────────────────────────────
    [HarmonyPatch]
    internal static class IW_ModdedCheckGetLoadedModsPatch
    {
        private static MethodBase s_target;

        static bool Prepare()
        {
            s_target = ModdedCheckShared.Find("GetLoadedMods");
            return s_target != null;
        }

        static MethodBase TargetMethod() => s_target;

        static bool Prefix(ref object __result)
        {
            __result = ModdedCheckShared.ModDataListType != null
                ? Activator.CreateInstance(ModdedCheckShared.ModDataListType)
                : null;
            return false;
        }
    }
}