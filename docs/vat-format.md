# How the game's horde mobs are animated, and how this mod bakes its own

## Vanilla format (decoded 2026-11-30 from Crabling, checked on Snipjaw)

Horde mobs (Crabling, Snipjaw, Tripod, Spitter, ...) have no skeleton or Animator. `VisualsRoot/<Name>_Visual` holds a
MeshFilter, a MeshRenderer and a `VertexAnimationSpeedHandler`. The material uses `Shader Graphs/BakedVertexAnimation_Lit`:

| Property | Crabling | Meaning |
|---|---|---|
| `_AnimationTexture` | `crabling_move_baked`, 204 x 25, RGB24 | one looping move clip |
| `_VertexCount` | 204 | texture width |
| `_Frames` / `_Framerate` | 25 / 90 | texture height / playback fps (loop 0.28 s) |
| `_BakedAnimationCenter` | (-0.002, 0.334, -0.079) | (min + max) / 2 of all frames |
| `_BakedAnimationScale` | (0.589, 0.395, 0.453) | (max - min) / 2 of all frames |

Decoding (tools/vat_decode_vanilla.py, mean error vs. the rest mesh 2.5 cm, which is the walk pose itself):

- texel at x = vertex index (mesh vertex order, shader uses the vertex id; the mesh has only UV0), y = frame
- row 0 = frame 0; the loop wraps from the last row to row 0 (no repeated end frame; the wrap step is as small as a normal step)
- `pos = center + (rgb / 255 * 2 - 1) * scale`, R G B = object-space x y z (Unity axes, +Z = the mob's front)
- the texture is linear (`m_ColorSpace 0`; the albedo is sRGB), bilinear filtered, wrap Repeat, no mips
- normals are the mesh's own (not animated)

`VertexAnimationSpeedHandler.Awake` reads `_Framerate` / `_Frames` from the renderer's shared material and only changes
the framerate (through a MaterialPropertyBlock) while the mob is slowed or frozen. Playback speed does not follow
movement speed.

The other maps: `_BaseMap` albedo, `_EmissionMap` (only the eyes glow), `_DarkColor` / `_DarkEmmision` (the violet
look while Dark-corrupted).

## This mod's pipeline

1. `tools/anim/meshio.py` reads the Meshy OBJ, splits vertices at UV seams exactly like Unity, converts to Unity axes
   (X mirrored, winding reversed), smooth normals. That vertex order is final: the mod builds the Mesh itself.
2. `tools/anim/shellsnail.py`, `tools/anim/leapling.py`: a code rig (bones with pivots, linear blend skinning, weight
   fields from position + painted colour) driven by keyed looping curves and settled springs for overlap. Every channel
   is periodic, so the loops are seamless by construction.
3. `tools/anim/bake.py` encodes the frames in the vanilla format and writes `assets/<Name>.sbm` (mesh + VAT + params,
   layout in `tools/anim/vat.py`), the albedo, emission and dark maps, and `<Name>_vat.png` for review.
4. `tools/blender/vat_review.py` decodes the `.sbm` the way the shader does and renders every frame;
   `tools/review_sheet.py` makes `docs/review/<Name>_frames.png`, `<Name>_loop.gif` and `<Name>_ingame_size.png`.

```
python tools/anim/bake.py                      # both creatures (and `vanilla` for the comparison meshes)
blender -b -P tools/blender/vat_review.py -- <out> 320 "Shellsnail=assets/Shellsnail.sbm|assets/Shellsnail.png" ...
python tools/review_sheet.py <out> Shellsnail docs/review
```
