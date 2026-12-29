using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2TurnRewind;

internal static class TurnRewindManager
{
    private const int MaxSnapshots = 60;
    private static readonly List<TurnSnapshot> Snapshots = new();
    private static bool _isRestoring;
    private static PlayerCombatState? _waitingPcs;
    private static CombatState? _waitingCombatState;
    private static bool _waitingShouldCaptureOnPlay;
    private static TurnSnapshot? _pendingPreSetupSnapshot;

    internal static event Action? StateChanged;
    internal static event Action<string>? ToastRequested;

    internal static int SnapshotCount => Snapshots.Count;
    internal static TurnSnapshot? CurrentTurnSnapshot => Snapshots.Count > 0 ? Snapshots[^1] : null;
    internal static TurnSnapshot? PreviousTurnSnapshot => Snapshots.Count > 1 ? Snapshots[^2] : null;

    internal static bool IsSingleplayerCombat(CombatState? state)
    {
        if (state == null)
        {
            return false;
        }

        if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
        {
            return false;
        }

        if (RunManager.Instance.NetService.Type == NetGameType.Replay)
        {
            return false;
        }

        return state.Players.Count == 1;
    }

    internal static bool CanRewindInCombat()
    {
        if (_isRestoring || Snapshots.Count == 0)
        {
            return false;
        }

        var cm = CombatManager.Instance;
        if (!cm.IsInProgress || cm.IsEnding || cm.IsAboutToLose)
        {
            return false;
        }

        if (cm.EndingPlayerTurnPhaseOne || cm.EndingPlayerTurnPhaseTwo)
        {
            return false;
        }

        var state = cm.DebugOnlyGetState();
        if (!IsSingleplayerCombat(state) || state!.CurrentSide != CombatSide.Player)
        {
            return false;
        }

        var player = LocalContext.GetMe(state);
        if (player?.PlayerCombatState == null || player.PlayerCombatState.Phase != PlayerTurnPhase.Play)
        {
            return false;
        }

        if (RunManager.Instance.ActionQueueSet.AreAnyPlayerDrivenActionsBeingExecuted())
        {
            return false;
        }

        if ((NOverlayStack.Instance?.ScreenCount ?? 0) > 0)
        {
            return false;
        }

        if (NCombatRoom.Instance?.Ui?.Hand?.IsInCardSelection == true)
        {
            return false;
        }

        return true;
    }

    internal static bool CanRewindPreviousTurn() => CanRewindInCombat() && Snapshots.Count > 1;

    internal static bool CanRewindFromGameOver()
    {
        if (_isRestoring || Snapshots.Count == 0)
        {
            return false;
        }

        if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
        {
            return false;
        }

        return ReflectionHelper.GetRunState()?.CurrentRoom is CombatRoom && NCombatRoom.Instance != null;
    }

    internal static void ClearSnapshots()
    {
        CancelPendingPhaseCapture();
        _pendingPreSetupSnapshot = null;
        Snapshots.Clear();
        StateChanged?.Invoke();
    }

    private static void CancelPendingPhaseCapture()
    {
        if (_waitingPcs != null)
        {
            _waitingPcs.PlayerTurnPhaseChanged -= OnPendingPlayerTurnPhaseChanged;
            _waitingPcs = null;
            _waitingCombatState = null;
            _waitingShouldCaptureOnPlay = false;
        }
    }

    private static void WatchPhaseUntilPlay(PlayerCombatState pcs, CombatState? state, bool captureOnPlay)
    {
        CancelPendingPhaseCapture();
        _waitingPcs = pcs;
        _waitingCombatState = state;
        _waitingShouldCaptureOnPlay = captureOnPlay;
        pcs.PlayerTurnPhaseChanged += OnPendingPlayerTurnPhaseChanged;
    }

    private static void OnPendingPlayerTurnPhaseChanged()
    {
        var pcs = _waitingPcs;
        var state = _waitingCombatState;
        bool shouldCapture = _waitingShouldCaptureOnPlay;
        if (pcs == null)
        {
            CancelPendingPhaseCapture();
            return;
        }

        if (pcs.Phase == PlayerTurnPhase.Play)
        {
            CancelPendingPhaseCapture();
            if (shouldCapture && state != null && !_isRestoring && state.CurrentSide == CombatSide.Player && IsSingleplayerCombat(state))
            {
                CaptureAndStoreSnapshot(state);
            }
            else
            {
                StateChanged?.Invoke();
            }
        }
    }

    internal static void OnBeforeSetupPlayerTurn(object turnState, Player player)
    {
        if (_isRestoring)
        {
            return;
        }

        var state = ReflectionHelper.GetTurnStateProperty(turnState, "State") as CombatState;
        if (state == null || state.CurrentSide != CombatSide.Player || !IsSingleplayerCombat(state))
        {
            return;
        }

        if (player != LocalContext.GetMe(state))
        {
            return;
        }

        try
        {
            _pendingPreSetupSnapshot = CaptureSnapshot(state, isPreSetup: true);
        }
        catch (Exception ex)
        {
            _pendingPreSetupSnapshot = null;
            ModEntry.Logger.Error($"Failed to capture pre-setup TurnSnapshot: {ex}");
        }
    }

    internal static void OnCombatSetUp(CombatState state)
    {
        ClearSnapshots();
    }

    internal static void OnCombatWon(CombatRoom room)
    {
        ClearSnapshots();
    }

    internal static void OnTurnStarted(CombatState state)
    {
        if (_isRestoring || state.CurrentSide != CombatSide.Player || !IsSingleplayerCombat(state))
        {
            return;
        }

        CancelPendingPhaseCapture();

        var player = LocalContext.GetMe(state);
        var pcs = player?.PlayerCombatState;
        if (pcs == null)
        {
            return;
        }

        // If a start-of-turn relic/power/card is paused waiting for player choice (e.g. Gambling Chip, Toolbox,
        // Choices Paradox, Tools of the Trade, Mayhem -> choice), Phase is still Start/AutoPrePlay.
        // Store the pre-SetupPlayerTurn snapshot so rewinding to this turn replays the start-of-turn choice cleanly!
        if (pcs.Phase != PlayerTurnPhase.Play)
        {
            var preSetup = _pendingPreSetupSnapshot;
            _pendingPreSetupSnapshot = null;

            if (preSetup != null &&
                preSetup.RoundNumber == state.RoundNumber &&
                preSetup.PlayerTurnNumber == pcs.TurnNumber)
            {
                StoreSnapshot(preSetup);
                WatchPhaseUntilPlay(pcs, state, captureOnPlay: false);
                ModEntry.Logger.Info($"Turn {pcs.TurnNumber} started in Phase={pcs.Phase}; stored pre-setup snapshot so interactive start-of-turn relics/effects replay on rewind.");
                return;
            }

            // Fallback if pre-setup snapshot was unavailable
            WatchPhaseUntilPlay(pcs, state, captureOnPlay: true);
            ModEntry.Logger.Info($"Turn {pcs.TurnNumber} started in Phase={pcs.Phase}; deferring snapshot until PlayerTurnPhase.Play.");
            return;
        }

        _pendingPreSetupSnapshot = null;
        CaptureAndStoreSnapshot(state);
    }

