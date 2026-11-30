# Changelog

## 0.1.0 (unreleased)

- Shellsnail (EnemyType 1000, cloned from the Snipjaw): slow tank with a slithering loop (pedal wave, riding shell, swaying eye stalks).
- Leapling (EnemyType 1001, cloned from the Crabling): fast hopper in packs. Its 0.7 s hop follows a real frog jump: crouch, hind legs extending backwards at take-off, legs trailing in a ballistic arc, nose-down landing on the hands (docs/leapling-hop.md).
- Both animated with baked vertex animation in the game's own format and shader; spawn through the game's wave picker.
- Config per monster: on/off, spawn share, first wave, health/damage/speed/XP multipliers, visual scale (Shellsnail defaults to 0.75, about a Snipjaw's bulk); Leapling pack size; debug spawn hotkey.
