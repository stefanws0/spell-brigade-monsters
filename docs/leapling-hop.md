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

Movement follows the hop (`Core/HopMotion.cs`, `Game/FrogMotion.cs`, every player): the game moves the Leapling's
root at a steady speed (changing the navigator's speed multiplier did not show up in game, see the 0.1.0 logs), so
the model is drawn where the root was a moment ago, and that moment only advances while the frog is in the air
(`MotionCurve`: 0 while sitting, a push at take-off, even speed in the air, a short slide on landing). The model sits
still, then hops forward, and is never more than about 0.33 s behind its hitbox. The phase is the shader's own
(Time.timeSinceLevelLoad x framerate), so it always matches the clip.

Charge-up leap (`Game/HopDriver.cs` host, `Game/LeapNet.cs`, `Game/FrogMotion.cs`): its own clip `Leapling_leap.sbm`
(56 frames = two hop loops, so it starts and ends on a hop loop's first frame): crouch and rump wiggle until 0.40,
push 0.40-0.47, airborne to 0.82 with an apex of 1.1 m, landing slide to 0.87. The host picks the landing spot on a
leap clip start (0.8 m short of a player 3.5-10 m away, at most 7 m, stopped at the walkable area's edge), locks the
Leapling's movement, sends a named message, puts the pathfinding agent down on the spot at 0.82 and unlocks at 0.9.
Every player shows the clip on a second, hidden renderer next to the main one and carries it from where the frog sat
to the landing spot; afterwards the model waits there for the hitbox to arrive. Clients start at their own next clip
start, so they see the leap up to 1.4 s after the host.

Sources:
- Jumping in frogs, review of the jump phases: https://pmc.ncbi.nlm.nih.gov/articles/PMC6170761
- Fore- and hindlimb cooperation in Rana dybowskii vs Xenopus ("hands-belly-feet" landing): https://www.ncbi.nlm.nih.gov/pmc/articles/PMC8216972/
- Ilio-sacral hinge and take-off angle (Collings et al.): https://eprints.keele.ac.uk/id/eprint/12085
