using System.Collections.Generic;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace Sts2TurnRewind;

internal sealed class TurnSnapshot
{
    public int RoundNumber { get; init; }
    public int PlayerTurnNumber { get; init; }
    /// <summary>
    /// True when captured right before CombatManager.SetupPlayerTurn (for turns that trigger interactive
    /// start-of-turn choices such as Gambling Chip, Toolbox, Choices Paradox, Tools of the Trade, etc.).
    /// Restoring this snapshot replays SetupPlayerTurn + AfterSideTurnStart + OrbQueue + AutoPrePlay.
    /// </summary>
    public bool IsPreSetupSnapshot { get; init; }
    public uint NextCreatureId { get; init; }
    public SerializableRunRngSet RunRng { get; init; } = null!;
    public List<CombatHistoryEntry> CombatHistoryEntries { get; init; } = new();
    public PlayerSnapshot Player { get; init; } = null!;
    public List<CreatureSnapshot> Allies { get; init; } = new();
    public List<CreatureSnapshot> Enemies { get; init; } = new();
    public List<Creature> EscapedCreatures { get; init; } = new();
}

internal sealed class PlayerSnapshot
{
    public ulong NetId { get; init; }
    public int Gold { get; init; }
    public int MaxEnergy { get; init; }
    public int BaseOrbSlotCount { get; init; }
    public int TurnNumber { get; init; }
    public int Energy { get; init; }
    public int Stars { get; init; }
    public SerializablePlayerRngSet PlayerRng { get; init; } = null!;
    public List<CardModel> Hand { get; init; } = new();
    public List<CardModel> DrawPile { get; init; } = new();
    public List<CardModel> DiscardPile { get; init; } = new();
    public List<CardModel> ExhaustPile { get; init; } = new();
    public List<CardModel> PlayPile { get; init; } = new();
    public int OrbCapacity { get; init; }
    public List<OrbModel> Orbs { get; init; } = new();
    public List<ArrowStatus> Arrows { get; init; } = new();
    public List<PotionSlotSnapshot> Potions { get; init; } = new();
    public List<RelicSnapshot> Relics { get; init; } = new();
}

internal sealed class PotionSlotSnapshot
{
    public int SlotIndex { get; init; }
    public SerializablePotion? Potion { get; init; }
}

internal sealed class RelicSnapshot
{
    public RelicModel LiveInstance { get; init; } = null!;
    public RelicStatus Status { get; init; }
    public List<(FieldInfo Field, object? Value)> CapturedFields { get; init; } = new();
}

internal sealed class CreatureSnapshot
{
    public Creature LiveCreature { get; init; } = null!;
    public uint? CombatId { get; init; }
    public CombatSide Side { get; init; }
    public string? SlotName { get; init; }
    public bool IsPlayer { get; init; }
    public ulong? PetOwnerNetId { get; init; }
    public int CurrentHp { get; init; }
    public int MaxHp { get; init; }
    public int Block { get; init; }
    public HpDisplay HpDisplay { get; init; }
    public Vector2? NodePosition { get; init; }
    public Vector2? NodeScale { get; init; }
    public int? NodeChildIndex { get; init; }
    public List<PowerSnapshot> Powers { get; init; } = new();
    public MonsterSnapshot? Monster { get; init; }
}

internal sealed class PowerSnapshot
{
    public PowerModel ClonedPower { get; init; } = null!;
    public int Amount { get; init; }
    public int AmountOnTurnStart { get; init; }
    public uint? ApplierCombatId { get; init; }
    public uint? TargetCombatId { get; init; }
}

internal sealed class MonsterSnapshot
{
    public MonsterModel LiveMonster { get; init; } = null!;
    public SerializableRng? Rng { get; init; }
    public bool SpawnedThisTurn { get; init; }
    public MoveState? NextMove { get; init; }
    public string? CurrentStateId { get; init; }
    public bool PerformedFirstMove { get; init; }
    public List<string> StateLogIds { get; init; } = new();
    public List<(FieldInfo Field, object? Value)> CapturedFields { get; init; } = new();
}
