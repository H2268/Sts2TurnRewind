using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace Sts2TurnRewind;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public const string ModId = "Sts2TurnRewind";
    internal static readonly Logger Logger = new(ModId, LogType.Generic);
    private static Harmony? _harmony;
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        Logger.Info("Initializing Sts2TurnRewind...");

        try
        {
            _harmony = new Harmony("com.antigravity.sts2.turnrewind");
            _harmony.PatchAll(Assembly.GetExecutingAssembly());

            CombatManager.Instance.CombatSetUp += TurnRewindManager.OnCombatSetUp;
            CombatManager.Instance.TurnStarted += TurnRewindManager.OnTurnStarted;
            CombatManager.Instance.CombatWon += TurnRewindManager.OnCombatWon;

            Logger.Info("Sts2TurnRewind initialized successfully.");
        }
        catch (Exception ex)
        {
            Logger.Error($"Sts2TurnRewind failed to initialize: {ex}");
        }
    }
}