    private static void CaptureAndStoreSnapshot(CombatState state)
    {
        try
        {
            var snapshot = CaptureSnapshot(state, isPreSetup: false);
            if (snapshot != null)
            {
                StoreSnapshot(snapshot);
            }
        }
        catch (Exception ex)
        {
            ModEntry.Logger.Error($"Failed to capture TurnSnapshot: {ex}");
        }
    }

    private static void StoreSnapshot(TurnSnapshot snapshot)
    {
        // Avoid duplicate snapshot for the same round+turn if TurnStarted ever re-fires
        if (Snapshots.Count > 0 &&
            Snapshots[^1].RoundNumber == snapshot.RoundNumber &&
            Snapshots[^1].PlayerTurnNumber == snapshot.PlayerTurnNumber)
        {
            Snapshots[^1] = snapshot;
        }
        else
        {
            Snapshots.Add(snapshot);
            if (Snapshots.Count > MaxSnapshots)
            {
                Snapshots.RemoveAt(0);
            }
        }

        ModEntry.Logger.Info($"Captured TurnSnapshot: Round {snapshot.RoundNumber}, Turn {snapshot.PlayerTurnNumber}, PreSetup={snapshot.IsPreSetupSnapshot} (total: {Snapshots.Count})");
        StateChanged?.Invoke();
    }

    internal static bool RewindCurrentTurn()
    {
        if (!CanRewindInCombat())
        {
            ToastRequested?.Invoke("当前无法倒退（请等待动画/行动结束）");
            return false;
        }

        var snapshot = Snapshots[^1];
        var state = CombatManager.Instance.DebugOnlyGetState()!;
        bool ok = RestoreSnapshotInPlace(state, snapshot, fromGameOver: false);
        if (ok)
        {
            if (snapshot.IsPreSetupSnapshot && LocalContext.GetMe(state) is Player player)
            {
                TaskHelper.RunSafely(ReplayPlayerTurnSetupAsync(state, player));
            }
            ToastRequested?.Invoke($"已重开 第 {snapshot.PlayerTurnNumber} 回合");
        }
        return ok;
    }

    internal static bool RewindPreviousTurn()
    {
        if (!CanRewindInCombat())
        {
            ToastRequested?.Invoke("当前无法倒退（请等待动画/行动结束）");
            return false;
        }

        if (Snapshots.Count <= 1)
        {
            ToastRequested?.Invoke("已经是第 1 回合，按 F4 可重开本回合");
            return false;
        }

        // Restore the previous turn first; only pop the current turn snapshot if restore succeeds
        var target = Snapshots[^2];
        var state = CombatManager.Instance.DebugOnlyGetState()!;
        bool ok = RestoreSnapshotInPlace(state, target, fromGameOver: false);
        if (ok)
        {
            Snapshots.RemoveAt(Snapshots.Count - 1);
            if (target.IsPreSetupSnapshot && LocalContext.GetMe(state) is Player player)
            {
                TaskHelper.RunSafely(ReplayPlayerTurnSetupAsync(state, player));
            }
            ToastRequested?.Invoke($"已倒退回 第 {target.PlayerTurnNumber} 回合开始");
            StateChanged?.Invoke();
        }
        return ok;
    }

