namespace SpellBrigadeMonsters.Game;

using System;
using System.Text;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using UnityEngine;

/// <summary>
/// The Spine Urchin's attack: the Spitter's own shooter (aiming, timing, damage, co-op sync are the game's) with a
/// fan of spines instead of one blob. Its projectile is our own copy of the Spitter's, built on every peer the same
/// way, with the blob's looks hidden and a spine made in code (a thin cone, magenta base and cream tip, from the
/// urchin's own palette) that flies point first.
/// </summary>
[HarmonyPatch]
internal static class UrchinSpines
{
    public const string SpineName = "Urchin_SpineProjectile";
    public const string SpineVisualName = "Urchin_SpineVisual";
    private static Mesh? _mesh;
    private static Material? _material;

    /// <summary>Self-test: spines fired (projectiles set up) and the last one's heading error (degrees).</summary>
    public static int Fired { get; private set; }
    public static float LastAimError { get; private set; } = -1f;

    /// <summary>Called by MonsterFactory on the Urchin's clone of the Spitter.</summary>
    public static void Setup(GameObject urchin, Transform holder)
    {
        var spawner = urchin.GetComponentInChildren<EnemyProjectileSpawner>(true);
        if (spawner == null)
        {
            ModLog.Error("Urchin: its Spitter clone has no projectile spawner; it will not shoot spines.");
            return;
        }

        ModLog.Info($"Urchin: Spitter shooter shoots {spawner.amountOfProjectiles} projectile(s), spread {spawner.spread}; now one cluster spike that splits into {ModConfig.UrchinShards.Value}.");
        spawner.amountOfProjectiles = 1;
        spawner.spread = 0f;
        var cfg = spawner.projectileConfig;
        if (cfg != null)
        {
            ModLog.Info($"Urchin: projectile speed {cfg.speed}, life {cfg.lifeTime} s, damage {cfg.damage}, radius {cfg.radius}.");
            // the shards: a little faster, short-lived, 60 % of the hit
            _shardConfig = new EnemyProjectileConfig
            {
                speed = cfg.speed * 1.3f, lifeTime = 1.3f, damage = cfg.damage * 0.6f, breakablePropDamage = cfg.breakablePropDamage * 0.6f, radius = cfg.radius * 0.75f,
            };
        }

        var blob = spawner.projectilePrefab;
        if (blob == null)
        {
            ModLog.Warn("Urchin: the Spitter has no projectile prefab; spines keep the game's look.");
            return;
        }

        ModLog.Info($"Urchin: the Spitter's projectile: {MonsterFactory.Describe(blob.transform)}");
        var spine = MakeSpine(blob, holder, SpineName, SpineVisualName, 0.81f); // Stefan 30 Nov: 10 % smaller than 0.9
        _spinePrefab = spine;
        _shardPrefab = MakeSpine(blob, holder, ShardName, ShardVisualName, 0.5f);
        spawner.projectilePrefab = spine;
        ModLog.Info($"Urchin: cluster spike and shard projectiles ready (material shader {SpineMaterial(null)?.shader?.name ?? "none"}).");
    }

    private static Mesh? _spike;
    private static Material? _spikeMat;
    private static bool _spikeTried;

    private static Mesh? SpikeModel()
    {
        if (_spikeTried) return _spike;
        _spikeTried = true;
        _spike = MonsterAssets.Obj("UrchinSpike.obj");
        if (_spike != null) ModLog.Info($"Urchin: spike model {_spike.vertexCount} vertices, {_spike.triangles.Length / 3} triangles.");
        return _spike;
    }

