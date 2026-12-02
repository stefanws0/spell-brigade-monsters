# Spell Brigade Monsters

Four new enemies join the waves:

- **Leapling** (from wave 2): a fragile frog that always comes in a pack of five and moves in real hops. Now and then it charges up, blinking red, swelling and trembling, then leaps in a high arc over other mobs to land just short of you. A red circle marks the landing spot.
- **Sporecap** (from wave 2): a slow walking mushroom. If it gets close it swells up and bursts like the exploding tick, with a red circle showing the blast. Kill it first and it only leaves a lingering spore cloud.
- **Spine Urchin** (from wave 3): a spiky ball on four legs. It fires one big spine that splits into a ring of six small spines in mid-air.
- **Shellsnail** (from wave 4): a big snail with a spiked shell. It's slow, has three times a Snipjaw's health, hits harder on contact and leaves a short damaging slime trail.

They use the game's own enemy systems (elements, corruption, freezing, slows, XP drops), so they behave like the vanilla mobs.

**Co-op:** every player in the lobby needs this mod. The game refuses joins between players with different enemy lists. Co-op hasn't been tested with real players yet.

## Config (`BepInEx/config/com.stefanws0.spellbrigademonsters.cfg`)

Per monster: `Enabled`, `SpawnShare` (share of the wave's picks), `FromWave`, health / damage / speed / XP multipliers and `VisualScale`.

Attacks:
- `[Leapling]` `PackSize`, `Leap`, `LeapCooldown`, `LeapMinDistance`, `LeapMaxDistance`
- `[Sporecap]` `Burst`, `BurstTriggerRange`, `BurstDamageMultiplier`
- `[Urchin]` `ClusterShards`, `SplitAfterSeconds`
- `[Shellsnail]` `Trail`, `TrailSeconds`, `TrailDamageMultiplier`, `TrailSize`

`[Debug] Hotkey` (off by default) makes Ctrl+Shift+M spawn the monsters near you (host only).
