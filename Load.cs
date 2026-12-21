using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using RepoInsighware;
using Insightware.Styles;
using Insightware;

namespace Insighware.Load
{
    [BepInPlugin("ins.insert.insightware", "Insightware", "1.0")]
    public class InsightwareLoader : BaseUnityPlugin
    {
        private Harmony harmony;

        private void Awake()
        {
            try
            {
                bool connected = Sentinel_Cicada_Cerbe.SCC.D(
                    message => Logger.LogInfo(message)
                );

                if (!connected)
                    Logger.LogError("[SCC] Diagnostic failed.");
            }
            catch (System.Exception ex)
            {
                Logger.LogError("[SCC] Connection error: " + ex);
            }

            SceneManager.sceneLoaded += OnSceneLoaded;
            harmony = new Harmony("ins.insert.insightware");
            harmony.PatchAll();
        }
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (GameObject.Find("Insightware_Menu") != null)
                return;
            GameObject obj = new GameObject("Insightware_Menu");
            DontDestroyOnLoad(obj);
            obj.AddComponent<RepoInsighware.MainController>();
            Logger.LogInfo($"Insightware menu initialized in scene {scene.name}. Press Insert to toggle.");
        }
    }
}