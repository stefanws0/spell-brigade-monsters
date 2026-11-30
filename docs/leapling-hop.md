# Leapling hop: how real frogs jump

The hop loop (`tools/anim/leapling.py`) follows the four phases described in frog-jumping research:

1. **Preparation / crouch**: the frog sits low with the nose slightly up and the hind legs folded under the body.
2. **Take-off** (~80 ms): the hind legs push the body forward and up, extending straight back along the body line.
   The ilio-sacral joint straightens the back so the push lines up with the torso, and the body pitches nose-up.
   The front feet leave the ground first and fold back against the chest.
3. **Flight**: the body follows a ballistic arc. The hind legs trail fully extended, then fold forward under the body
   before touch-down. The body rotates nose-down in mid-air to set up the landing, and the front legs reach forward.
4. **Landing** ("hands, belly, feet"): the forelimbs touch first and absorb the impact, the belly settles, the hind
   feet slap down under the body, and the body tips back up into the next crouch.

Rig: the Meshy auto-rig of this very mesh (`assets/source/leapling/Leapling_skin.npz`, made by
`tools/anim/import_skin.py` from the rigged GLB; same 854 vertices in the same order). Each leg is rigid thigh / shin /
foot (upper arm / forearm / hand in front), posed with two-bone IK, so the legs fold and unfold instead of stretching.
Planted feet stay flat; in the air the hind feet point straight on from the shin, then fold back before landing.

Timing in the loop: 0.7 s (28 frames at 40 fps); take-off 0.20-0.30, airborne 0.30-0.76, landing 0.76-0.82.
In the air the legs trail behind instead of dangling, and the body pitches up at take-off and down at landing.

Movement follows the hop (`Core/HopMotion.cs`, `Game/HopDriver.cs`, host only): the navigator's speed multiplier is
the game's own multiplier times a hop factor (0 while sitting, a push at take-off, full speed in the air, a short
slide on landing; averages 1). The phase is the shader's own (Time.timeSinceLevelLoad x framerate), so all Leaplings
hop in step. Co-op clients see the host's movement through the game's snapshot delay, so their hops can be a little
out of step with the animation.

Sources:
- Jumping in frogs, review of the jump phases: https://pmc.ncbi.nlm.nih.gov/articles/PMC6170761
- Fore- and hindlimb cooperation in Rana dybowskii vs Xenopus ("hands-belly-feet" landing): https://www.ncbi.nlm.nih.gov/pmc/articles/PMC8216972/
- Ilio-sacral hinge and take-off angle (Collings et al.): https://eprints.keele.ac.uk/id/eprint/12085
