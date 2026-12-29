using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;

namespace Sts2TurnRewind;

internal static class ReflectionHelper
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // CombatManager
    internal static readonly FieldInfo? CmTurnState = typeof(CombatManager).GetField("_turnState", AnyInstance);
    internal static readonly FieldInfo? CmTurnLoopTask = typeof(CombatManager).GetField("_turnLoopTask", AnyInstance);
    internal static readonly FieldInfo? CmCardOrPotionEffectDepth = typeof(CombatManager).GetField("_cardOrPotionEffectDepth", AnyInstance);
    internal static readonly PropertyInfo? CmPlayerActionsDisabled = typeof(CombatManager).GetProperty("PlayerActionsDisabled", AnyInstance);
    internal static readonly MethodInfo? CmAwaitTurnEndAndSwitchSides = typeof(CombatManager).GetMethod("AwaitTurnEndAndSwitchSides", AnyInstance);
    internal static readonly MethodInfo? CmStartTurn = typeof(CombatManager).GetMethod("StartTurn", AnyInstance);
    internal static readonly MethodInfo? CmSetupPlayerTurn = typeof(CombatManager).GetMethod("SetupPlayerTurn", AnyInstance);
    internal static readonly MethodInfo? CmRunAutoPrePlayPhase = typeof(CombatManager).GetMethod("RunAutoPrePlayPhase", AnyInstance);

    // CombatState
    internal static readonly FieldInfo? CsAllies = typeof(CombatState).GetField("_allies", AnyInstance);
    internal static readonly FieldInfo? CsEnemies = typeof(CombatState).GetField("_enemies", AnyInstance);
    internal static readonly FieldInfo? CsEscapedCreatures = typeof(CombatState).GetField("_escapedCreatures", AnyInstance);
    internal static readonly FieldInfo? CsAllCards = typeof(CombatState).GetField("_allCards", AnyInstance);
    internal static readonly FieldInfo? CsNextCreatureId = typeof(CombatState).GetField("_nextCreatureId", AnyInstance);

    // CombatHistory
    internal static readonly FieldInfo? ChEntries = typeof(CombatHistory).GetField("_entries", AnyInstance);
    internal static readonly FieldInfo? ChChanged = typeof(CombatHistory).GetField("Changed", AnyInstance);

    // Creature
    internal static readonly PropertyInfo? CreatureBlock = typeof(Creature).GetProperty("Block", AnyInstance);

    // PlayerCombatState
    internal static readonly PropertyInfo? PcsTurnNumber = typeof(PlayerCombatState).GetProperty("TurnNumber", AnyInstance);
    internal static readonly FieldInfo? PcsArrows = typeof(PlayerCombatState).GetField("_arrows", AnyInstance);
    internal static readonly FieldInfo? PcsArrowsChanged = typeof(PlayerCombatState).GetField("ArrowsChanged", AnyInstance);
    internal static readonly FieldInfo? PcsPets = typeof(PlayerCombatState).GetField("_pets", AnyInstance);

    // MonsterMoveStateMachine
    internal static readonly FieldInfo? MmsmCurrentState = typeof(MonsterMoveStateMachine).GetField("_currentState", AnyInstance);
    internal static readonly FieldInfo? MmsmPerformedFirstMove = typeof(MonsterMoveStateMachine).GetField("_performedFirstMove", AnyInstance);

    // MonsterModel
    internal static readonly PropertyInfo? MmNextMove = typeof(MonsterModel).GetProperty("NextMove", AnyInstance);
    internal static readonly PropertyInfo? MmSpawnedThisTurn = typeof(MonsterModel).GetProperty("SpawnedThisTurn", AnyInstance);

    // PowerModel
    internal static readonly PropertyInfo? PmOwner = typeof(PowerModel).GetProperty("Owner", AnyInstance);
    internal static readonly PropertyInfo? PmTarget = typeof(PowerModel).GetProperty("Target", AnyInstance);
    internal static readonly PropertyInfo? PmApplier = typeof(PowerModel).GetProperty("Applier", AnyInstance);

    // RelicModel
    internal static readonly MethodInfo? RelicInvokeDisplayAmountChanged = typeof(RelicModel).GetMethod("InvokeDisplayAmountChanged", AnyInstance);

    // RunManager
    internal static readonly PropertyInfo? RmState = typeof(RunManager).GetProperty("State", AnyInstance);
    internal static readonly PropertyInfo? RmHasRunEnded = typeof(RunManager).GetProperty("HasRunEnded", AnyInstance);
    internal static readonly FieldInfo? RmRunHistoryWasUploaded = typeof(RunManager).GetField("_runHistoryWasUploaded", AnyInstance);

    // NPlayerHand
    internal static readonly MethodInfo? HandCancelSelection = typeof(NPlayerHand).GetMethod("CancelHandSelectionIfNecessary", AnyInstance);
    internal static readonly MethodInfo? HandRefreshLayout = typeof(NPlayerHand).GetMethod("RefreshLayout", AnyInstance);
    internal static readonly MethodInfo? HandAnimEnable = typeof(NPlayerHand).GetMethod("AnimEnable", AnyInstance);

    internal static RunState? GetRunState() => RmState?.GetValue(RunManager.Instance) as RunState;

    // NCombatUi
    internal static readonly MethodInfo? CombatUiAnimIn = typeof(NCombatUi).GetMethod("AnimIn", AnyInstance);

    // NEndTurnButton
    internal static readonly FieldInfo? EndTurnButtonState = typeof(NEndTurnButton).GetField("_state", AnyInstance);
    internal static readonly MethodInfo? EndTurnButtonSetState = typeof(NEndTurnButton).GetMethod("SetState", AnyInstance);

    internal static bool IsEndTurnButtonHidden(NEndTurnButton? btn)
    {
        if (btn == null || !GodotObject.IsInstanceValid(btn) || !btn.Visible)
        {
            return true;
        }
        var stateVal = EndTurnButtonState?.GetValue(btn);
        // NEndTurnButton.State: Enabled = 0, Disabled = 1, Hidden = 2
        return stateVal != null && Convert.ToInt32(stateVal) == 2;
    }

    internal static void SetEndTurnButtonEnabled(NEndTurnButton? btn)
    {
        if (btn == null || !GodotObject.IsInstanceValid(btn) || EndTurnButtonSetState == null)
        {
            return;
        }
        var stateType = EndTurnButtonState?.FieldType;
        if (stateType != null)
        {
            // State.Enabled = 0 (triggers AnimIn + Enable when transitioning from Hidden)
            object enabledState = Enum.ToObject(stateType, 0);
            EndTurnButtonSetState.Invoke(btn, new[] { enabledState });
        }
    }

    // NCreature
    internal static readonly FieldInfo? NCreatureStateDisplay = typeof(NCreature).GetField("_stateDisplay", AnyInstance);
    internal static readonly PropertyInfo? NCreatureDeathAnimCancelToken = typeof(NCreature).GetProperty("DeathAnimCancelToken", AnyInstance);

    // NCombatRoom
    internal static readonly FieldInfo? CombatRoomRemovingCreatureNodes = typeof(NCombatRoom).GetField("_removingCreatureNodes", AnyInstance);

    // NOrbManager
    internal static readonly FieldInfo? OrbManagerOrbs = typeof(NOrbManager).GetField("_orbs", AnyInstance);
    internal static readonly FieldInfo? OrbManagerContainer = typeof(NOrbManager).GetField("_orbContainer", AnyInstance);

    // NGameOverScreen
    internal static readonly FieldInfo? GameOverHistory = typeof(NGameOverScreen).GetField("_history", AnyInstance);
    internal static readonly FieldInfo? GameOverCreatureContainer = typeof(NGameOverScreen).GetField("_creatureContainer", AnyInstance);

    /// <summary>
    /// Captures primitive/value/string/enum fields declared on a subclass (e.g. RelicModel or MonsterModel subclasses)
    /// so combat-local counters/flags can be restored in-place without breaking UI event subscriptions.
    /// </summary>
    internal static List<(FieldInfo Field, object? Value)> CaptureSubclassValueFields(object instance, Type stopAtBaseType)
    {
        var result = new List<(FieldInfo, object?)>();
        var current = instance.GetType();
        while (current != null && current != stopAtBaseType && current != typeof(object))
        {
            foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.IsInitOnly || field.IsLiteral)
                {
                    continue;
                }

                var ft = field.FieldType;
                if (typeof(Delegate).IsAssignableFrom(ft))
                {
                    continue;
                }

                if (ft.IsPrimitive || ft.IsEnum || ft == typeof(decimal) || ft == typeof(string) ||
                    (Nullable.GetUnderlyingType(ft) is Type nt && (nt.IsPrimitive || nt.IsEnum || nt == typeof(decimal))))
                {
                    result.Add((field, field.GetValue(instance)));
                }
            }

            current = current.BaseType;
        }

        return result;
    }

    internal static void RestoreSubclassValueFields(object instance, List<(FieldInfo Field, object? Value)> fields)
    {
        foreach (var (field, value) in fields)
        {
            try
            {
                field.SetValue(instance, value);
            }
            catch (Exception ex)
            {
                ModEntry.Logger.Warn($"Failed to restore field {field.DeclaringType?.Name}.{field.Name}: {ex.Message}");
            }
        }
    }

    internal static object? GetTurnState() => CmTurnState?.GetValue(CombatManager.Instance);

    internal static void SetTurnStateProperty(object turnState, string propName, object? value)
    {
        var prop = turnState.GetType().GetProperty(propName, AnyInstance);
        prop?.SetValue(turnState, value);
    }

    internal static object? GetTurnStateProperty(object turnState, string propName)
    {
        var prop = turnState.GetType().GetProperty(propName, AnyInstance);
        return prop?.GetValue(turnState);
    }

    internal static RunHistory? GetGameOverHistory(NGameOverScreen screen)
    {
        return GameOverHistory?.GetValue(screen) as RunHistory;
    }
}