    /// <summary>The spike's painted texture on the same lit material as the old spine, with a little of its own
    /// colour as glow so the dark purple still reads on grass.</summary>
    private static Material? SpikeMaterial(Material? from)
    {
        if (_spikeMat != null) return _spikeMat;
        var tex = MonsterAssets.Png("UrchinSpike.png");
        var baseMat = SpineMaterial(from);
        if (tex == null || baseMat == null) return null;
        tex.wrapMode = TextureWrapMode.Repeat;
        _spikeMat = new Material(baseMat) { name = "UrchinSpike", hideFlags = HideFlags.HideAndDontSave };
        foreach (var prop in new[] { "_BaseMap", "_MainTex", "_BaseTexture" })
            if (_spikeMat.HasProperty(prop)) _spikeMat.SetTexture(prop, tex);
        if (_spikeMat.HasProperty("_EmissionMap"))
        {
            _spikeMat.SetTexture("_EmissionMap", tex);
            _spikeMat.SetColor("_EmissionColor", new Color(0.55f, 0.45f, 0.55f));
        }

        if (_spikeMat.HasProperty("_Smoothness")) _spikeMat.SetFloat("_Smoothness", 0.45f); // a glassy glint
        if (_spikeMat.HasProperty("_Cull")) _spikeMat.SetFloat("_Cull", 0f); // both sides: safe whatever the winding
        _spikeMat.EnableKeyword("_EMISSION");
        return _spikeMat;
    }

    private static Material? _shardMat;

    /// <summary>
    /// Shards are half the size, so the mother spike's warm glint and glowing tip hardly showed on them (Stefan 30 Nov:
    /// "doesn't have the yellow effects like on the teeth"). Same texture, a stronger golden glow from the tip.
    /// </summary>
    private static Material? ShardMaterial(Material? from)
    {
        if (_shardMat != null) return _shardMat;
        var spike = SpikeMaterial(from);
        if (spike == null) return null;
        _shardMat = new Material(spike) { name = "UrchinSpikeShard", hideFlags = HideFlags.HideAndDontSave };
        if (_shardMat.HasProperty("_EmissionColor")) _shardMat.SetColor("_EmissionColor", new Color(1.0f, 0.78f, 0.38f));
        if (_shardMat.HasProperty("_Smoothness")) _shardMat.SetFloat("_Smoothness", 0.6f);
        _shardMat.EnableKeyword("_EMISSION");
        return _shardMat;
    }

    public const string ShardName = "Urchin_SpineShard";
    public const string ShardVisualName = "Urchin_ShardVisual";
    private static GameObject? _shardPrefab, _spinePrefab;
    private static EnemyProjectileConfig? _shardConfig;

    /// <summary>A copy of the Spitter's projectile with its blob looks hidden and a spine visual (scaled) instead.</summary>
    private static GameObject MakeSpine(GameObject blob, Transform holder, string name, string visualName, float scale)
    {
        var spine = UnityEngine.Object.Instantiate(blob, holder);
        spine.name = name;
        Material? baseMat = null;
        foreach (var r in spine.GetComponentsInChildren<Renderer>(true))
        {
            if (baseMat == null && r.TryCast<MeshRenderer>() != null && r.sharedMaterial != null) baseMat = r.sharedMaterial;
            r.enabled = false; // the green blob, its glow and sparkles
        }

        var vis = new GameObject(visualName);
        vis.transform.SetParent(spine.transform, false);
        vis.layer = spine.layer;
        var model = SpikeModel();
        // Stefan's Meshy spike (1 m, tip +Z), drawn a little slimmer and longer so it reads as a spine in flight
        vis.transform.localScale = model != null ? new Vector3(0.8f * scale, 0.8f * scale, 1.3f * scale) : new Vector3(scale * 1.6f, scale * 1.6f, scale * 1.6f);
        vis.AddComponent<MeshFilter>().sharedMesh = model ?? SpineMesh();
        var mr = vis.AddComponent<MeshRenderer>();
        bool shard = visualName == ShardVisualName;
        mr.sharedMaterial = model != null ? (shard ? ShardMaterial(baseMat) : SpikeMaterial(baseMat)) ?? SpineMaterial(baseMat) : SpineMaterial(baseMat);
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        AddTrail(vis, scale);
        return spine;
    }

    // ---- the split: every peer runs it the same way from the same shot (the game spawns enemy projectiles locally on
    // every peer from a synced shot time), so the shards match without any network traffic of their own

