namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Every player: where a Leapling's model is drawn. The game moves the Leapling itself (its root) at a steady speed;
/// the model is drawn where the root was a moment ago, and that moment advances only while the frog is in the air
/// (HopMotion.Hop), so the model sits still, then hops forward at an even speed, in time with the hop clip. It stays
/// at most about a third of a second behind its hitbox. A leap swaps in the charge-up clip (a second renderer, see MonsterFactory) on a hop loop's
/// first frame and carries the model from where it sits to the landing spot along HopMotion.Leap; afterwards the
/// model waits on the landing spot until the root has caught up.
/// </summary>
[HarmonyPatch]
internal static class FrogMotion
{
    private sealed class Frog
    {
        public EnemyNavigationController Nav = null!;
        public ulong NetId;
        public Transform Root = null!, VisRoot = null!, Visual = null!, LeapVisual = null!;
        public MeshRenderer MainRenderer = null!, LeapRenderer = null!;
        public Vector3 BaseLocal;
        public Quaternion BaseLocalRot;
        public Vector3 Offset;
        public Vector3 LastSample;
        public bool HasSample;
        public float LastPhase;
        public readonly RootTrack Track = new();

        // leap
        public bool Pending, Playing;
        public double Start;
        public Vector3 From, To;
        public bool DustDone;
        public float LeapU;
        public Quaternion Facing;
        public float HoldUntil, TurnStart = -10f;
        public Quaternion TurnFrom;
        public float CheckAt = -1f;
        public Vector3 Drawn;      // where the model was drawn last frame (hop and leap)
        public bool HasDrawn;
        public float LeapEndedAt = -10f;
        public readonly List<GameObject> Warnings = new(); // its landing warning and blob shadow while a leap is on
        public HealthContainer? Health;
        public bool AbortChecked;

        // the game gives every mob its own animation offset (Enemy.InitializeAnimationOffset, through the
        // renderer's property block), so each frog's clip runs shifted by this many frames
        public float AnimOffset;
        public float OffsetReadAt = -10f;

        // the clip clock (Stefan 1 Dec: "still not synced with their animation"): the game slows or stops a mob's
        // vertex animation when the mob is slowed or frozen (VertexAnimationSpeedHandler changes _Framerate and keeps
        // the frame continuous through _AnimationOffset). The model's movement used a fixed 40 fps, so a slowed frog
        // moved on while its clip lagged. Now the frame the shader shows is read from the renderer every frame and
        // both the hop movement and the leap (clip and movement) run on how far that frame has advanced.
        public float BaseFps = HopMotion.Framerate;
        public double Frame, PrevFrame;    // the hop clip frame the shader shows (not wrapped)
        public bool HasFrame;
        public double Clip;                // clip seconds (at the clip's own 40 fps) this frog has lived through
        public float Fps;                  // the main clip's framerate now (40 normal, less when slowed, 0 frozen)
        public float Phase;                // hop loop phase 0..1 the shader shows
        public double LeapClip0;           // Clip when the leap clip's frame 0 showed
        public float PendingSince;

        // the hitbox (root) pinned under the model from push-off until the game's own root has caught up after landing
        public bool Pin;
        public bool Probing; // self-test probe owns the renderers
        public GameObject RootGo = null!; // cached: reading .gameObject every frame makes a new interop wrapper
        public Vector3 PinAt;
        public float PinUntil;
    }

    private static readonly int OffsetId = Shader.PropertyToID("_AnimationOffset");
    private static readonly int FramesId = Shader.PropertyToID("_Frames");
    private static readonly int FramerateId = Shader.PropertyToID("_Framerate");
    private static MaterialPropertyBlock? _mpb;

    /// <summary>
    /// Reads the hop clip frame the shader shows now (time x _Framerate + _AnimationOffset, from the renderer's
    /// property block, where the game's speed handler writes them) and advances the frog's clip clock by it.
    /// </summary>
    private static void ReadClip(Frog f, double t)
    {
        _mpb ??= new MaterialPropertyBlock();
        f.MainRenderer.GetPropertyBlock(_mpb);
        float fps = _mpb.HasFloat(FramerateId) ? _mpb.GetFloat(FramerateId) : f.BaseFps;
        float off = _mpb.HasFloat(OffsetId) ? _mpb.GetFloat(OffsetId) : 0f;
        if (fps < 0f) fps = 0f;
        // the shader ignores _AnimationOffset (round 58c: four offsets at fps 0, one pose), so it shows time x fps
        double frame = t * fps;
        if (f.HasFrame)
        {
            double d = frame - f.Frame;
            // a new offset from the game (pool reuse, spawn) makes the clip jump: the clock only counts real play
            if (d < 0 || d > 8) { d = Math.Max(0f, Time.deltaTime) * fps; ClockJumps++; }
            f.Clip += d / HopMotion.Framerate;
        }

        if (Math.Abs(fps - f.Fps) > 0.5f && _speedLogs++ < 6)
            ModLog.Info($"Leapling clip speed {fps:0.#} fps (normal {f.BaseFps:0.#}): {(fps < 0.5f ? "frozen" : fps < f.BaseFps - 0.5f ? "slowed" : "normal")}; its hop and leap follow the clip.");
        f.PrevFrame = f.HasFrame ? f.Frame : frame;
        f.Frame = frame;
        f.HasFrame = true;
        f.Fps = fps;
        f.AnimOffset = off;
        double w = frame / HopMotion.HopFrames;
        f.Phase = (float)(w - Math.Floor(w));
    }

    private static int _speedLogs;

    private static int _deathLogs;

    private const float MaxOffset = 1.5f;       // the model never trails its hitbox by more than this while hopping
    private static readonly float Lead = 1f - HopMotion.SlideEnd; // the model lags least on landing
    private const float HoldSeconds = 0.4f;     // after a leap the model waits at most this long for the root (was 1.5 s:
                                                // the root walked on, then the model snapped after it, Stefan 30 Nov)
    private const float CatchUpSpeed = 9f;      // m/s: the drawn model never jumps; a big gap closes as a quick hop-slide
    private const float TurnSeconds = 0.25f;

