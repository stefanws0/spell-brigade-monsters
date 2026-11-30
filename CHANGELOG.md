# Changelog

## 0.1.0 (unreleased)

- Shellsnail (EnemyType 1000, cloned from the Snipjaw): slow tank with a slithering loop (pedal wave, riding shell, swaying eye stalks).
- Leapling (EnemyType 1001, cloned from the Crabling): fast hopper in packs. Its 0.7 s hop follows a real frog jump: crouch, hind legs extending backwards at take-off, legs trailing in a ballistic arc, nose-down landing on the hands (docs/leapling-hop.md). Its model only moves while it hops (sits still, then travels at an even speed in the air, never more than about 0.3 s behind its hitbox), at the Crabling's average speed; the legs stay solid.
- Shellsnail leaves a short damaging trail (the game's own jellyfish trail, smaller; runs on every peer like the vanilla one). Each bit fades after TrailSeconds (3 s).
- Leapling charge-up leap: now and then it crouches and wiggles for about half a second, then leaps in one high arc (about 1.1 m, over Crabling-sized mobs, up to 7 m, not through walls) and lands just short of a player. Its own 1.4 s clip; the host decides and tells every player with a named message, and steers the hitbox along the same arc frame by frame so the Leapling really lands where it is drawn.
- Both animated with baked vertex animation in the game's own format and shader; spawn through the game's wave picker.
- Config per monster: on/off, spawn share, first wave, health/damage/speed/XP multipliers, visual scale (Shellsnail defaults to 0.75, about a Snipjaw's bulk); Leapling pack size; debug spawn hotkey.