    private sealed class Flight
    {
        public EnemyProjectile P = null!;
        public Transform Vis = null!;
        public Vector3 Dir;
        public float Born;
        public Vector3 Start;
        public IntPtr Destroy0; // the destroy coroutine it already had when set up (a pooled projectile keeps an old one)
        public HealthContainer? Owner;        // its urchin, as it was when it shot
        public EnemyProjectileConfig? Config; // its own speed / life / damage
        public EnemyDifficultyParameters? Diff;
        public int OwnerId;
        public Vector3 LastPos;
        public IntPtr Ptr;
    }

    private static bool OwnerDead(HealthContainer? hc) =>
        hc == null || hc.WasCollected || !hc.gameObject.activeInHierarchy || hc.CurrentHealth <= 0f;

    /// <summary>
    /// A living enemy whose health and dark handler can stand in as a projectile's owner once its urchin is gone (the
    /// game's projectile code reads its owner every frame; round 22 threw thousands of times without one).
    /// </summary>
    private static (HealthContainer hc, DarkEffectHandler dark)? StandIn()
    {
        foreach (var sp in UnityEngine.Object.FindObjectsOfType<EnemyProjectileSpawner>())
        {
            if (sp == null || sp.darkEffectHandler == null) continue;
            var hc = sp.GetComponent<HealthContainer>();
            if (!OwnerDead(hc)) return (hc!, sp.darkEffectHandler);
        }

        foreach (var hc in UnityEngine.Object.FindObjectsOfType<EnemyHealthContainer>())
        {
            if (OwnerDead(hc)) continue;
            var dark = hc.GetComponent<DarkEffectHandler>() ?? hc.GetComponentInChildren<DarkEffectHandler>();
            if (dark != null) return (hc, dark);
        }

        return null;
    }

    public static int Revived { get; private set; }
    public static int EarlySplits { get; private set; }

    private static readonly System.Collections.Generic.List<Vector3> PlayerSpots = new();
    private static float _playersAt = -10f;

    private static bool NearPlayer(Vector3 at, float range)
    {
        if (Time.time - _playersAt > 0.1f)
        {
            _playersAt = Time.time;
            PlayerSpots.Clear();
            var players = GameplayPlayerManager.Instance != null ? GameplayPlayerManager.Instance.AlivePlayers : null;
            if (players != null)
                foreach (var pl in players)
                    if (pl != null) PlayerSpots.Add(pl.transform.position);
        }

        foreach (var pp in PlayerSpots)
        {
            var d = pp - at;
            d.y = 0f;
            if (d.sqrMagnitude < range * range) return true;
        }

        return false;
    }
    /// <summary>Self-test: log every stop and hit while set.</summary>
    public static bool Verbose;
    private static Flight? _reviving;

    /// <summary>
    /// Its urchin died and the game took the spike with it (round 29/32: destroyed 0.1 s after the kill, Stefan: "the
    /// projectile shouldn't disappear when the mob dies"): a new spike carries on from where it was, same way, same
    /// split time, owned by a living stand-in.
    /// </summary>
    private static bool Revive(Flight f)
    {
        if (_spinePrefab == null || f.Config == null || f.Diff == null) return false;
        var standIn = StandIn();
        if (standIn == null) return false;
        var (hc, dark) = standIn.Value;
        var go = UnityEngine.Object.Instantiate(_spinePrefab, f.LastPos, Quaternion.LookRotation(f.Dir, Vector3.up));
        go.name = SpineName;
        go.SetActive(true);
        var p = go.GetComponent<EnemyProjectile>();
        if (p == null)
        {
            UnityEngine.Object.Destroy(go);
            return false;
        }

        _reviving = f;
        try
        {
            p.Construct(f.Diff);
            p.Setup(f.Config, f.Dir, hc, dark, f.OwnerId);
        }
        finally
        {
            _reviving = null;
        }

        Live.Add((go, Time.time + f.Config.lifeTime + 1f));
        Revived++;
        if (Revived <= 2) ModLog.Info($"Urchin: its urchin died and the game removed the spike; it carries on (owner now {hc.name}).");
        return true;
    }