    internal static void RewindFromGameOver(NGameOverScreen screen)
    {
        if (!CanRewindFromGameOver())
        {
            ModEntry.Logger.Warn("Cannot rewind from Game Over: no snapshot or not in singleplayer combat.");
            return;
        }

        var room = ReflectionHelper.GetRunState()?.CurrentRoom as CombatRoom;
        var combatRoomNode = NCombatRoom.Instance;
        if (room == null || combatRoomNode == null)
        {
            return;
        }

        var snapshot = Snapshots[^1];
        ModEntry.Logger.Info($"Rewinding from Game Over to Round {snapshot.RoundNumber}, Turn {snapshot.PlayerTurnNumber}...");

        bool startedAsyncReplay = false;
        try
        {
            _isRestoring = true;

            // 1. Reparent all creature visuals back from NGameOverScreen._creatureContainer to their NCreature
            foreach (var creatureNode in combatRoomNode.CreatureNodes.ToList())
            {
                if (GodotObject.IsInstanceValid(creatureNode) && GodotObject.IsInstanceValid(creatureNode.Visuals))
                {
                    if (creatureNode.Visuals.GetParent() != creatureNode)
                    {
                        creatureNode.Visuals.Reparent(creatureNode);
                    }
                    creatureNode.MoveChildSafely(creatureNode.Visuals, 0);
                    creatureNode.Visuals.Position = Vector2.Zero;
                    creatureNode.Visuals.Modulate = Colors.White;
                }
            }

            // 2. Close Game Over screen overlay & ensure OverlayBackstop never blocks mouse input
            if (NOverlayStack.Instance != null && GodotObject.IsInstanceValid(screen))
            {
                NOverlayStack.Instance.Remove(screen);
                screen.QueueFreeSafely();

                if (NOverlayStack.Instance.GetNodeOrNull<Control>("OverlayBackstop") is Control backstop)
                {
                    backstop.MouseFilter = Control.MouseFilterEnum.Ignore;
                    backstop.Modulate = Colors.Transparent;
                }
            }

            // 3. Reset RunManager ended flags
            ReflectionHelper.RmHasRunEnded?.SetValue(RunManager.Instance, false);
            ReflectionHelper.RmRunHistoryWasUploaded?.SetValue(RunManager.Instance, false);

            // 4. Reactivate CombatTurnState
            var cm = CombatManager.Instance;
            var turnState = ReflectionHelper.GetTurnState();
            if (turnState == null)
            {
                ModEntry.Logger.Error("CombatManager._turnState is null during Game Over rewind!");
                return;
            }

            ReflectionHelper.SetTurnStateProperty(turnState, "PendingLoss", null);
            ReflectionHelper.SetTurnStateProperty(turnState, "IsInProgress", true);
            ReflectionHelper.SetTurnStateProperty(turnState, "IsStarting", false);
            ReflectionHelper.SetTurnStateProperty(turnState, "IsEnemyTurnStarted", false);
            ReflectionHelper.SetTurnStateProperty(turnState, "EndingPlayerTurnPhaseOne", false);
            ReflectionHelper.SetTurnStateProperty(turnState, "EndingPlayerTurnPhaseTwo", false);

            // Clear ready sets and create fresh turn end signal sources
            (ReflectionHelper.GetTurnStateProperty(turnState, "PlayersReadyToEndTurn") as HashSet<Player>)?.Clear();
            (ReflectionHelper.GetTurnStateProperty(turnState, "PlayersThatCannotUnEndTurn") as HashSet<Player>)?.Clear();
            (ReflectionHelper.GetTurnStateProperty(turnState, "PlayersReadyToBeginEnemyTurn") as HashSet<Player>)?.Clear();
            (ReflectionHelper.GetTurnStateProperty(turnState, "PlayersTakingExtraTurn") as List<Player>)?.Clear();

            CreateFreshTurnSignals(turnState);

            ReflectionHelper.CmPlayerActionsDisabled?.SetValue(cm, false);
            if (ReflectionHelper.CmCardOrPotionEffectDepth?.GetValue(cm) is Dictionary<Player, int> depthDict)
            {
                depthDict.Clear();
            }

            // 5. Restore combat state from snapshot
            _isRestoring = false; // Allow RestoreSnapshotInPlace to manage its own guard
            bool ok = RestoreSnapshotInPlace(room.CombatState, snapshot, fromGameOver: true);
            if (!ok)
            {
                return;
            }

            // 5b. Re-register all combat cards in NetCombatCardDb (unsubscribed when CombatEnded fired on death)
            //     and reactivate player hooks!
            NetCombatCardDb.Instance.StartCombat(room.CombatState.Players);
            foreach (var p in room.CombatState.Players)
            {
                p.ActivateHooks();
            }

            // 6. Restore ActionQueueSet, ActionExecutor & ActionQueueSynchronizer to PlayPhase
            RunManager.Instance.ActionQueueSet.UnpauseAllPlayerQueues();
            RunManager.Instance.ActionExecutor.Unpause();
            RunManager.Instance.ActionQueueSynchronizer.SetCombatState(ActionSynchronizerCombatState.PlayPhase);

            // 7. Restore Combat UI, Hand, PlayContainer, EndTurnButton, Controller Focus & music
            combatRoomNode.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Inherited;
            combatRoomNode.Ui.Visible = true;
            combatRoomNode.Ui.PlayContainer.Modulate = Colors.White;
            combatRoomNode.Ui.PlayQueue.Show();
            // CRITICAL: NPlayerHand.OnCombatEnded sets CardHolderContainer.FocusMode = None,
            // which breaks controller focus (since NCombatRoom.DefaultFocusedControl == CardHolderContainer)!
            combatRoomNode.Ui.Hand.CardHolderContainer.FocusMode = Control.FocusModeEnum.All;
            ReflectionHelper.HandAnimEnable?.Invoke(combatRoomNode.Ui.Hand, null);
            combatRoomNode.Ui.EndTurnButton.Initialize(room.CombatState);
            ReflectionHelper.SetEndTurnButtonEnabled(combatRoomNode.Ui.EndTurnButton);
            ReflectionHelper.CombatUiAnimIn?.Invoke(combatRoomNode.Ui, null);
            // CRITICAL: NPlayerHand.AnimIn() kills _animEnableTween before it finishes tweening modulate
            // back from _disableModulate (grey) to Colors.White, leaving the hand permanently dimmed!
            combatRoomNode.Ui.Hand.Modulate = Colors.White;
            combatRoomNode.Ui.Enable();
            ActiveScreenContext.Instance.Update();
            combatRoomNode.EnableControllerNavigation();
            RewindHudController.ActiveInstance?.UpdateControllerFocusNeighbors(combatRoomNode);

            // Defer focus grab to next frame after NGameOverScreen finishes freeing
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(combatRoomNode))
                {
                    return;
                }
                combatRoomNode.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Inherited;
                combatRoomNode.Ui.Hand.CardHolderContainer.FocusMode = Control.FocusModeEnum.All;
                combatRoomNode.EnableControllerNavigation();
                if (NControllerManager.Instance?.IsUsingDirectionalNavigation == true)
                {
                    var firstCard = combatRoomNode.Ui.Hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>().FirstOrDefault();
                    if (firstCard != null && GodotObject.IsInstanceValid(firstCard))
                    {
                        firstCard.FocusMode = Control.FocusModeEnum.All;
                        firstCard.GrabFocus();
                    }
                    else
                    {
                        ActiveScreenContext.Instance.FocusOnDefaultControl();
                    }
                }
            }).CallDeferred();

            NRunMusicController.Instance?.UpdateTrack();

            // 8. Re-launch the combat turn loop from AwaitTurnEndAndSwitchSides
            Task newLoop = ResumeTurnLoopAfterGameOver(turnState);
            ReflectionHelper.CmTurnLoopTask?.SetValue(cm, newLoop);
            TaskHelper.RunSafely(newLoop);

            // 8b. If this turn had interactive start-of-turn choices (e.g. Gambling Chip), replay SetupPlayerTurn
            if (snapshot.IsPreSetupSnapshot && LocalContext.GetMe(room.CombatState) is Player replayPlayer)
            {
                startedAsyncReplay = true;
                TaskHelper.RunSafely(ReplayPlayerTurnSetupAsync(room.CombatState, replayPlayer));
            }

            // 9. Re-save the run so DeleteCurrentRun() from OnEnded doesn't leave save missing
            TaskHelper.RunSafely(SaveManager.Instance.SaveRun(null));

            ToastRequested?.Invoke($"起死回生！已回到 第 {snapshot.PlayerTurnNumber} 回合开始");
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ModEntry.Logger.Error($"RewindFromGameOver failed: {ex}");
        }
        finally
        {
            if (!startedAsyncReplay)
            {
                _isRestoring = false;
            }
        }
    }

    private static void CreateFreshTurnSignals(object turnState)
    {
        var endTurnProp = turnState.GetType().GetProperty("EndTurnSignalSource");
        var beginEnemyProp = turnState.GetType().GetProperty("BeginEnemyTurnSignalSource");

        if (endTurnProp != null)
        {
            var tcs = Activator.CreateInstance(endTurnProp.PropertyType);
            endTurnProp.SetValue(turnState, tcs);
        }

        if (beginEnemyProp != null)
        {
            var tcs = Activator.CreateInstance(beginEnemyProp.PropertyType);
            beginEnemyProp.SetValue(turnState, tcs);
        }
    }

    private static async Task ResumeTurnLoopAfterGameOver(object turnState)
    {
        var cm = CombatManager.Instance;
        var state = (CombatState)ReflectionHelper.GetTurnStateProperty(turnState, "State")!;

        try
        {
            var awaitMethod = ReflectionHelper.CmAwaitTurnEndAndSwitchSides;
            var startTurnMethod = ReflectionHelper.CmStartTurn;
            if (awaitMethod == null || startTurnMethod == null)
            {
                ModEntry.Logger.Error("Could not reflect CombatManager turn loop methods!");
                return;
            }

            var awaitTask = (Task<Func<Task>?>)awaitMethod.Invoke(cm, new[] { turnState })!;
            Func<Task>? actionDuringEnemyTurn = await awaitTask;

            while ((bool)(ReflectionHelper.GetTurnStateProperty(turnState, "IsLive") ?? false))
            {
                if (state.CurrentSide == CombatSide.Player)
                {
                    await (Task)startTurnMethod.Invoke(cm, new object?[] { turnState, null })!;
                    actionDuringEnemyTurn = await (Task<Func<Task>?>)awaitMethod.Invoke(cm, new[] { turnState })!;
                }
                else
                {
                    await (Task)startTurnMethod.Invoke(cm, new object?[] { turnState, actionDuringEnemyTurn })!;
                    actionDuringEnemyTurn = null;
                }
            }
        }
        catch (OperationCanceledException)
        {
            ModEntry.Logger.Info("Resumed turn loop cancelled cleanly on combat teardown.");
        }
        catch (Exception ex)
        {
            ModEntry.Logger.Error($"Resumed turn loop encountered an error: {ex}");
        }
    }

    private static async Task ReplayPlayerTurnSetupAsync(CombatState state, Player player)
    {
        var cm = CombatManager.Instance;
        var turnState = ReflectionHelper.GetTurnState();
        var setupMethod = ReflectionHelper.CmSetupPlayerTurn;
        var autoPrePlayMethod = ReflectionHelper.CmRunAutoPrePlayPhase;

        if (turnState == null || setupMethod == null || autoPrePlayMethod == null || !LocalContext.NetId.HasValue)
        {
            ModEntry.Logger.Error("Cannot replay player turn setup: missing turnState, reflected methods, or LocalContext.NetId.");
            if (player.PlayerCombatState != null)
            {
                player.PlayerCombatState.Phase = PlayerTurnPhase.Play;
            }
            StateChanged?.Invoke();
            return;
        }

        _isRestoring = true;
        try
        {
            RunManager.Instance.ActionExecutor.Pause();
            RunManager.Instance.ActionQueueSynchronizer.SetCombatState(ActionSynchronizerCombatState.NotPlayPhase);

            var playerChoiceContext = new HookPlayerChoiceContext(player, LocalContext.NetId.Value, GameActionType.CombatPlayPhaseOnly);
            var setupTask = (Task)setupMethod.Invoke(cm, new object[] { turnState, player, playerChoiceContext })!;
            await playerChoiceContext.WaitForPauseOrCompletionWithoutAssigningTask(setupTask);

            if (!cm.IsInProgress)
            {
                return;
            }

            var creaturesStartingTurn = state.CreaturesOnCurrentSide.ToList();
            await Hook.AfterSideTurnStart(state, CombatSide.Player, creaturesStartingTurn);

            if (!cm.IsInProgress)
            {
                return;
            }

            if (player.PlayerCombatState != null && LocalContext.NetId.HasValue)
            {
                var orbChoiceContext = new HookPlayerChoiceContext(player, LocalContext.NetId.Value, GameActionType.CombatPlayPhaseOnly);
                var orbTask = player.PlayerCombatState.OrbQueue.AfterTurnStart(orbChoiceContext);
                await orbChoiceContext.AssignTaskAndWaitForPauseOrCompletion(orbTask);
            }

            if (!cm.IsInProgress)
            {
                return;
            }

            if (!player.Creature.IsDead)
            {
                var autoPrePlayTask = (Task)autoPrePlayMethod.Invoke(cm, new object[] { turnState, playerChoiceContext, setupTask, player })!;
                await playerChoiceContext.AssignTaskAndWaitForPauseOrCompletion(autoPrePlayTask);
            }

            await cm.CheckWinCondition();

            if (cm.IsInProgress)
            {
                RunManager.Instance.ActionExecutor.Unpause();
                RunManager.Instance.ActionQueueSynchronizer.SetCombatState(ActionSynchronizerCombatState.PlayPhase);
            }

            var pcs = player.PlayerCombatState;
            if (pcs != null && pcs.Phase != PlayerTurnPhase.Play)
            {
                WatchPhaseUntilPlay(pcs, state, captureOnPlay: false);
            }
        }
        catch (OperationCanceledException)
        {
            ModEntry.Logger.Info("Replayed player turn setup cancelled cleanly on combat teardown.");
        }
        catch (Exception ex)
        {
            ModEntry.Logger.Error($"ReplayPlayerTurnSetupAsync failed: {ex}");
            if (cm.IsInProgress)
            {
                RunManager.Instance.ActionExecutor.Unpause();
                RunManager.Instance.ActionQueueSynchronizer.SetCombatState(ActionSynchronizerCombatState.PlayPhase);
                if (player.PlayerCombatState != null)
                {
                    player.PlayerCombatState.Phase = PlayerTurnPhase.Play;
                }
            }
        }
        finally
        {
            _isRestoring = false;
            StateChanged?.Invoke();
        }
    }

    private static TurnSnapshot? CaptureSnapshot(CombatState state, bool isPreSetup)
    {
        var player = LocalContext.GetMe(state);
        var pcs = player?.PlayerCombatState;
        if (player == null || pcs == null)
        {
            return null;
        }

        var historyEntries = new List<CombatHistoryEntry>();
        if (ReflectionHelper.ChEntries?.GetValue(CombatManager.Instance.History) is List<CombatHistoryEntry> entries)
        {
            historyEntries.AddRange(entries);
        }

        uint nextCreatureId = ReflectionHelper.CsNextCreatureId?.GetValue(state) is uint id ? id : 0u;

        var playerSnap = new PlayerSnapshot
        {
            NetId = player.NetId,
            Gold = player.Gold,
            MaxEnergy = player.MaxEnergy,
            BaseOrbSlotCount = player.BaseOrbSlotCount,
            TurnNumber = pcs.TurnNumber,
            Energy = pcs.Energy,
            Stars = pcs.Stars,
            PlayerRng = player.PlayerRng.ToSerializable(),
            Hand = CloneCards(pcs.Hand.Cards),
            DrawPile = CloneCards(pcs.DrawPile.Cards),
            DiscardPile = CloneCards(pcs.DiscardPile.Cards),
            ExhaustPile = CloneCards(pcs.ExhaustPile.Cards),
            PlayPile = CloneCards(pcs.PlayPile.Cards),
            OrbCapacity = pcs.OrbQueue.Capacity,
            Orbs = pcs.OrbQueue.Orbs.Select(o => (OrbModel)o.ClonePreservingMutability()).ToList(),
            Arrows = pcs.Arrows.Select(a => a.Status).ToList(),
            Potions = CapturePotions(player),
            Relics = CaptureRelics(player)
        };

        return new TurnSnapshot
        {
            RoundNumber = state.RoundNumber,
            PlayerTurnNumber = pcs.TurnNumber,
            IsPreSetupSnapshot = isPreSetup,
            NextCreatureId = nextCreatureId,
            RunRng = state.RunState.Rng.ToSerializable(),
            CombatHistoryEntries = historyEntries,
            Player = playerSnap,
            Allies = state.Allies.Select(CaptureCreature).ToList(),
            Enemies = state.Enemies.Select(CaptureCreature).ToList(),
            EscapedCreatures = state.EscapedCreatures.ToList()
        };
    }

    private static List<CardModel> CloneCards(IReadOnlyList<CardModel> cards)
    {
        var list = new List<CardModel>(cards.Count);
        foreach (var card in cards)
        {
            list.Add((CardModel)card.ClonePreservingMutability());
        }
        return list;
    }

    private static List<PotionSlotSnapshot> CapturePotions(Player player)
    {
        var list = new List<PotionSlotSnapshot>();
        var slots = player.PotionSlots;
        for (int i = 0; i < slots.Count; i++)
        {
            var p = slots[i];
            list.Add(new PotionSlotSnapshot
            {
                SlotIndex = i,
                Potion = p?.ToSerializable(i)
            });
        }
        return list;
    }

    private static List<RelicSnapshot> CaptureRelics(Player player)
    {
        var list = new List<RelicSnapshot>();
        foreach (var relic in player.Relics)
        {
            list.Add(new RelicSnapshot
            {
                LiveInstance = relic,
                Status = relic.Status,
                CapturedFields = ReflectionHelper.CaptureSubclassValueFields(relic, typeof(RelicModel))
            });
        }
        return list;
    }

    private static CreatureSnapshot CaptureCreature(Creature creature)
    {
        var powers = new List<PowerSnapshot>();
        foreach (var power in creature.Powers)
        {
            powers.Add(new PowerSnapshot
            {
                ClonedPower = (PowerModel)power.ClonePreservingMutability(),
                Amount = power.Amount,
                AmountOnTurnStart = power.AmountOnTurnStart,
                ApplierCombatId = power.Applier?.CombatId,
                TargetCombatId = power.Target?.CombatId
            });
        }

        MonsterSnapshot? monsterSnap = null;
        if (creature.IsMonster && creature.Monster != null)
        {
            var m = creature.Monster;
            var sm = m.MoveStateMachine;
            string? currentStateId = null;
            bool performedFirstMove = false;
            var stateLogIds = new List<string>();

            if (sm != null)
            {
                if (ReflectionHelper.MmsmCurrentState?.GetValue(sm) is MonsterState cur)
                {
                    currentStateId = cur.Id;
                }
                if (ReflectionHelper.MmsmPerformedFirstMove?.GetValue(sm) is bool pfm)
                {
                    performedFirstMove = pfm;
                }
                foreach (var entry in sm.StateLog)
                {
                    stateLogIds.Add(entry.Id);
                }
            }

            monsterSnap = new MonsterSnapshot
            {
                LiveMonster = m,
                Rng = m.Rng?.ToSerializable(),
                SpawnedThisTurn = m.SpawnedThisTurn,
                NextMove = m.NextMove,
                CurrentStateId = currentStateId,
                PerformedFirstMove = performedFirstMove,
                StateLogIds = stateLogIds,
                CapturedFields = ReflectionHelper.CaptureSubclassValueFields(m, typeof(MonsterModel))
            };
        }

        var existingNode = NCombatRoom.Instance?.GetCreatureNode(creature);

        return new CreatureSnapshot
        {
            LiveCreature = creature,
            CombatId = creature.CombatId,
            Side = creature.Side,
            SlotName = creature.SlotName,
            IsPlayer = creature.IsPlayer,
            PetOwnerNetId = creature.PetOwner?.NetId,
            CurrentHp = creature.CurrentHp,
            MaxHp = creature.MaxHp,
            Block = creature.Block,
            HpDisplay = creature.HpDisplay,
            NodePosition = existingNode != null && GodotObject.IsInstanceValid(existingNode) ? existingNode.Position : null,
            NodeScale = existingNode != null && GodotObject.IsInstanceValid(existingNode) ? existingNode.Scale : null,
            NodeChildIndex = existingNode != null && GodotObject.IsInstanceValid(existingNode) ? existingNode.GetIndex() : null,
            Powers = powers,
            Monster = monsterSnap
        };
    }

    private static bool RestoreSnapshotInPlace(CombatState state, TurnSnapshot snapshot, bool fromGameOver)
    {
        if (_isRestoring)
        {
            return false;
        }

        var player = LocalContext.GetMe(state);
        var pcs = player?.PlayerCombatState;
        var combatRoomNode = NCombatRoom.Instance;
        if (player == null || pcs == null)
        {
            return false;
        }

        _isRestoring = true;
        try
        {
            var ui = combatRoomNode?.Ui;
            var hand = ui?.Hand;

            // 1. Cancel any active card drag / selection / play queue / hover tips
            hand?.CancelAllCardPlay();
            if (hand != null)
            {
                ReflectionHelper.HandCancelSelection?.Invoke(hand, null);
            }
            ui?.PlayQueue?.AnimOut();
            NHoverTipSet.Clear();

            if (ui?.PlayContainer != null)
            {
                foreach (var child in ui.PlayContainer.GetChildren())
                {
                    child.QueueFreeSafely();
                }
            }

            // 2. Restore RNG states
            state.RunState.Rng.LoadFromSerializable(snapshot.RunRng);
            player.PlayerRng.LoadFromSerializable(snapshot.Player.PlayerRng);

            // 3. Restore CombatState metadata & CombatHistory
            state.RoundNumber = snapshot.RoundNumber;
            state.CurrentSide = CombatSide.Player;
            ReflectionHelper.CsNextCreatureId?.SetValue(state, snapshot.NextCreatureId);

            if (ReflectionHelper.ChEntries?.GetValue(CombatManager.Instance.History) is List<CombatHistoryEntry> histList)
            {
                histList.Clear();
                histList.AddRange(snapshot.CombatHistoryEntries);
                (ReflectionHelper.ChChanged?.GetValue(CombatManager.Instance.History) as Action)?.Invoke();
            }

            // 4. Restore Creatures (Allies, Enemies, Escaped)
            RestoreCreatures(state, player, pcs, snapshot, combatRoomNode, fromGameOver);

            // 5. Restore Player scalars
            player.Gold = snapshot.Player.Gold;
            player.MaxEnergy = snapshot.Player.MaxEnergy;
            player.BaseOrbSlotCount = snapshot.Player.BaseOrbSlotCount;
            ReflectionHelper.PcsTurnNumber?.SetValue(pcs, snapshot.Player.TurnNumber);
            pcs.Phase = snapshot.IsPreSetupSnapshot ? PlayerTurnPhase.Start : PlayerTurnPhase.Play;
            pcs.Energy = snapshot.Player.Energy;
            pcs.Stars = snapshot.Player.Stars;

            // 6. Restore Potions
            RestorePotions(player, snapshot.Player.Potions);

            // 7. Restore Relics in-place
            RestoreRelics(snapshot.Player.Relics);

            // 8. Restore Arrows
            RestoreArrows(player, pcs, snapshot.Player.Arrows);

            // 9. Restore Orbs + NOrbManager visuals
            RestoreOrbs(player, pcs, snapshot.Player, combatRoomNode);

            // 10. Restore Card Piles + NPlayerHand visuals
            RestoreCardPilesAndHand(state, player, pcs, snapshot.Player, hand);

            // 10b. Sync Regent's floating Sovereign Blade VFX nodes with the restored SovereignBlade cards
            RestoreSovereignBladeVfx(player, pcs, combatRoomNode);

            // 11. Recalculate card values & refresh creature navigation
            pcs.RecalculateCardValues();
            combatRoomNode?.UpdateCreatureNavigation();

            ModEntry.Logger.Info($"Restored TurnSnapshot: Round {snapshot.RoundNumber}, Turn {snapshot.PlayerTurnNumber}");
            StateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            ModEntry.Logger.Error($"Failed to restore TurnSnapshot: {ex}");
            ToastRequested?.Invoke("倒退失败，请查看日志");
            return false;
        }
        finally
        {
            _isRestoring = false;
        }
    }

    private static void RestoreCreatures(
        CombatState state,
        Player player,
        PlayerCombatState pcs,
        TurnSnapshot snapshot,
        NCombatRoom? combatRoomNode,
        bool fromGameOver)
    {
        var alliesList = ReflectionHelper.CsAllies?.GetValue(state) as List<Creature>;
        var enemiesList = ReflectionHelper.CsEnemies?.GetValue(state) as List<Creature>;
        var escapedList = ReflectionHelper.CsEscapedCreatures?.GetValue(state) as List<Creature>;
        var petsList = ReflectionHelper.PcsPets?.GetValue(pcs) as List<Creature>;

        var snapshotCreatures = snapshot.Allies.Concat(snapshot.Enemies).ToList();
        var keepSet = new HashSet<Creature>(snapshotCreatures.Select(c => c.LiveCreature));

        // Clean up any dying creature nodes still playing death animations so revived creatures don't overlap ghosts
        if (combatRoomNode != null &&
            ReflectionHelper.CombatRoomRemovingCreatureNodes?.GetValue(combatRoomNode) is List<NCreature> removingNodes)
        {
            foreach (var dyingNode in removingNodes.ToList())
            {
                if (GodotObject.IsInstanceValid(dyingNode))
                {
                    if (ReflectionHelper.NCreatureDeathAnimCancelToken?.GetValue(dyingNode) is System.Threading.CancellationTokenSource cts)
                    {
                        cts.Cancel();
                    }
                    dyingNode.GetParent()?.RemoveChildSafely(dyingNode);
                    dyingNode.QueueFreeSafely();
                }
            }
            removingNodes.Clear();
        }

        // Remove any creatures spawned after the snapshot
        foreach (var existing in state.Creatures.ToList())
        {
            if (!keepSet.Contains(existing))
            {
                var node = combatRoomNode?.GetCreatureNode(existing);
                if (node != null && combatRoomNode != null)
                {
                    combatRoomNode.RemoveCreatureNode(node);
                    node.QueueFreeSafely();
                }
                CombatManager.Instance.StateTracker.Unsubscribe(existing);
                state.RemoveCreature(existing, unattach: true);
            }
        }

        // Rebuild _allies, _enemies, _escapedCreatures, _pets
        if (alliesList != null)
        {
            alliesList.Clear();
            foreach (var allySnap in snapshot.Allies)
            {
                allySnap.LiveCreature.CombatState = state;
                allySnap.LiveCreature.CombatId = allySnap.CombatId;
                allySnap.LiveCreature.SlotName = allySnap.SlotName;
                alliesList.Add(allySnap.LiveCreature);
            }
        }

        if (enemiesList != null)
        {
            enemiesList.Clear();
            foreach (var enemySnap in snapshot.Enemies)
            {
                enemySnap.LiveCreature.CombatState = state;
                enemySnap.LiveCreature.CombatId = enemySnap.CombatId;
                enemySnap.LiveCreature.SlotName = enemySnap.SlotName;
                enemiesList.Add(enemySnap.LiveCreature);
            }
        }

        if (escapedList != null)
        {
            escapedList.Clear();
            escapedList.AddRange(snapshot.EscapedCreatures);
        }

        if (petsList != null)
        {
            petsList.Clear();
            foreach (var allySnap in snapshot.Allies)
            {
                if (allySnap.PetOwnerNetId.HasValue)
                {
                    petsList.Add(allySnap.LiveCreature);
                }
            }
        }

        // Restore HP, Block, Monster state, and ensure NCreature exists for every snapshot creature
        foreach (var cs in snapshotCreatures)
        {
            var creature = cs.LiveCreature;
            bool wasDead = creature.IsDead;

            creature.HpDisplay = cs.HpDisplay;
            creature.SetMaxHpInternal(cs.MaxHp);
            creature.SetCurrentHpInternal(cs.CurrentHp);
            ReflectionHelper.CreatureBlock?.SetValue(creature, cs.Block);

            if (cs.Monster != null && creature.Monster != null)
            {
                RestoreMonster(creature.Monster, cs.Monster);
            }

            if (combatRoomNode != null)
            {
                var node = combatRoomNode.GetCreatureNode(creature);
                if (node == null)
                {
                    // Creature had died and its node was removed — re-subscribe and recreate its node
                    CombatManager.Instance.StateTracker.Subscribe(creature);
                    combatRoomNode.AddCreature(creature);
                    node = combatRoomNode.GetCreatureNode(creature);
                }

                if (node != null)
                {
                    if (cs.NodePosition.HasValue)
                    {
                        node.Position = cs.NodePosition.Value;
                    }
                    if (cs.NodeScale.HasValue)
                    {
                        node.Scale = cs.NodeScale.Value;
                    }
                    if (cs.NodeChildIndex.HasValue && node.GetParent() != null)
                    {
                        int maxIdx = node.GetParent().GetChildCount() - 1;
                        if (maxIdx >= 0)
                        {
                            node.GetParent().MoveChildSafely(node, Math.Clamp(cs.NodeChildIndex.Value, 0, maxIdx));
                        }
                    }

                    if (wasDead)
                    {
                        node.StartReviveAnim();
                        node.SetIsInteractable(true, changeVisibilityImmediately: true);
                    }
                    else if (fromGameOver)
                    {
                        node.AnimateInStateDisplayForCombatStart();
                        node.SetIsInteractable(true, changeVisibilityImmediately: true);
                    }
                    if (creature.IsMonster)
                    {
                        TaskHelper.RunSafely(node.RefreshIntents());
                    }
                }
            }
        }

        // Restore Powers in a second pass (so Applier/Target combat IDs resolve cleanly)
        foreach (var cs in snapshotCreatures)
        {
            var creature = cs.LiveCreature;
            creature.RemoveAllPowersInternalExcept();

            foreach (var ps in cs.Powers)
            {
                var cloned = (PowerModel)ps.ClonedPower.ClonePreservingMutability();
                var applier = state.GetCreature(ps.ApplierCombatId);
                var target = state.GetCreature(ps.TargetCombatId);
                ReflectionHelper.PmApplier?.SetValue(cloned, applier);
                ReflectionHelper.PmTarget?.SetValue(cloned, target);
                if (ps.Amount != 0)
                {
                    cloned.ApplyInternal(creature, ps.Amount, silent: true);
                }
                else
                {
                    // ApplyInternal early-returns when amount == 0; restore 0-stack powers cleanly
                    ReflectionHelper.PmOwner?.SetValue(cloned, creature);
                    cloned.SetAmount(0, silent: true);
                    creature.ApplyPowerInternal(cloned);
                }
                cloned.AmountOnTurnStart = ps.AmountOnTurnStart;
            }
        }
    }

    private static void RestoreMonster(MonsterModel monster, MonsterSnapshot ms)
    {
        if (ms.Rng != null && monster.Rng != null)
        {
            monster.Rng.LoadFromSerializable(ms.Rng);
        }

        // CRITICAL: When a monster dies, CombatManager.RemoveCreature calls monster.ResetStateMachine(),
        // setting _moveStateMachine = null! Rebuild it via SetUpForCombat() before restoring state.
        if (monster.MoveStateMachine == null)
        {
            monster.SetUpForCombat();
        }

        ReflectionHelper.MmSpawnedThisTurn?.SetValue(monster, ms.SpawnedThisTurn);
        ReflectionHelper.RestoreSubclassValueFields(monster, ms.CapturedFields);

        var sm = monster.MoveStateMachine;
        if (sm != null)
        {
            if (ms.CurrentStateId != null && sm.States.TryGetValue(ms.CurrentStateId, out var targetState))
            {
                ReflectionHelper.MmsmCurrentState?.SetValue(sm, targetState);
            }

            ReflectionHelper.MmsmPerformedFirstMove?.SetValue(sm, ms.PerformedFirstMove);

            sm.StateLog.Clear();
            foreach (var id in ms.StateLogIds)
            {
                if (sm.States.TryGetValue(id, out var logState))
                {
                    sm.StateLog.Add(logState);
                }
            }

            if (ms.NextMove != null)
            {
                if (ms.NextMove.Id != null && sm.States.TryGetValue(ms.NextMove.Id, out var matchedState) && matchedState is MoveState matchedMove)
                {
                    ReflectionHelper.MmNextMove?.SetValue(monster, matchedMove);
                }
                else
                {
                    ReflectionHelper.MmNextMove?.SetValue(monster, ms.NextMove);
                }
            }
        }
        else if (ms.NextMove != null)
        {
            ReflectionHelper.MmNextMove?.SetValue(monster, ms.NextMove);
        }
    }

    private static void RestorePotions(Player player, List<PotionSlotSnapshot> savedPotions)
    {
        // Clear current potions (firing PotionDiscarded so UI updates)
        foreach (var existing in player.Potions.ToList())
        {
            player.DiscardPotionInternal(existing, silent: false);
        }

        // Restore saved potions into their original slots
        foreach (var slot in savedPotions)
        {
            if (slot.Potion != null)
            {
                var restored = PotionModel.FromSerializable(slot.Potion);
                player.AddPotionInternal(restored, slot.SlotIndex, silent: false);
            }
        }
    }

    private static void RestoreRelics(List<RelicSnapshot> savedRelics)
    {
        foreach (var rs in savedRelics)
        {
            rs.LiveInstance.Status = rs.Status;
            ReflectionHelper.RestoreSubclassValueFields(rs.LiveInstance, rs.CapturedFields);
            ReflectionHelper.RelicInvokeDisplayAmountChanged?.Invoke(rs.LiveInstance, null);
        }
    }

    private static void RestoreArrows(Player player, PlayerCombatState pcs, List<ArrowStatus> savedArrows)
    {
        if (ReflectionHelper.PcsArrows?.GetValue(pcs) is List<ArrowSlot> arrowsList)
        {
            arrowsList.Clear();
            foreach (var status in savedArrows)
            {
                var slot = new ArrowSlot(player) { Status = status };
                arrowsList.Add(slot);
            }
            (ReflectionHelper.PcsArrowsChanged?.GetValue(pcs) as Action)?.Invoke();
        }
    }

    private static void RestoreOrbs(Player player, PlayerCombatState pcs, PlayerSnapshot ps, NCombatRoom? combatRoomNode)
    {
        pcs.OrbQueue.Clear();
        if (ps.OrbCapacity > 0)
        {
            pcs.OrbQueue.AddCapacity(ps.OrbCapacity);
        }

        for (int i = 0; i < ps.Orbs.Count && i < pcs.OrbQueue.Capacity; i++)
        {
            var clonedOrb = (OrbModel)ps.Orbs[i].ClonePreservingMutability();
            if (clonedOrb.Owner != player)
            {
                clonedOrb.Owner = player;
            }
            pcs.OrbQueue.Insert(i, clonedOrb);
        }

        var playerNode = combatRoomNode?.GetCreatureNode(player.Creature);
        var orbManager = playerNode?.OrbManager;
        if (orbManager != null && GodotObject.IsInstanceValid(orbManager))
        {
            RebuildOrbManagerVisuals(orbManager, player, pcs.OrbQueue);
        }
    }

    private static void RebuildOrbManagerVisuals(NOrbManager orbManager, Player player, OrbQueue queue)
    {
        if (ReflectionHelper.OrbManagerOrbs?.GetValue(orbManager) is List<NOrb> visualOrbs)
        {
            foreach (var node in visualOrbs.ToList())
            {
                if (GodotObject.IsInstanceValid(node))
                {
                    node.GetParent()?.RemoveChildSafely(node);
                    node.QueueFreeSafely();
                }
            }
            visualOrbs.Clear();
        }

        if (queue.Capacity > 0)
        {
            orbManager.AddSlotAnim(queue.Capacity);

            // Replace empty slots with actual orbs
            if (ReflectionHelper.OrbManagerOrbs?.GetValue(orbManager) is List<NOrb> slots)
            {
                for (int i = 0; i < queue.Orbs.Count && i < slots.Count; i++)
                {
                    slots[i].ReplaceOrb(queue.Orbs[i]);
                }
            }
            orbManager.UpdateVisuals(OrbEvokeType.None);
        }
    }

    private static void RestoreCardPilesAndHand(
        CombatState state,
        Player player,
        PlayerCombatState pcs,
        PlayerSnapshot ps,
        NPlayerHand? hand)
    {
        // 1. Remove all visual card holders from NPlayerHand
        if (hand != null && GodotObject.IsInstanceValid(hand))
        {
            foreach (var holder in hand.CardHolderContainer.GetChildren().OfType<NHandCardHolder>().ToList())
            {
                hand.RemoveCardHolder(holder);
            }
        }

        // 2. Clear all combat piles & CombatState._allCards
        foreach (var pile in pcs.AllPiles)
        {
            pile.Clear(silent: false);
        }

        if (ReflectionHelper.CsAllCards?.GetValue(state) is List<CardModel> allCards)
        {
            allCards.Clear();
        }

        // 3. Repopulate piles from fresh clones
        PopulatePile(state, player, pcs.DrawPile, ps.DrawPile);
        PopulatePile(state, player, pcs.DiscardPile, ps.DiscardPile);
        PopulatePile(state, player, pcs.ExhaustPile, ps.ExhaustPile);
        PopulatePile(state, player, pcs.PlayPile, ps.PlayPile);
        PopulatePile(state, player, pcs.Hand, ps.Hand);

        // 4. Rebuild NPlayerHand visuals
        if (hand != null && GodotObject.IsInstanceValid(hand))
        {
            foreach (var card in pcs.Hand.Cards)
            {
                var nCard = NCard.Create(card, ModelVisibility.Visible);
                if (nCard != null)
                {
                    hand.Add(nCard);
                }
            }

            ReflectionHelper.HandRefreshLayout?.Invoke(hand, null);
            hand.ForceRefreshCardIndices();
        }
    }

    private static void PopulatePile(CombatState state, Player player, CardPile pile, List<CardModel> savedCards)
    {
        foreach (var saved in savedCards)
        {
            CardModel clone = state.CloneCard(saved);
            if (clone.Owner == null)
            {
                clone.Owner = player;
            }
            pile.AddInternal(clone, -1, silent: false);
        }
        pile.InvokeCardAddFinished();
    }

    private static void RestoreSovereignBladeVfx(Player player, PlayerCombatState pcs, NCombatRoom? combatRoomNode)
    {
        var playerNode = combatRoomNode?.GetCreatureNode(player.Creature);
        if (playerNode == null || !GodotObject.IsInstanceValid(playerNode))
        {
            return;
        }

        // Remove all existing (now-orphaned) Sovereign Blade VFX nodes orbiting the player
        foreach (var oldVfx in playerNode.GetChildren().OfType<NSovereignBladeVfx>().ToList())
        {
            if (GodotObject.IsInstanceValid(oldVfx))
            {
                playerNode.RemoveChildSafely(oldVfx);
                oldVfx.QueueFreeSafely();
            }
        }

        // Recreate fresh VFX nodes bound to the restored SovereignBlade CardModel instances
        var blades = pcs.AllCards
            .Where(c => !c.IsDupe && (c.Pile == null || c.Pile.Type != PileType.Exhaust))
            .OfType<SovereignBlade>()
            .ToList();

        for (int i = 0; i < blades.Count; i++)
        {
            var blade = blades[i];
            blade.CreatedThroughForge = true;

            var vfx = NSovereignBladeVfx.Create(blade);
            if (vfx != null)
            {
                playerNode.AddChildSafely(vfx);
                vfx.Position = Vector2.Zero;
                vfx.Forge(blade.DynamicVars.Damage.IntValue, showFlames: false);
                vfx.OrbitProgress = (float)i / blades.Count;
            }
        }
    }
}
