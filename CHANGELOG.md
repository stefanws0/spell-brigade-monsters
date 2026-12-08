# Changelog

## 0.1.5

- A Sporecap bursting near you now gives the camera a short shake, like the game's own heavy hits. New setting [Feel] ScreenShake (0 = off).
- The borrowed sounds now vary slightly in pitch, so the same sound many times in a row does not sound stamped.

## 0.1.4

- The new monsters' attacks now make sound, borrowed from the game's own effects: a Leapling charging up, taking off and landing, a Sporecap swelling and bursting, and an Urchin's spine splitting. A whole pack at once plays as one sound.
- New [Sound] settings: on/off, volume, and which game sound each attack uses.

## 0.1.3

- Smoother on slower PCs: the mod no longer searches the whole level during a run. It reads the game's own player and enemy lists, notices spore clouds as they appear, and looks up the landing-warning circle only once.

## 0.1.2

- Lighter on slower PCs: the search for a Sporecap's spore cloud now runs only just after a Sporecap dies, instead of ten times a second whenever one is nearby.

## 0.1.1

- Fixed: while a Leapling charged up its leap, its hitbox could sit up to a metre ahead of it (mostly under heavy load), so you could be hit by an invisible frog. The hitbox now stays under the frog for the whole leap.

## 0.1.0

First release. Four new enemies join the waves:

- **Leapling**: a fast frog that hops in packs of five. Now and then it charges up (blinks red, swells and trembles), then leaps in a high arc to land just short of you. A red circle warns where it lands.
- **Shellsnail**: a slow, armoured snail that leaves a short damaging slime trail.
- **Spine Urchin**: a spiky ball that fires one big spine, which splits into a ring of six smaller spines in mid-air.
- **Sporecap**: a walking mushroom. If it reaches you, it swells up and bursts (a red circle shows the blast). If you kill it first, it only leaves a lingering spore cloud.

All four use the game's own enemy systems (elements, corruption, freezing, slows, XP drops) and are configurable per monster.
