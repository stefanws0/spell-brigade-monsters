# Changelog

## 0.1.0 (unreleased)

- Shellsnail (EnemyType 1000, cloned from the Snipjaw): slow tank with a slithering loop (pedal wave, riding shell, swaying eye stalks).
- Leapling (EnemyType 1001, cloned from the Crabling): fast hopper in packs. Its 0.7 s hop follows a real frog jump: crouch, hind legs extending backwards at take-off, legs trailing in a ballistic arc, nose-down landing on the hands (docs/leapling-hop.md). Its model only moves while it hops (sits still, then travels at an even speed in the air, never more than about 0.3 s behind its hitbox), at the Crabling's average speed; the legs stay solid.
- Shellsnail leaves a short damaging trail (the game's own jellyfish trail, smaller; runs on every peer like the vanilla one). Each bit fades after TrailSeconds (3 s).
- Leapling charge-up leap: now and then it crouches and wiggles for about half a second, then leaps in one high arc (about 1.1 m, over Crabling-sized mobs, up to 7 m, not through walls) and lands just short of a player. It starts on its next hop (at most 0.7 s later) and plans the leap from where it will be by then, so it never ends in a tiny hop from close by. Its own 1.4 s clip; the host decides and tells every player with a named message, and steers the hitbox along the same arc frame by frame so the Leapling really lands where it is drawn.
- Both animated with baked vertex animation in the game's own format and shader; spawn through the game's wave picker.
- Spine Urchin (EnemyType 1002, cloned from the Spitter): a spiky ball on four legs that scuttles in a quick trot (0.4 s, diagonal pairs, the ball rides the steps on a spring, fangs clack). Uses the Spitter's own shooter, but fires a fan of 3 spines (config SpinesPerShot, Spread); the spine is made in code (thin cone, magenta base, cream tip) and flies point first.
- Sporecap (EnemyType 1003, cloned from the Stinkbug): walking mushroom with a bouncy waddle (0.375 s: feet step, stalk rolls over the planted foot, arms swing, the heavy cap wobbles after each step). Bursts into the Stinkbug's lingering cloud when it dies, recoloured to a lilac spore haze.
- Our walking monsters' models are kept upright (self-tests caught the Shellsnail lying on its side later in a run); the first tilt is logged with the transforms above the model.
- Snail trail: the segment pool gets the run data before it wakes (it threw a NullReferenceException once per run before).
- Config per monster: on/off, spawn share, first wave, health/damage/speed/XP multipliers, visual scale (Shellsnail defaults to 0.75, about a Snipjaw's bulk); Leapling pack size; debug spawn hotkey.
