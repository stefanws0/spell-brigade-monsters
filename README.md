# Spell Brigade Monsters

Two new enemies join the waves:

- **Shellsnail**: a big snail with a spiked shell. Leaves a short damaging trail. Slow, three times a Snipjaw's health, hits harder on contact. From wave 4.
- **Leapling**: a small frog-like hopper. It moves in real hops (sits, jumps, lands) and now and then makes one long leap at you. Fragile, and always arrives in a pack of five. From wave 2.

Both use the game's own enemy systems (elements, corruption, freezing, XP drops), so they behave like the vanilla mobs.

**Co-op:** every player in the lobby needs this mod (the game refuses joins between players with different enemy lists).

## Config (`BepInEx/config/com.stefanws0.spellbrigademonsters.cfg`)

Per monster: `Enabled`, `SpawnShare` (share of the wave's picks), `FromWave`, health / damage / speed / XP multipliers and `VisualScale`.
`[Leapling] PackSize` sets the pack. Attacks: `[Shellsnail] Trail`, `TrailSeconds`, `TrailDamageMultiplier`, `TrailSize`; `[Leapling] Leap`, `LeapCooldown`, `LeapSpeedBoost`, `LeapHeight`, `LeapMinDistance`, `LeapMaxDistance`. `[Debug] Hotkey` (off by default) makes Ctrl+Shift+M spawn both near you (host only).