    private static readonly Dictionary<IntPtr, Frog> Frogs = new();
    private static readonly Dictionary<ulong, Frog> ById = new();
    private static readonly List<IntPtr> Gone = new();
    private static int _seen;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null || (int)enemy.enemyType != Monsters.Leapling.EnemyType || enemy.visualsRoot == null) return;
            var visual = enemy.visualsRoot.Find(Monsters.Leapling.Name + "_Visual");
            var leap = enemy.visualsRoot.Find(MonsterFactory.LeapVisualName);
            if (visual == null || leap == null)
            {
                ModLog.WarnOnce("frog-parts", "Leapling: model parts not found; it hops in place and does not leap.");
                return;
            }

            var f = new Frog
            {
                Nav = __instance, NetId = __instance.NetworkObjectId, Root = __instance.transform, RootGo = __instance.gameObject, VisRoot = enemy.visualsRoot,
                Visual = visual, LeapVisual = leap, MainRenderer = visual.GetComponent<MeshRenderer>(), LeapRenderer = leap.GetComponent<MeshRenderer>(),
                BaseLocal = Vector3.zero, BaseLocalRot = visual.localRotation,
            };
            f.Health = __instance.GetComponent<HealthContainer>();
            var mat = f.MainRenderer != null ? f.MainRenderer.sharedMaterial : null;
            if (mat != null && mat.HasProperty(FramerateId) && mat.GetFloat(FramerateId) > 1f) f.BaseFps = mat.GetFloat(FramerateId);
            Reset(f);
            Frogs[__instance.Pointer] = f;
            ById[f.NetId] = f;
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("frog-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance)
    {
        if (!Frogs.TryGetValue(__instance.Pointer, out var f)) return;
        Frogs.Remove(__instance.Pointer);
        if (ById.TryGetValue(f.NetId, out var g) && g == f) ById.Remove(f.NetId);
        try
        {
            Reset(f);
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("frog-despawn", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>Back to the plain hop: main model on, leap model off, model on its root (spawned objects are pooled).</summary>
    private static void Reset(Frog f)
    {
        if (f.Warnings.Count > 0) WarningsCleared++;
        ClearWarnings(f);
        f.Pending = f.Playing = false;
        f.Offset = Vector3.zero;
        f.HasSample = false;
        f.HasDrawn = false;
        f.HasFrame = false;
        f.Pin = false;
        f.Track.Clear();
        f.HoldUntil = 0f;
        f.TurnStart = -10f;
        if (f.Visual != null && !f.Visual.WasCollected)
        {
            f.Visual.localPosition = f.BaseLocal;
            f.Visual.localRotation = f.BaseLocalRot;
        }

        if (f.MainRenderer != null && !f.MainRenderer.WasCollected) f.MainRenderer.enabled = true;
        if (f.LeapRenderer != null && !f.LeapRenderer.WasCollected) f.LeapRenderer.enabled = false;
    }

    /// <summary>
    /// A leap order: from the host's own HopDriver (local, given on a leap clip start, so it plays at once), or the
    /// host's message on a client (which starts at its own next leap clip start, at most 1.4 s later).
    /// </summary>
    public static bool Order(LeapOrder order, bool local) => Order(order, local, out _);

    /// <summary>
    /// The shader time this frog's leap would start if ordered now: its next hop-loop start (at most 0.7 s away, so
    /// the leap clip takes over from the hop's first frame, which it shares), or -1 when it cannot leap now.
    /// </summary>
    public static double PlanStart(ulong networkObjectId)
    {
        if (!ById.TryGetValue(networkObjectId, out var f) || f.Playing || f.Pending || !f.HasFrame) return -1;
        if (f.Fps < 1f) return -1; // frozen: its clip does not reach a loop start
        double left = (1.0 - f.Phase) * HopMotion.HopFrames / f.Fps;
        return ShaderClock.Now + left;
    }

    /// <summary>
    /// Host steering (HopDriver): the share of the leap clip this frog's model has played (0..1), -1 while it waits for
    /// its hop loop to start the leap, 2 when it is not leaping (landed, called off, dead, unknown).
    /// </summary>
    public static float LeapProgress(ulong networkObjectId)
    {
        if (!ById.TryGetValue(networkObjectId, out var f)) return 2f;
        if (f.Pending) return -1f;
        return f.Playing ? Mathf.Clamp01(f.LeapU) : 2f;
    }

    /// <summary>How fast this frog's clip plays now (1 normal, 0.5 slowed by half, 0 frozen); 1 if unknown.</summary>
    public static float ClipSpeed(ulong networkObjectId) =>
        ById.TryGetValue(networkObjectId, out var f) && f.HasFrame && f.BaseFps > 0f ? f.Fps / f.BaseFps : 1f;

    /// <summary>Calls a waiting leap off (the host gave up on it: the frog stayed frozen).</summary>
    public static void Cancel(ulong networkObjectId)
    {
        if (!ById.TryGetValue(networkObjectId, out var f) || !f.Pending) return;
        f.Pending = false;
        MainBlink(f, false);
    }

    /// <summary>start: the shader time the frog's leap clip starts (see PlanStart).</summary>
    public static bool Order(LeapOrder order, bool local, out double start)
    {
        start = PlanStart(order.NetworkObjectId);
        if (start < 0 || !ById.TryGetValue(order.NetworkObjectId, out var f)) return false;
        // the leap clip takes over on the frame the hop loop starts again (frame 0 of both clips is the same crouch)
        f.Start = start;
        f.To = new Vector3(order.X, order.Y, order.Z);
        f.Pending = true;
        f.PendingSince = Time.time;
        return true;
    }

    public static void Tick()
    {
        if (Frogs.Count == 0) return;
        double t = ShaderClock.Now;
        float now = Time.time;
        foreach (var kv in Frogs)
        {
            var f = kv.Value;
            if (f.Root == null || f.Root.WasCollected || f.Visual == null || f.Visual.WasCollected || f.LeapVisual == null || f.LeapVisual.WasCollected)
            {
                Gone.Add(kv.Key);
                continue;
            }

            // a frog killed during its crouch or leap: the warning goes at once and the leap is called off (Stefan
            // 30 Nov: "when a frog is dead the red circle is still there"; "spawns a circle but doesn't jump")
            bool dead = !f.RootGo.activeInHierarchy || (f.Health != null && !f.Health.WasCollected && f.Health.CurrentHealth <= 0f);
            if (dead)
            {
                if (f.Warnings.Count > 0 || f.Pending || f.Playing)
                {
                    WarningsCleared++;
                    if (_deathLogs++ < 3) ModLog.Info($"Leapling died {(f.Playing ? "mid-leap" : f.Pending ? "before its leap started" : "just after landing")}: its landing warning is removed.");
                    ClearWarnings(f);
                    if (f.Playing) EndLeap(f, f.VisRoot.TransformPoint(f.BaseLocal), now);
                    f.Pin = false;
                    f.Pending = false;
                }

                continue;
            }

            ReadClip(f, t);
            float phase = f.Phase;
            float progress = HopMotion.Hop.Progress(phase);
            var root = f.Root.position;
            f.Track.Add(f.Clip, root);
            var home = f.VisRoot.TransformPoint(f.BaseLocal); // where the game would draw the model
            var lift = home - root;                          // the model's offset from its root (0 for our prefab)

            if (f.Pending)
            {
                // the hop loop the shader shows just started again: the leap clip takes over from this very frame
                if (Math.Floor(f.Frame / HopMotion.HopFrames) > Math.Floor(f.PrevFrame / HopMotion.HopFrames)) { MainBlink(f, false); BeginLeap(f, lift); }
                else if (now - f.PendingSince > 3f) { f.Pending = false; MainBlink(f, false); } // frozen too long: the host gives up too
                else MainBlink(f, FlashOn && ((now - f.PendingSince) * 4f) % 1f < 0.35f); // the fuse starts while it waits
            }

            if (f.Playing)
            {
                float leapFrame = (float)((f.Clip - f.LeapClip0) * HopMotion.Framerate);
                float u = leapFrame / HopMotion.LeapFrames;
                f.LeapU = u;
                SetLeapFrame(f, Mathf.Min(leapFrame, HopMotion.LeapFrames - 0.01f));
                if (!f.DustDone && u >= HopMotion.Leap.AirEnd)
                {
                    // the payoff: a dust ring bursts out where it lands
                    f.DustDone = true;
                    ClearWarnings(f); // landed: the warning and shadow go now, however long the leap took
                    Sounds.Play(Sounds.Kind.Land, f.To);
                    Fx.Spawn("Leapling_LandingDust", Fx.Transparent("dust", Fx.RingTex), f.To, new Color(0.96f, 0.88f, 0.74f, 0.9f),
                        0.45f, 0.5f * f.Visual.localScale.x, 2.4f * f.Visual.localScale.x, fadeIn: 0.02f, fadeOut: 0.3f);
                }

                // the game can stop the frog itself mid-leap (frozen, stunned, knocked away): halfway through the air
                // its hitbox should have covered a good part of the way; if it has hardly moved, the leap is called
                // off instead of the model flying alone to a warning the frog never reaches
                if (!f.AbortChecked && u >= (HopMotion.Leap.AirStart + HopMotion.Leap.AirEnd) * 0.5f)
                {
                    f.AbortChecked = true;
                    var gone = f.Root.position - f.From;
                    var whole = f.To - f.From;
                    gone.y = whole.y = 0f;
                    if (whole.magnitude > 1.5f && Vector3.Dot(gone, whole.normalized) < 0.1f * whole.magnitude)
                    {
                        Aborted++;
                        if (Aborted <= 3) ModLog.Info($"Leapling leap called off mid-air: its hitbox moved {Vector3.Dot(gone, whole.normalized):0.00} of {whole.magnitude:0.00} m (the game held it: frozen, stunned or knocked back); warning removed.");
                        ClearWarnings(f);
                        f.To = root + lift;
                        EndLeap(f, root + lift, now);
                        continue;
                    }
                }

                if (u < 1f)
                {
                    float p = HopMotion.Leap.Progress(u);
                    var air = Vector3.Lerp(f.From, f.To, p);
                    if (_traceFrog == f)
                    {
                        // shader frame the leap model shows now, share of the way the model has travelled, and how
                        // far the hitbox (root) has come: the frame should be mid-air (about 19-33) while it travels
                        _mpb ??= new MaterialPropertyBlock();
                        f.LeapRenderer.GetPropertyBlock(_mpb);
                        int frame = (int)Math.Floor(ShownLeapFrame(f)); // what the leap renderer shows
                        var rd = f.Root.position - f.From;
                        rd.y = 0f;
                        var full = f.To - f.From;
                        full.y = 0f;
                        Trace.Append($"{frame}:{p:0.00}:{(full.magnitude > 0.01f ? Vector3.Dot(rd, full.normalized) / full.magnitude : 0f):0.00} ");
                    }

                    // the hitbox sits under the model for the whole leap, the charge-up included: a hopping frog's
                    // hitbox runs up to about 1 m ahead of its model, and round 62 (heavy load, slowed) caught it
                    // waiting 0.42 of the way along through the crouch, an invisible frog a player could touch
                    f.Pin = true;
                    f.PinAt = air - lift;

                    f.Visual.SetPositionAndRotation(air, f.Facing);
                    f.Drawn = air;
                    f.HasDrawn = true;
                    // the charge-up trembles side to side, harder as it builds
                    float ch = Charge(u);
                    var jitter = ch > 0f ? f.Facing * Vector3.right * (0.07f * ch * f.Visual.localScale.x * Mathf.Sin(2f * Mathf.PI * 11f * u * HopMotion.LeapFrames / HopMotion.Framerate)) : Vector3.zero;
                    f.LeapVisual.SetPositionAndRotation(air + jitter, f.Facing);
                    f.LeapVisual.localScale = Vector3.Scale(f.Visual.localScale, ChargeScale(u));
                    continue;
                }

                EndLeap(f, root + lift, now);
            }

            // the leap model shows only during a leap, whatever else switches renderers on
            if (f.Probing) continue;
            if (f.LeapRenderer.enabled) f.LeapRenderer.enabled = false;

            // hop: draw the root's position from a moment ago that only advances during the hop
            float lag = (phase - progress + Lead) * HopMotion.Period;
            var sample = f.Track.At(f.Clip - lag) + lift;
            if (!f.HasSample)
            {
                f.LastSample = sample;
                f.HasSample = true;
            }

            var step = sample - f.LastSample;
            step.y = 0f;
            f.LastSample = sample;
            float p0 = phase < f.LastPhase ? 0f : HopMotion.Hop.Progress(f.LastPhase);
            f.LastPhase = phase;
            float rest = 1f - p0;
            float share = rest > 1e-4f ? Mathf.Clamp01((progress - p0) / rest) : 0f;
            // around a leap the root may jump to the landing spot before (client) or after (host) the model gets
            // there: the model then stays where it is instead of sliding after it
            bool leapNear = f.Pending || now < f.HoldUntil;
            if (leapNear && (step.magnitude > 2f || f.Offset.magnitude > 0.5f)) f.Offset -= step; // hold still
            else f.Offset *= 1f - share;                                                         // or catch up during the hop
            f.Offset.y = 0f;
            var pos = sample + f.Offset;
            var away = pos - home;
            away.y = 0f;
            float max = leapNear ? 12f : MaxOffset;
            if (away.magnitude > max) pos = home + away.normalized * max;
            pos.y = home.y;

            var natural = f.VisRoot.rotation * f.BaseLocalRot;
            float k = (now - f.TurnStart) / TurnSeconds;
            var rot = k < 1f ? Quaternion.Slerp(f.TurnFrom, natural, k * k * (3f - 2f * k)) : natural;
            // no teleports: knockback, a speed buff or the end of a leap can open a gap the hop cannot cover; the
            // model closes it at CatchUpSpeed instead of snapping (Stefan 30 Nov: "lagging behind and tping")
            if (f.HasDrawn)
            {
                var jump = pos - f.Drawn;
                jump.y = 0f;
                float maxStep = CatchUpSpeed * Mathf.Max(Time.deltaTime, 1e-4f);
                if (jump.magnitude > maxStep)
                {
                    if (jump.magnitude > 0.3f)
                    {
                        Slides++;
                        if (Slides <= 6)
                            ModLog.Info($"Leapling model would have jumped {jump.magnitude:0.00} m in one frame ({(now - f.LeapEndedAt < 2f ? $"{now - f.LeapEndedAt:0.00} s after a leap" : "while hopping")}, " +
                                        $"model {(pos - home).magnitude:0.00} m from its hitbox); it slides there instead.");
                    }

                    var p2 = f.Drawn + jump.normalized * maxStep;
                    pos = new Vector3(p2.x, pos.y, p2.z);
                    // keep the hop maths in step with where the model really is
                    var diff = pos - (sample + f.Offset);
                    diff.y = 0f;
                    f.Offset += diff;
                }
            }

            if (f.HasDrawn && !leapNear)
            {
                // self-test: how much the hop model moves while the clip shows it in the air vs sitting
                var mv = pos - f.Drawn;
                mv.y = 0f;
                if (phase >= HopMotion.PushStart - 0.02f && phase <= HopMotion.SlideEnd + 0.02f) MovedInAir += mv.magnitude;
                else MovedSitting += mv.magnitude;
            }

            f.Drawn = pos;
            f.HasDrawn = true;
            f.Visual.SetPositionAndRotation(pos, rot);

            if (f.CheckAt > 0f && now >= f.CheckAt)
            {
                f.CheckAt = -1f;
                var d = f.Root.position - f.To;
                var m = f.Visual.position - f.To;
                d.y = m.y = 0f;
                ModLog.Info($"Leap seen: 0.5 s after landing the Leapling (hitbox) is {d.magnitude:0.00} m and its model {m.magnitude:0.00} m from the landing spot.");
            }
        }

        foreach (var k in Gone)
        {
            if (Frogs.TryGetValue(k, out var f) && ById.TryGetValue(f.NetId, out var g) && g == f) ById.Remove(f.NetId);
            Frogs.Remove(k);
        }

        Gone.Clear();
    }

    /// <summary>The leap renderer shows exactly this frame (its framerate 0, the frame in its offset).</summary>
    private static void SetLeapFrame(Frog f, float frame)
    {
        _mpb ??= new MaterialPropertyBlock();
        f.LeapRenderer.GetPropertyBlock(_mpb);
        // In game the shader ignores _AnimationOffset from a property block (round 58/58b probes: every offset showed
        // the same pose; with fps 0 that was frame 0, so the leaping frog was a sliding statue - Stefan's "no charge
        // up, they just float/teleport"). It shows frame = shader time x _Framerate (wrapped by _Frames), so the
        // wanted frame is set through the framerate alone: fps = frame / time, re-set every frame.
        float fr = Mathf.Clamp(frame, 0f, HopMotion.LeapFrames - 0.01f);
        double t = ShaderClock.Now;
        float fps = t > 0.05 ? (float)(fr / t) : 0f;
        _mpb.SetFloat(FramerateId, fps);
        _mpb.SetFloat(FramesId, HopMotion.LeapFrames);
        _mpb.SetFloat(OffsetId, 0f);
        // charge-up tell, part 2 (second review of round 58d: the swell alone rated 2/5 from the top-down camera).
        // The game's _HitFlash is all or nothing (round 58f probes: 0 = normal, 0.1 and up = the whole frog in
        // _HitColor), so it blinks like a fuse: short red blinks, faster and faster until push-off.
        float c = Charge(fr / HopMotion.LeapFrames);
        float flash = 0f;
        if (c > 0.15f)
        {
            float secs = fr / HopMotion.Framerate;
            // blink rate rises; integrate it so the blinks stay evenly spaced as it speeds up
            float cycles = 5f * secs + 4.5f * secs * secs / 0.55f; // 5 -> 14 blinks a second
            float ph = cycles - Mathf.Floor(cycles);
            flash = ph < 0.35f ? 1f : 0f;
        }
        if (FlashOn)
        {
            _mpb.SetColor(HitColorId, ChargeColor);
            _mpb.SetFloat(HitFlashId, flash);
        }
        f.LeapRenderer.SetPropertyBlock(_mpb);
    }

    /// <summary>The slow first blinks of the charge fuse while the frog waits for its hop loop to end.</summary>
    private static void MainBlink(Frog f, bool on)
    {
        _mpb ??= new MaterialPropertyBlock();
        f.MainRenderer.GetPropertyBlock(_mpb);
        if (!on && (!_mpb.HasFloat(HitFlashId) || _mpb.GetFloat(HitFlashId) == 0f)) return;
        var mat = f.MainRenderer.sharedMaterial;
        // off: the game's own hit colour back, so a hit still flashes the way the game draws it
        _mpb.SetColor(HitColorId, on || mat == null || !mat.HasProperty(HitColorId) ? ChargeColor : mat.GetColor(HitColorId));
        _mpb.SetFloat(HitFlashId, on ? 1f : 0f);
        f.MainRenderer.SetPropertyBlock(_mpb);
    }

    /// <summary>Self-test switch: the charge flash (its shader semantics are being probed).</summary>
    public static bool FlashOn = true;

    /// <summary>Self-test: leap frame 0 with a given _HitColor/_HitFlash, set on a cleared property block.</summary>
    public static bool ProbeFlash(Transform? root, Color? color, float flash)
    {
        var f = ByRoot(root);
        if (f == null) return false;
        f.LeapVisual.SetPositionAndRotation(f.Visual.position, f.Visual.rotation);
        f.LeapVisual.localScale = f.Visual.localScale;
        _mpb ??= new MaterialPropertyBlock();
        _mpb.Clear();
        _mpb.SetFloat(FramerateId, 0f);
        _mpb.SetFloat(FramesId, HopMotion.LeapFrames);
        if (color.HasValue) _mpb.SetColor(HitColorId, color.Value);
        if (flash >= 0f) _mpb.SetFloat(HitFlashId, flash);
        f.LeapRenderer.SetPropertyBlock(_mpb);
        f.LeapRenderer.enabled = true;
        f.MainRenderer.enabled = false;
        f.Probing = true;
        return true;
    }

    public static string FlashInfo(Transform? root)
    {
        var f = ByRoot(root);
        if (f == null) return "no frog";
        var m = f.LeapRenderer.sharedMaterial;
        string P(string n) => m != null && m.HasProperty(n) ? (n.Contains("Color") ? m.GetColor(n).ToString() : m.GetFloat(n).ToString("0.###")) : "-";
        return $"leap material _HitFlash {P("_HitFlash")}, _HitColor {P("_HitColor")}, _EmissionColor {P("_EmissionColor")}";
    }

    private static readonly int HitFlashId = Shader.PropertyToID("_HitFlash");
    private static readonly int HitColorId = Shader.PropertyToID("_HitColor");
    private static readonly Color ChargeColor = new(1f, 0.3f, 0.15f, 1f);

    /// <summary>0 sitting, rising to 1 just before push-off, back to 0 at push-off.</summary>
    private static float Charge(float u)
    {
        static float S(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }
        return S(0.03f, 0.36f, u) * (1f - S(0.38f, 0.42f, u));
    }

    /// <summary>The leap frame the shader shows now: shader time x the leap renderer's _Framerate, wrapped.</summary>
    private static float ShownLeapFrame(Frog f)
    {
        _mpb ??= new MaterialPropertyBlock();
        f.LeapRenderer.GetPropertyBlock(_mpb);
        double fps = _mpb.HasFloat(FramerateId) ? _mpb.GetFloat(FramerateId) : HopMotion.Framerate;
        double fr = ShaderClock.Now * fps;
        return (float)(fr - Math.Floor(fr / HopMotion.LeapFrames) * HopMotion.LeapFrames);
    }

    /// <summary>
    /// The charge-up tell on top of the clip's crouch and rump wiggle (Stefan: "no charge-up"): seen from the top-down
    /// camera the body swells wide and trembles harder and harder, then snaps back at push-off.
    /// </summary>
    private static Vector3 ChargeScale(float u)
    {
        float c = Charge(u);
        if (c <= 0f) return Vector3.one;
        float secs = u * HopMotion.LeapFrames / HopMotion.Framerate;
        float shake = 0.06f * c * Mathf.Sin(2f * Mathf.PI * 13f * secs);
        return new Vector3(1f + 0.3f * c + shake, 1f - 0.25f * c, 1f + 0.3f * c - shake);
    }

    /// <summary>Self-test: show a leap frame through the same path the leap uses (fps = frame / time).</summary>
    public static bool ProbeLeapFrame(Transform? root, float frame)
    {
        var f = ByRoot(root);
        if (f == null) return false;
        f.LeapVisual.SetPositionAndRotation(f.Visual.position, f.Visual.rotation);
        f.LeapVisual.localScale = f.Visual.localScale;
        SetLeapFrame(f, frame);
        f.LeapRenderer.enabled = true;
        f.MainRenderer.enabled = false;
        f.Probing = true;
        return true;
    }

    /// <summary>Self-test: set the hop renderer's own framerate/offset (does the main clip honour the offset?).
    /// Returns the offset and framerate the game had put in its property block.</summary>
    private static bool _mainSaved;
    private static float _mainFps, _mainOff;

    public static string ProbeMain(Transform? root, float framerate, float offset)
    {
        var f = ByRoot(root);
        if (f == null) return "no frog";
        _mpb ??= new MaterialPropertyBlock();
        f.MainRenderer.GetPropertyBlock(_mpb);
        if (!_mainSaved) { _mainSaved = true; _mainFps = _mpb.HasFloat(FramerateId) ? _mpb.GetFloat(FramerateId) : f.BaseFps; _mainOff = _mpb.HasFloat(OffsetId) ? _mpb.GetFloat(OffsetId) : 0f; }
        string had = $"game had _Framerate {(_mpb.HasFloat(FramerateId) ? _mpb.GetFloat(FramerateId).ToString("0.###") : "-")}, _AnimationOffset {(_mpb.HasFloat(OffsetId) ? _mpb.GetFloat(OffsetId).ToString("0.###") : "-")}";
        _mpb.SetFloat(FramerateId, framerate);
        _mpb.SetFloat(OffsetId, offset);
        f.MainRenderer.SetPropertyBlock(_mpb);
        f.LeapRenderer.enabled = false;
        f.MainRenderer.enabled = true;
        f.Probing = true;
        return had;
    }

    private static void BeginLeap(Frog f, Vector3 lift)
    {
        f.Pending = false;
        f.Playing = true;
        Sounds.Play(Sounds.Kind.Leap, f.From);
        f.From = f.Visual.position;
        f.To += lift;
        var dir = f.To - f.From;
        dir.y = 0f;
        var local = Quaternion.Inverse(f.Root.rotation) * f.Visual.rotation;
        f.Facing = dir.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(dir.normalized, Vector3.up) * local : f.Visual.rotation;
        f.LeapVisual.SetPositionAndRotation(f.From, f.Facing);
        f.LeapVisual.localScale = f.Visual.localScale;
        // the leap clip's own offset (frame 0 at Start, see Order) and frame count (the main model's block may
        // carry the hop's)
        // the frames past the loop start this frame already shows: the leap clip shows the same (frame 0 = same crouch)
        double into = f.Frame - Math.Floor(f.Frame / HopMotion.HopFrames) * HopMotion.HopFrames;
        f.LeapClip0 = f.Clip - into / HopMotion.Framerate;
        f.LeapU = (float)(into / HopMotion.LeapFrames);
        SetLeapFrame(f, (float)into);
        f.LeapRenderer.enabled = true;
        f.MainRenderer.enabled = false;
        f.AbortChecked = false;
        LeapsBegun++;
        LeapEffects(f);
        if (_traceNext)
        {
            _traceNext = false;
            _traceFrog = f;
        }
        Sounds.Play(Sounds.Kind.Charge, f.From);
        if (++_seen <= 3) ModLog.Info($"Leap seen {_seen}: charge-up starts, {dir.magnitude:0.0} m to the landing spot.");
    }

    /// <summary>Back to hopping, from the landing spot: the offset makes the model start there.</summary>
    /// <summary>
    /// The tell and the read of the leap from the game's high camera: a pulsing warning ring on the landing spot from
    /// the crouch until it lands, and a blob shadow under the frog that shrinks and fades while it is high up.
    /// </summary>
    private static void LeapEffects(Frog f)
    {
        f.DustDone = false;
        f.LeapU = 0f;
        float s = f.Visual.localScale.x;
        // slowed frogs leap slower (their clip runs slower): the warning lasts until it really lands
        float slow = f.Fps > 1f ? Mathf.Clamp(f.BaseFps / f.Fps, 1f, 4f) : 1f;
        float untilLand = HopMotion.Leap.AirEnd * HopMotion.LeapSeconds * slow;
        // round 24 reviewer: the soft sprite ring read as a blood stain. Now a crisp bright outline (mesh edge, ~0.12 m)
        // that tightens onto the landing spot, and a faint fill that grows to meet it as the frog comes down
        float ringD = Mathf.Max(1.4f, 1.5f * s);
        var leapStart = Time.time;
        ClearWarnings(f);
        var circle = DangerCircle.Show(f.To, ringD * 0.5f, untilLand);
        bool game = circle != null;
        if (game) f.Warnings.Add(circle!);
        if (!game) Keep(f, Fx.Ring("Leapling_LandingWarning", f.To, new Color(1f, 0.32f, 0.05f, 1f), untilLand, ringD * 1.35f, ringD, 0.12f,
            fadeIn: 0.1f, fadeOut: 0.06f, lift: 0.01f)?.Go);
        if (!game) Keep(f, Fx.Ring("Leapling_LandingFill", f.To, new Color(1f, 0.22f, 0.04f, 0.3f), untilLand, 0f, ringD - 0.2f, 0f,
            fadeIn: 0.05f, fadeOut: 0.06f, grow: () => { float u = Mathf.Clamp01((Time.time - leapStart) / untilLand); return u * u; })?.Go);
        var frog = f;
        var shadow = Fx.Spawn("Leapling_BlobShadow", Fx.Transparent("shadow", Fx.DiscTex), f.From, new Color(0f, 0f, 0f, 0.5f),
            HopMotion.LeapSeconds * HopMotion.Leap.SlideEnd * slow, 0.95f * s, 0.95f * s, fadeIn: 0.1f, fadeOut: 0.1f,
            follow: () =>
            {
                var p = frog.LeapVisual != null && !frog.LeapVisual.WasCollected ? frog.LeapVisual.position : frog.To;
                float k = HopMotion.Leap.Progress(Mathf.Clamp01(frog.LeapU));
                p.y = Mathf.Lerp(frog.From.y, frog.To.y, k);
                return p;
            },
            scale: () =>
            {
                float a = Mathf.Clamp01((frog.LeapU - HopMotion.Leap.AirStart) / (HopMotion.Leap.AirEnd - HopMotion.Leap.AirStart));
                return 1f - 0.5f * 4f * a * (1f - a); // smallest at the top of the arc
            });
        if (shadow != null) f.Warnings.Add(shadow.Go);
    }

    private static void Keep(Frog f, GameObject? go)
    {
        if (go != null) f.Warnings.Add(go);
    }

    /// <summary>Removes the frog's landing warning and shadow (it died, despawned, or its leap was called off).</summary>
    private static void ClearWarnings(Frog f)
    {
        foreach (var go in f.Warnings)
            if (go != null && !go.WasCollected) UnityEngine.Object.Destroy(go);
        f.Warnings.Clear();
    }

    public static int WarningsCleared { get; private set; }
    public static int Aborted { get; private set; }

    /// <summary>Self-test: live landing warnings / shadows of the frog whose leap model is `leapVisual`.</summary>
    public static int WarningsOf(Transform? leapVisual)
    {
        if (leapVisual == null) return -1;
        foreach (var f in Frogs.Values)
        {
            if (f.LeapVisual == null || f.LeapVisual.WasCollected || f.LeapVisual.Pointer != leapVisual.Pointer) continue;
            int n = 0;
            foreach (var go in f.Warnings) if (go != null && !go.WasCollected) n++;
            return n;
        }

        return 0; // despawned: nothing of it is left in our lists (Reset cleared them)
    }

    /// <summary>Self-test: landing warnings / shadows still alive, over all frogs.</summary>
    public static int LiveWarnings()
    {
        int n = 0;
        foreach (var f in Frogs.Values)
            foreach (var go in f.Warnings)
                if (go != null && !go.WasCollected) n++;
        return n;
    }

    private static void EndLeap(Frog f, Vector3 home, float now)
    {
        f.Playing = false;
        f.MainRenderer.enabled = true;
        f.LeapRenderer.enabled = false;
        ClearWarnings(f);
        if (f.Pin)
        {
            f.PinAt = f.To - (f.VisRoot.TransformPoint(f.BaseLocal) - f.Root.position);
            f.PinUntil = now + 1f;
        }

        float u = f.Phase;
        float lag = (u - HopMotion.Hop.Progress(u) + Lead) * HopMotion.Period;
        var sample = f.Track.At(f.Clip - lag) + (home - f.Root.position);
        f.Offset = f.To - sample;
        f.Offset.y = 0f;
        f.LastSample = sample;
        f.HasSample = true;
        f.LastPhase = u;
        f.HoldUntil = now + HoldSeconds;
        f.LeapEndedAt = now;
        f.TurnFrom = f.Facing;
        f.TurnStart = now;
        if (_seen <= 3) f.CheckAt = now + 0.5f;
    }

    /// <summary>
    /// After every Update: the game draws an enemy's root (its hitbox) chasing a navigator snapshot from a moment ago,
    /// with smoothing (rounds 45-47: the hitbox at 45-55 % of the way when the model touched down, whatever the
    /// navigator did). During a leap the root is put right under the model instead, on every peer, from push-off;
    /// after landing it stays on the landing spot until the game's own root update stops pulling it away (its navigator
    /// is there too), at most 1 s.
    /// </summary>
    public static void LateTick()
    {
        if (Frogs.Count == 0) return;
        float now = Time.time;
        foreach (var f in Frogs.Values)
        {
            if (!f.Pin) continue;
            if (f.Root == null || f.Root.WasCollected || !f.RootGo.activeInHierarchy)
            {
                f.Pin = false;
                continue;
            }

            var game = f.Root.position; // where the game's own update put it this frame
            if (!f.Playing)
            {
                var pull = game - f.PinAt;
                pull.y = 0f;
                if (now >= f.PinUntil || (now - f.LeapEndedAt > 0.1f && pull.magnitude < 0.01f))
                {
                    f.Pin = false;
                    PinsReleased++;
                    if (PinsReleased <= 3) ModLog.Info($"Leapling hitbox released {now - f.LeapEndedAt:0.00} s after landing (game pull {pull.magnitude:0.000} m/frame).");
                    continue;
                }
            }

            f.Root.position = new Vector3(f.PinAt.x, game.y, f.PinAt.z);
        }
    }

    public static int PinsReleased { get; private set; }

    private static Frog? ByRoot(Transform? root)
    {
        if (root == null || root.WasCollected) return null;
        foreach (var f in Frogs.Values)
            if (f.Root != null && !f.Root.WasCollected && f.Root.Pointer == root.Pointer) return f;
        return null;
    }

    /// <summary>Self-test probe: show the frog's LEAP clip (main model hidden) with these shader values.</summary>
    public static bool ProbeLeap(Transform? root, float framerate, float offset)
    {
        var f = ByRoot(root);
        if (f == null) return false;
        f.LeapVisual.SetPositionAndRotation(f.Visual.position, f.Visual.rotation);
        f.LeapVisual.localScale = f.Visual.localScale;
        _mpb ??= new MaterialPropertyBlock();
        f.LeapRenderer.GetPropertyBlock(_mpb);
        _mpb.SetFloat(FramerateId, framerate);
        _mpb.SetFloat(FramesId, HopMotion.LeapFrames);
        _mpb.SetFloat(OffsetId, offset);
        f.LeapRenderer.SetPropertyBlock(_mpb);
        f.LeapRenderer.enabled = true;
        f.MainRenderer.enabled = false;
        f.Probing = true;
        return true;
    }

    public static void ProbeEnd(Transform? root)
    {
        var f = ByRoot(root);
        if (f == null) return;
        f.Probing = false;
        if (_mainSaved)
        {
            _mainSaved = false;
            _mpb ??= new MaterialPropertyBlock();
            f.MainRenderer.GetPropertyBlock(_mpb);
            _mpb.SetFloat(FramerateId, _mainFps);
            _mpb.SetFloat(OffsetId, _mainOff);
            f.MainRenderer.SetPropertyBlock(_mpb);
        }
        f.LeapRenderer.enabled = false;
        f.MainRenderer.enabled = true;
    }

    /// <summary>Self-test: the leap renderer's material values (shader defaults the probe compares against).</summary>
    public static string LeapMaterialInfo(Transform? root)
    {
        var f = ByRoot(root);
        if (f == null) return "frog not found";
        var m = f.LeapRenderer.sharedMaterial;
        if (m == null) return "no material";
        string P(string n) => m.HasProperty(n) ? m.GetFloat(n).ToString("0.###") : "-";
        return $"leap material '{m.name}' shader '{m.shader?.name}': _Frames {P("_Frames")}, _Framerate {P("_Framerate")}, _AnimationOffset {P("_AnimationOffset")}, _VertexCount {P("_VertexCount")}; main '{f.MainRenderer.sharedMaterial?.name}'";
    }

    // ---- for the self-test
    private static Frog? _traceFrog;
    private static readonly System.Text.StringBuilder Trace = new();

    /// <summary>Starts recording the next leap that begins (self-test).</summary>
    public static void TraceNextLeap()
    {
        _traceNext = true;
        _traceFrog = null;
        Trace.Clear();
    }

    private static bool _traceNext;

    public static string TakeTrace() => Trace.ToString();

    /// <summary>Self-test: metres the hop models moved while their clip showed them in the air / sitting.</summary>
    public static float MovedInAir, MovedSitting;

    /// <summary>Self-test: the frog whose root is `root`: clip state and where its model is drawn.</summary>
    public static bool Info(Transform? root, out float fps, out float baseFps, out float phase, out float leapU, out float leapFrame, out Vector3 model, out Vector3 hitbox, out Vector3 from, out Vector3 to)
    {
        fps = baseFps = phase = leapFrame = 0f;
        leapU = -1f;
        model = hitbox = from = to = Vector3.zero;
        if (root == null || root.WasCollected) return false;
        foreach (var f in Frogs.Values)
        {
            if (f.Root == null || f.Root.WasCollected || f.Root.Pointer != root.Pointer) continue;
            fps = f.Fps;
            baseFps = f.BaseFps;
            phase = f.Phase;
            leapU = f.Playing ? f.LeapU : f.Pending ? -0.5f : -1f;
            if (f.Playing)
            {
                leapFrame = ShownLeapFrame(f);
            }

            model = f.Playing ? f.LeapVisual.position : f.Visual.position;
            hitbox = f.Root.position;
            from = f.From;
            to = f.To;
            return true;
        }

        return false;
    }
    public static int Count => Frogs.Count;
    /// <summary>Times a model would have jumped over 0.3 m in one frame and slid instead (a teleport avoided).</summary>
    public static int Slides { get; private set; }
    public static int LeapsBegun { get; private set; }
    /// <summary>Times a frog's clip frame jumped (new offset) instead of playing on.</summary>
    public static int ClockJumps { get; private set; }

    /// <summary>Phase (0..1) of the first leap playing, or -1.</summary>
    public static float PlayingPhase()
    {
        foreach (var f in Frogs.Values)
            if (f.Playing) return f.LeapU;
        return -1f;
    }

    /// <summary>Leap phase (0..1) of the frog whose leap model is `leapVisual`, or -1 when it is not leaping.</summary>
    public static float PhaseOf(Transform? leapVisual)
    {
        if (leapVisual == null || leapVisual.WasCollected) return -1f;
        foreach (var f in Frogs.Values)
            if (f.LeapVisual != null && !f.LeapVisual.WasCollected && f.LeapVisual.Pointer == leapVisual.Pointer) return f.Playing ? f.LeapU : -1f;
        return -1f;
    }

    /// <summary>Model of the first frog whose leap is playing (self-test camera), or null.</summary>
    public static Transform? PlayingVisual()
    {
        foreach (var f in Frogs.Values)
            if (f.Playing && f.LeapVisual != null && !f.LeapVisual.WasCollected) return f.LeapVisual; // the model drawn while leaping
        return null;
    }

    /// <summary>Landing spot of the first frog whose leap is playing (self-test camera).</summary>
    public static Vector3? PlayingTarget()
    {
        foreach (var f in Frogs.Values)
            if (f.Playing) return f.To;
        return null;
    }

    public static bool AnyLeap()
    {
        foreach (var f in Frogs.Values) if (f.Playing || f.Pending) return true;
        return false;
    }

    /// <summary>Every live frog's model and root positions.</summary>
    public static void All(List<(IntPtr key, Vector3 model, Vector3 root)> into)
    {
        into.Clear();
        foreach (var kv in Frogs)
        {
            var f = kv.Value;
            if (f.Visual != null && !f.Visual.WasCollected && f.Root != null && !f.Root.WasCollected) into.Add((kv.Key, f.Visual.position, f.Root.position));
        }
    }

    /// <summary>The first live frog's model and root positions.</summary>
    public static bool First(out Vector3 model, out Vector3 root)
    {
        foreach (var f in Frogs.Values)
            if (f.Visual != null && !f.Visual.WasCollected && f.Root != null && !f.Root.WasCollected)
            {
                model = f.Visual.position;
                root = f.Root.position;
                return true;
            }

        model = root = Vector3.zero;
        return false;
    }

    public static void Clear()
    {
        Frogs.Clear();
        ById.Clear();
    }
}

/// <summary>The last second of a root's positions, by shader time.</summary>
internal sealed class RootTrack
{
    private const int Size = 512; // over a second even at 400 fps
    private readonly double[] _t = new double[Size];
    private readonly Vector3[] _p = new Vector3[Size];
    private int _head, _count;

    public void Clear() => _count = 0;

    public void Add(double t, Vector3 p)
    {
        if (_count > 0 && t <= _t[_head]) { _p[_head] = p; return; }
        _head = (_head + 1) % Size;
        _t[_head] = t;
        _p[_head] = p;
        if (_count < Size) _count++;
    }

    /// <summary>Position at time t (linear between samples, clamped to the oldest/newest).</summary>
    public Vector3 At(double t)
    {
        if (_count == 0) return Vector3.zero;
        int i = _head;
        if (t >= _t[i]) return _p[i];
        for (int n = 1; n < _count; n++)
        {
            int j = (i - 1 + Size) % Size;
            if (_t[j] <= t)
            {
                float k = (float)((t - _t[j]) / (_t[i] - _t[j]));
                return Vector3.Lerp(_p[j], _p[i], k);
            }

            i = j;
        }

        return _p[i];
    }
}