    private static IntPtr DestroyPtr(EnemyProjectile p) => p.destroyCoroutine != null ? p.destroyCoroutine.Pointer : IntPtr.Zero;
    private static bool _loggedDestroy0, _loggedParent;

    private static readonly System.Collections.Generic.List<Flight> Flights = new();

    /// <summary>Self-test: cluster spikes split, and shards spawned.</summary>
    public static int Splits { get; private set; }
    public static int Dropped { get; private set; } // spikes that hit something (or vanished) before they could split
    public static int Shards { get; private set; }

    // shards past their life (+1 s) are removed by us if the game's own code did not (an owner lost mid-flight)
    private static readonly System.Collections.Generic.List<(GameObject go, float until)> Live = new();

    public static void Tick()
    {
        if (Live.Count > 0)
        {
            float t = Time.time;
            for (int j = Live.Count - 1; j >= 0; j--)
            {
                var (go, until) = Live[j];
                if (go == null || go.WasCollected) Live.RemoveAt(j);
                else if (t > until)
                {
                    UnityEngine.Object.Destroy(go);
                    Live.RemoveAt(j);
                }
            }
        }

        if (Flights.Count == 0) return;
        float now = Time.time, after = ModConfig.UrchinSplitAfter.Value;
        for (int i = Flights.Count - 1; i >= 0; i--)
        {
            var f = Flights[i];
            try
            {
                if (f.P != null && !f.P.WasCollected && now - f.Born < 0.1f) f.Destroy0 = DestroyPtr(f.P); // a life timer started just after set-up
                bool lost = f.P == null || f.P.WasCollected || !f.P.gameObject.activeInHierarchy;
                if (!lost) f.LastPos = f.P!.transform.position;
                else if (!Hit.Contains(f.Ptr) && OwnerDead(f.Owner) && now - f.Born < after)
                {
                    Flights.RemoveAt(i);
                    Hit.Remove(f.Ptr);
                    if (!Revive(f)) Dropped++;
                    continue;
                }

                if (f.P == null || f.P.WasCollected || !f.P.gameObject.activeInHierarchy || (DestroyPtr(f.P) != IntPtr.Zero && DestroyPtr(f.P) != f.Destroy0))
                {
                    Flights.RemoveAt(i); // it hit something (or ran out) before splitting
                    Dropped++;
                    if (Dropped <= 8 || Verbose)
                    {
                        // round 26: 5 of 6 spikes stopped before splitting with nothing in their way; say why
                        string why = f.P == null || f.P.WasCollected ? "destroyed" : !f.P.gameObject.activeInHierarchy ? "switched off (back in the pool)" : "fast-destroy started (a hit)";
                        string where = f.P != null && !f.P.WasCollected ? f.P.transform.position.ToString() : "?";
                        string near = "";
                        if (f.P != null && !f.P.WasCollected)
                        {
                            var hits = Physics.OverlapSphere(f.P.transform.position, 1.2f, Physics.AllLayers, QueryTriggerInteraction.Collide);
                            var names = new System.Collections.Generic.List<string>();
                            foreach (var h in hits) if (h != null && names.Count < 6 && h.transform.root != f.P.transform.root) names.Add(h.transform.root.name + "/" + h.name);
                            near = string.Join(", ", names);
                        }
                        ModLog.Info($"Urchin: spike stopped before splitting ({why}) after {now - f.Born:0.00} s at {where}, {Vector3.Distance(f.Start, f.P != null && !f.P.WasCollected ? f.P.transform.position : f.Start):0.0} m from where it was fired; near: {near}");
                    }
                    continue;
                }

                float age = now - f.Born;
                // the tell: it spins up and swells over its flight, so the pop is expected
                float k = Mathf.Clamp01(age / after);
                f.Vis.rotation = Quaternion.LookRotation(f.Dir, Vector3.up) * Quaternion.Euler(0f, 0f, age * (360f + 900f * k));
                // it also bursts early when it is about to reach a player (round 36: at close range nearly every spike
                // hit the wizard before its split time, so the cluster was never seen); shards then fan out at them
                if (age < after && !(age >= 0.1f && NearPlayer(f.LastPos, 2.0f))) continue;
                Flights.RemoveAt(i);
                if (age < after) EarlySplits++;
                Split(f);
            }
            catch (Exception ex)
            {
                if (i < Flights.Count && Flights[i] == f) Flights.RemoveAt(i); // Split itself may have thrown after the removal
                ModLog.ErrorThrottled("spine-split", ex, Time.realtimeSinceStartup);
            }
        }
    }

