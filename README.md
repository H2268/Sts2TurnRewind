# Turn Rewind (回合倒退) — Slay the Spire 2 Mod

A singleplayer quality-of-life mod for **Slay the Spire 2** (Godot 4.5.1 / .NET 9.0) inspired by *Monster Train 2*, allowing you to restart the current turn, rewind to previous turns, or recover directly from the defeat screen.

Steam Workshop: https://steamcommunity.com/sharedfiles/filedetails/?id=3861740628

---

## Features / 功能特色

- **Restart Current Turn (`F4`) / 重开本回合**：Reset back to the start of your current turn right after start-of-turn draws and relic choices resolve.
- **Rewind to Previous Turn (`Backspace`) / 退回上一回合**：Maintains a multi-turn snapshot history (up to 60 turns per combat) so you can step back through earlier turns.
- **Defeat Screen Recovery / 战败界面回退**：Click the rewind icon button (or press `F4` / `Backspace`) on the defeat screen to jump back to your last turn and keep playing. Automatically hides once you click Continue.
- **Compact Obsidian & Gold Icon UI / 极简暗金图标 UI**：Two crisp procedural SDF icon buttons with turn-number badges positioned cleanly above the End Turn button, automatically hiding during enemy turns and turn transitions.
- **Full Controller Focus Navigation / 完整手柄焦点导航**：Press **Down** from your hand (or **Right** past the rightmost enemy) to focus the rewind buttons; automatically suppressed while targeting cards.
- **Full Combat State Restore / 完整状态还原**：Restores HP, Max HP, Block, Energy, Stars, Gold, all card piles & modifiers, Powers (including 0-stack powers), Orbs, Arrows, Potions, Relics, Enemy HP/Intents/MoveStateMachines/Positions, CombatHistory, and RNG seeds.
- **Singleplayer Only / 联机安全**：Automatically disabled in multiplayer/co-op to prevent desyncs.

---

## Building from Source

### Requirements
- **Slay the Spire 2** (Steam, v0.115.0+)
- **.NET 9.0 SDK**

### Build
Update `<Sts2GameDir>` in `Sts2TurnRewind.csproj` if your Steam installation is in a different path, then run:

```bash
dotnet build Sts2TurnRewind.csproj -c Release
```

Copy `bin/Release/net9.0/Sts2TurnRewind.dll` and `Sts2TurnRewind.json` into:
`<Slay the Spire 2>/mods/Sts2TurnRewind/`

---

## License

MIT
