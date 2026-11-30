# Changelog

## 0.1.0 (unreleased)

- Shellsnail (EnemyType 1000, cloned from the Snipjaw): slow tank with a slithering loop (pedal wave, riding shell, swaying eye stalks).
- Leapling (EnemyType 1001, cloned from the Crabling): fast hopper in packs. Its 0.7 s hop follows a real frog jump: crouch, hind legs extending backwards at take-off, legs trailing in a ballistic arc, nose-down landing on the hands (docs/leapling-hop.md). It only moves while it hops (still while sitting, fast in the air), at the Crabling's average speed; the legs stay solid.
- Shellsnail leaves a short damaging trail (the game's own jellyfish trail, smaller; runs on every peer like the vanilla one).
- Leapling: now and then one long, high leap at a nearby player (host decides; every peer shows the arc from the synced movement).
- Both animated with baked vertex animation in the game's own format and shader; spawn through the game's wave picker.
- Config per monster: on/off, spawn share, first wave, health/damage/speed/XP multipliers, visual scale (Shellsnail defaults to 0.75, about a Snipjaw's bulk); Leapling pack size; debug spawn hotkey.
