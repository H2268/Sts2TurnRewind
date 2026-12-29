using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2TurnRewind;

/// <summary>
/// Harmony patches to attach the combat rewind HUD, defeat-screen rewind button,
/// controller focus navigation wiring, keyboard shortcuts (F4 / Backspace),
/// and clean up snapshots when a run ends.
/// </summary>
[HarmonyPatch]
internal static class Patches
{
    [HarmonyPatch(typeof(NCombatUi), nameof(NCombatUi.Activate))]
    [HarmonyPostfix]
    private static void NCombatUi_Activate_Postfix(NCombatUi __instance, CombatState state)
    {
        if (!TurnRewindManager.IsSingleplayerCombat(state))
        {
            return;
        }

        RewindHudController.AttachTo(__instance);
    }

    [HarmonyPatch(typeof(NCombatRoom), nameof(NCombatRoom.UpdateCreatureNavigation))]
    [HarmonyPostfix]
    private static void NCombatRoom_UpdateCreatureNavigation_Postfix(NCombatRoom __instance)
    {
        RewindHudController.ActiveInstance?.UpdateControllerFocusNeighbors(__instance);
    }

    [HarmonyPatch(typeof(NCombatRoom), nameof(NCombatRoom.RestrictControllerNavigation), new[] { typeof(IEnumerable<Control>) })]
    [HarmonyPostfix]
    private static void NCombatRoom_RestrictControllerNavigation_Postfix()
    {
        RewindHudController.ActiveInstance?.SetControllerNavigationRestricted(true);
    }

    [HarmonyPatch(typeof(NCombatRoom), nameof(NCombatRoom.EnableControllerNavigation))]
    [HarmonyPostfix]
    private static void NCombatRoom_EnableControllerNavigation_Postfix()
    {
        RewindHudController.ActiveInstance?.SetControllerNavigationRestricted(false);
    }

    [HarmonyPatch(typeof(NPlayerHand), "RefreshLayout")]
    [HarmonyPostfix]
    private static void NPlayerHand_RefreshLayout_Postfix(NPlayerHand __instance)
    {
        RewindHudController.ActiveInstance?.WireHandDownNeighbors(__instance);
    }

    [HarmonyPatch(typeof(NCombatUi), nameof(NCombatUi._Input))]
    [HarmonyPostfix]
    private static void NCombatUi_Input_Postfix(NCombatUi __instance, InputEvent inputEvent)
    {
        if (inputEvent is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
        {
            return;
        }

        if (keyEvent.Keycode != Key.F4 && keyEvent.Keycode != Key.Backspace)
        {
            return;
        }

        // If defeat screen is currently open on top, handle Game Over rewind (only before clicking Continue)
        if (NOverlayStack.Instance?.Peek() is NGameOverScreen gameOverScreen)
        {
            var history = ReflectionHelper.GetGameOverHistory(gameOverScreen);
            if ((history == null || !history.Win) &&
                RewindHudController.IsGameOverRewindVisible(gameOverScreen) &&
                TurnRewindManager.CanRewindFromGameOver())
            {
                TurnRewindManager.RewindFromGameOver(gameOverScreen);
                __instance.GetViewport()?.SetInputAsHandled();
            }
            return;
        }

        // Otherwise handle in-combat rewind
        if (!TurnRewindManager.CanRewindInCombat())
        {
            return;
        }

        if (keyEvent.Keycode == Key.F4)
        {
            TurnRewindManager.RewindCurrentTurn();
            __instance.GetViewport()?.SetInputAsHandled();
        }
        else if (keyEvent.Keycode == Key.Backspace)
        {
            TurnRewindManager.RewindPreviousTurn();
            __instance.GetViewport()?.SetInputAsHandled();
        }
    }

    [HarmonyPatch(typeof(NGameOverScreen), nameof(NGameOverScreen._Ready))]
    [HarmonyPostfix]
    private static void NGameOverScreen_Ready_Postfix(NGameOverScreen __instance)
    {
        var history = ReflectionHelper.GetGameOverHistory(__instance);
        if (history != null && history.Win)
        {
            return;
        }

        if (!TurnRewindManager.CanRewindFromGameOver())
        {
            return;
        }

        RewindHudController.AttachToGameOverScreen(__instance);
    }

    [HarmonyPatch(typeof(NGameOverScreen), "OpenSummaryScreen")]
    [HarmonyPostfix]
    private static void NGameOverScreen_OpenSummaryScreen_Postfix(NGameOverScreen __instance)
    {
        RewindHudController.HideGameOverRewindButton(__instance);
    }

    [HarmonyPatch(typeof(CombatManager), "SetupPlayerTurn")]
    [HarmonyPrefix]
    private static void CombatManager_SetupPlayerTurn_Prefix(object turnState, Player player)
    {
        TurnRewindManager.OnBeforeSetupPlayerTurn(turnState, player);
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    [HarmonyPrefix]
    private static void RunManager_CleanUp_Prefix()
    {
        TurnRewindManager.ClearSnapshots();
    }
}