    private static void Split(Flight f)
    {
        if (_shardPrefab == null || _shardConfig == null) return;
        var at = f.P.transform.position;
        var owner = f.P.healthContainer;
        // Stefan 30 Nov: spikes must keep flying (and split) after their urchin dies. A dead urchin is pooled, not
        // destroyed, so its parts are still there to hand to the shards; only a destroyed one (scene change) is not
        var spawner = owner != null && !owner.WasCollected ? owner.GetComponent<EnemyProjectileSpawner>() : null;
        var dark = spawner != null && !spawner.WasCollected ? spawner.darkEffectHandler : null;
        if (OwnerDead(owner) || dark == null)
        {
            // its urchin is dead: the shards get a living stand-in owner (see StandIn)
            var standIn = StandIn();
            if (standIn != null)
            {
                owner = standIn.Value.hc;
                dark = standIn.Value.dark;
                spawner ??= owner.GetComponent<EnemyProjectileSpawner>();
            }
        }
        var diff = f.P.enemyDifficultyParameters;
        Allow.Add(f.P.Pointer);
        f.P.StartFastDestroy();
        Splits++;
        // the urchin object is destroyed: the game's projectile code needs its owner every frame (round 22: shards
        // without one threw in EnemyProjectile.Update thousands of times), so the spike just pops
        if (owner == null || owner.WasCollected || dark == null || dark.WasCollected || diff == null)
        {
            ModLog.InfoOnce("urchin-split-orphan", "Urchin: a cluster spike outlived its urchin; it pops without shards.");
            return;
        }
        int n = ModConfig.UrchinShards.Value;
        var flat = f.Dir;
        flat.y = 0f;
        if (flat.sqrMagnitude < 1e-6f) flat = Vector3.forward;
        flat.Normalize();
        for (int i = 0; i < n; i++)
        {
            var dir = Quaternion.Euler(0f, 360f * i / n, 0f) * flat; // a ring, one shard straight on
            // started a little out along its way, so the shards do not overlap each other (or the popping spike)
            // and count it as a hit (round 22: one shard of six left)
            var go = UnityEngine.Object.Instantiate(_shardPrefab, at + dir * 0.75f, Quaternion.LookRotation(dir, Vector3.up));
            go.name = ShardName;
            go.SetActive(true);
            var p = go.GetComponent<EnemyProjectile>();
            if (p == null)
            {
                UnityEngine.Object.Destroy(go);
                continue;
            }

            p.Construct(diff);
            p.Setup(_shardConfig, dir, owner!, dark, f.P.OwnerId);
            Shards++;
            Live.Add((go, Time.time + _shardConfig.lifeTime + 1f));
        }

        Fx.Spawn("Urchin_SplitPop", Fx.Transparent("ring", Fx.RingTex), new Vector3(at.x, at.y - 0.6f, at.z), new Color(1f, 0.45f, 0.8f, 1f), 0.3f, 0.5f, 2.6f, fadeIn: 0.02f, fadeOut: 0.18f);
        ModLog.InfoOnce("urchin-split", $"Urchin: first cluster spike split into {n} at {at}.");
    }

