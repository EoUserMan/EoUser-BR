using System;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace EoUserBRBadge;

[BepInPlugin(PluginId, "EoUser-BR Verified Badge", PluginVersion)]
public sealed class Plugin : BasePlugin
{
    public const string PluginId = "br.eouser.eouserbr.verifiedbadge";
    public const string PluginVersion = "0.1.0";

    internal static BepInEx.Logging.ManualLogSource Logger = null!;

    public override void Load()
    {
        Logger = Log;
        try
        {
            ClassInjector.RegisterTypeInIl2Cpp<BadgeOverlay>();

            var root = new GameObject("EoUserBRVerifiedBadge");
            root.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(root);
            root.AddComponent<BadgeOverlay>();

            Logger.LogInfo("[EoUser-BR] Client badge renderer loaded.");
        }
        catch (Exception ex)
        {
            Logger.LogError("[EoUser-BR] Could not start client badge renderer: " + ex);
            throw;
        }
    }
}