    // No wind-up hook on NullProjectileShooterAnimationPlayer: its StartTelegraph / GetShootTelegraphDuration are
    // tiny native methods the IL2CPP build shares with unrelated code (identical-code folding), so a patch there runs
    // for other classes too and crashed the game at load (round 10). Instead each volley gets a recoil puff, driven
    // from the spine projectile's own setup below.
    private static readonly System.Collections.Generic.Dictionary<IntPtr, float> LastPuff = new();

    private static void Recoil(Vector3 at)
    {
        var vis = Upright.Nearest(Monsters.Urchin.Name, at, 2.5f);
        if (vis == null) return;
        float now = Time.time;
        if (LastPuff.TryGetValue(vis.Pointer, out var t) && now - t < 0.35f) return; // once per volley
        LastPuff[vis.Pointer] = now;
        if (LastPuff.Count > 256) LastPuff.Clear();
        float k = ModConfig.Urchin.VisualScale.Value;
        Fx.Pulse(vis, new Vector3(k, k, k), 0.18f, 0.32f, 0.12f); // quick bristle-puff as the spines leave
        WindUps++;
        ModLog.InfoOnce("urchin-windup", "Urchin: first recoil puff on a volley.");
    }

    public static int WindUps { get; private set; }

    // ---- spikes outlive their urchin: the game ends an enemy's projectiles when the enemy dies (Stefan saw the
    // spike vanish); ours fly on until they hit something, split, or run out of life
    private static readonly System.Collections.Generic.Dictionary<IntPtr, (float born, float life)> Ours = new();
    private static readonly System.Collections.Generic.HashSet<IntPtr> Hit = new();
    private static readonly System.Collections.Generic.HashSet<IntPtr> Allow = new();
    public static int KeptAfterDeath { get; private set; }

    private static void Prune()
    {
        float now = Time.time;
        var old = new System.Collections.Generic.List<IntPtr>();
        foreach (var kv in Ours) if (now - kv.Value.born > kv.Value.life + 5f) old.Add(kv.Key);
        foreach (var k in old) { Ours.Remove(k); Hit.Remove(k); Allow.Remove(k); }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyProjectile), nameof(EnemyProjectile.HandleHit))]
    private static void MarkHit(EnemyProjectile __instance, SpellTarget target)
    {
        if (!Ours.TryGetValue(__instance.Pointer, out var info)) return;
        Hit.Add(__instance.Pointer);
        if (_hitLogs++ < 10 || Verbose)
        {
            string what = target != null && !target.WasCollected ? $"{target.transform.root.name} ({target.spellTargetType})" : "no target (an obstacle or the floor)";
            ModLog.Info($"Urchin: a {(__instance.transform.Find(ShardVisualName) != null ? "shard" : "cluster spike")} hit {what} after {Time.time - info.born:0.00} s.");
        }
    }

    private static int _hitLogs;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyProjectile), nameof(EnemyProjectile.StartFastDestroy))]
    private static bool KeepFast(EnemyProjectile __instance) => Keep(__instance, "fast");

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyProjectile), nameof(EnemyProjectile.StartSlowDestroy))]
    private static bool KeepSlow(EnemyProjectile __instance) => Keep(__instance, "slow");

    /// <summary>False (skip the game's destroy) only for our spike or shard, mid-life, not hit, whose urchin is dead.</summary>
    private static bool Keep(EnemyProjectile p, string kind)
    {
        try
        {
            var key = p.Pointer;
            if (!Ours.TryGetValue(key, out var info)) return true;
            if (Allow.Remove(key) || Hit.Contains(key)) return true;
            if (Time.time - info.born >= info.life - 0.05f) return true; // its own life is over
            var owner = p.healthContainer;
            bool ownerAlive = owner != null && !owner.WasCollected && owner.gameObject.activeInHierarchy && owner.CurrentHealth > 0f;
            if (ownerAlive) return true; // some other reason of the game's
            KeptAfterDeath++;
            if (KeptAfterDeath <= 2) ModLog.Info($"Urchin: its urchin died; a {(p.transform.Find(ShardVisualName) != null ? "shard" : "cluster spike")} keeps flying (game's {kind} destroy skipped).");
            return false;
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spike-keep", ex, Time.realtimeSinceStartup);
            return true;
        }
    }

    /// <summary>Point the spine along its flight on every peer (the projectile itself does not turn).</summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyProjectile), nameof(EnemyProjectile.SetupInternal))]
    private static void Aim(EnemyProjectile __instance, EnemyProjectileConfig config, Vector3 direction)
    {
        try
        {
            var vis = __instance.transform.Find(SpineVisualName) ?? __instance.transform.Find(ShardVisualName);
            if (vis == null) return;
            Ours[__instance.Pointer] = (Time.time, config != null ? config.lifeTime : 6f);
            // round 29: a spike in flight was destroyed 0.11 s after its urchin was killed: the game's spawner keeps
            // its projectiles under the enemy, so they go with it. Ours fly free in the scene
            var parent = __instance.transform.parent;
            if (parent != null)
            {
                if (!_loggedParent)
                {
                    _loggedParent = true;
                    ModLog.Info($"Urchin: the game spawns the spike under '{parent.name}' (root '{parent.root.name}'); it is moved out so it outlives its urchin.");
                }

                __instance.transform.SetParent(null, true);
            }
            Hit.Remove(__instance.Pointer);
            if (Ours.Count > 512) Prune();
            var d = direction;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return;
            vis.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
            var trail = vis.GetComponent<TrailRenderer>();
            if (trail != null) trail.Clear(); // a reused projectile must not streak from where it was
            Fired++;
            LastAimError = Vector3.Angle(vis.forward, d);
            if (vis.name == SpineVisualName)
            {
                var rv = _reviving;
                if (rv == null) Recoil(__instance.transform.position);
                // round 24: only 1 of 26 spikes split. A projectile already carries a destroy coroutine when set up
                // (its life timer, or a stale one from the pool), so "has a destroy coroutine" did not mean "hit
                // something": only a new one does
                Flights.RemoveAll(x => x.P == null || x.P.WasCollected || x.P.Pointer == __instance.Pointer);
                var d0 = DestroyPtr(__instance);
                if (!_loggedDestroy0)
                {
                    _loggedDestroy0 = true;
                    ModLog.Info($"Urchin: a new cluster spike {(d0 != IntPtr.Zero ? "already has" : "has no")} destroy coroutine when set up.");
                }

                Flights.Add(new Flight
                {
                    P = __instance, Vis = vis, Dir = d.normalized, Born = rv != null ? rv.Born : Time.time, Destroy0 = d0,
                    Start = rv != null ? rv.Start : __instance.transform.position, Owner = rv != null ? rv.Owner : __instance.healthContainer,
                    Config = config, Diff = __instance.enemyDifficultyParameters, OwnerId = __instance.OwnerId,
                    LastPos = __instance.transform.position, Ptr = __instance.Pointer,
                });
            }
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spine-aim", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>A short glowing streak behind each spine so a fan of them reads from the high camera.</summary>
    private static void AddTrail(GameObject vis, float scale)
    {
        var mat = Fx.SpriteMaterial(); // the sprite shader takes vertex colours and renders in this build
        if (mat == null) return;
        var tr = vis.AddComponent<TrailRenderer>();
        tr.sharedMaterial = mat;
        tr.time = 0.3f;
        tr.minVertexDistance = 0.05f;
        tr.widthMultiplier = 0.2f * scale;
        tr.startColor = new Color(0.9f, 0.4f, 0.9f, 0.85f);
        tr.endColor = new Color(0.9f, 0.3f, 0.7f, 0f);
        tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        tr.receiveShadows = false;
    }

    /// <summary>A six-sided cone along +Z: 0.65 m long, 0.16 m thick at the base, tip in front, base a little behind
    /// the projectile's centre. UV v runs 0 (base) to 1 (tip).</summary>
    private static Mesh SpineMesh()
    {
        if (_mesh != null) return _mesh;
        const int sides = 6;
        const float length = 0.9f, radius = 0.11f, back = -0.38f;
        var verts = new Vector3[sides * 2 + 2];
        var uvs = new Vector2[verts.Length];
        var tris = new int[sides * 6];
        for (int i = 0; i < sides; i++)
        {
            float a = i * Mathf.PI * 2f / sides;
            var ring = new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, back);
            verts[i] = ring; // side ring (own copies so the cone's flanks shade flat)
            uvs[i] = new Vector2(i / (float)sides, 0f);
            verts[sides + i] = ring; // cap ring
            uvs[sides + i] = new Vector2(0.5f, 0f);
        }

        int tip = sides * 2, cap = tip + 1;
        verts[tip] = new Vector3(0f, 0f, back + length);
        uvs[tip] = new Vector2(0.5f, 1f);
        verts[cap] = new Vector3(0f, 0f, back);
        uvs[cap] = new Vector2(0.5f, 0f);
        int k = 0;
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            tris[k++] = i; tris[k++] = j; tris[k++] = tip;               // flank
            tris[k++] = sides + j; tris[k++] = sides + i; tris[k++] = cap; // base cap
        }

        _mesh = new Mesh { name = "UrchinSpine" };
        _mesh.vertices = verts;
        _mesh.uv = uvs;
        _mesh.triangles = tris;
        _mesh.RecalculateNormals();
        _mesh.RecalculateBounds();
        UnityEngine.Object.DontDestroyOnLoad(_mesh);
        return _mesh;
    }

    private static Material SpineMaterial(Material? from)
    {
        if (_material != null) return _material;
        // magenta-red base -> dusty purple -> cream tip (the urchin's spine colours)
        var tex = new Texture2D(1, 16, TextureFormat.RGBA32, false) { name = "UrchinSpineGradient", wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < 16; y++)
        {
            float v = y / 15f;
            var c = v < 0.6f ? Color.Lerp(new Color(0.62f, 0.2f, 0.34f), new Color(0.82f, 0.36f, 0.48f), v / 0.6f)
                             : Color.Lerp(new Color(0.82f, 0.36f, 0.48f), new Color(1f, 0.92f, 0.72f), (v - 0.6f) / 0.4f);
            tex.SetPixel(0, y, c);
        }

        tex.Apply(false, true);
        UnityEngine.Object.DontDestroyOnLoad(tex);
        Shader? shader = from != null ? from.shader : null;
        foreach (var name in new[] { "Universal Render Pipeline/Lit", "Universal Render Pipeline/Simple Lit", "Shader Graphs/Base", "Universal Render Pipeline/Unlit" })
        {
            var s = Shader.Find(name);
            if (s != null)
            {
                shader = s;
                break;
            }
        }

        _material = shader != null ? new Material(shader) : new Material(from!);
        _material.name = "UrchinSpine";
        foreach (var prop in new[] { "_BaseMap", "_MainTex", "_BaseTexture" })
            if (_material.HasProperty(prop)) _material.SetTexture(prop, tex);
        foreach (var prop in new[] { "_BaseColor", "_Color" })
            if (_material.HasProperty(prop)) _material.SetColor(prop, Color.white);
        if (_material.HasProperty("_Smoothness")) _material.SetFloat("_Smoothness", 0.1f);
        // a faint glow of its own colours so it reads against the grass from the game's high camera
        if (_material.HasProperty("_EmissionMap") && _material.HasProperty("_EmissionColor"))
        {
            _material.EnableKeyword("_EMISSION");
            _material.SetTexture("_EmissionMap", tex);
            _material.SetColor("_EmissionColor", new Color(0.35f, 0.35f, 0.35f));
        }
        UnityEngine.Object.DontDestroyOnLoad(_material);
        return _material;
    }

    /// <summary>Self-test: spines in flight right now.</summary>
    public static int InFlight()
    {
        int n = 0;
        foreach (var p in UnityEngine.Object.FindObjectsOfType<EnemyProjectile>())
            if (p != null && (p.transform.Find(SpineVisualName) != null || p.transform.Find(ShardVisualName) != null)) n++;
        return n;
    }
}
