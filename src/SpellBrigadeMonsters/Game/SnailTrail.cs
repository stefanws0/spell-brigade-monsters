namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The Shellsnail's trail: the game's own jellyfish damage trail (JellyfishDamageTrail, a plain local MonoBehaviour that
/// every peer runs for the vanilla jellyfish too, so co-op damage works the vanilla way), made on every peer when a
/// Shellsnail spawns, following the snail. Our trails use their own copy of the jellyfish config and their own segments
/// (not the jellyfish pool, which only exists on the jellyfish map), smaller and shorter-lived.
/// </summary>
[HarmonyPatch]
internal static class SnailTrail
{
    private static JellyfishDamageTrail? _trailPrefab;
    private static JellyfishStarterConfiguration? _config;
    private static bool _lookedUp;
    private static readonly Dictionary<IntPtr, JellyfishDamageTrail> TrailBySnail = new();
    private static readonly Dictionary<IntPtr, JellyfishDamageTrail> OurTrails = new();
    private static readonly Dictionary<IntPtr, JellyfishDamageTrailSegment> OurSegments = new();
    private static readonly Dictionary<IntPtr, (float born, JellyfishDamageTrail trail)> SegmentAge = new();
    private static readonly List<IntPtr> Expired = new();

    // ---- for the self-test
    public static int Placed { get; private set; }
    public static int Faded { get; private set; }
    public static int Trails => TrailBySnail.Count;

    /// <summary>Live segments (not destroyed) placed more than this many seconds ago.</summary>
    public static int LiveOlderThan(float seconds)
    {
        int n = 0;
        float now = Time.time;
        foreach (var kv in Born)
            if (now - kv.Value.born > seconds && kv.Value.seg != null && !kv.Value.seg.WasCollected) n++;
        return n;
    }

    private static readonly Dictionary<IntPtr, (float born, JellyfishDamageTrailSegment seg)> Born = new();

    private static bool LookUp()
    {
        if (_lookedUp) return _trailPrefab != null;
        var nm = NetworkManager.Singleton;
        var lists = nm != null ? nm.NetworkConfig?.Prefabs?.NetworkPrefabsLists : null;
        if (lists == null) return false;
        _lookedUp = true;
        foreach (var list in lists)
        {
            if (list?.List == null) continue;
            foreach (var p in list.List)
            {
                var jelly = p?.Prefab != null ? p.Prefab.GetComponent<JellyfishEventEnemyController>() : null;
                if (jelly == null || jelly.damageTrailPrefab == null) continue;
                _trailPrefab = jelly.damageTrailPrefab;
                var src = jelly.config != null ? jelly.config : _trailPrefab.config;
                if (src != null)
                {
                    _config = UnityEngine.Object.Instantiate(src); // our own copy: the jellyfish keep theirs
                    _config.name = "Shellsnail trail config";
                    UnityEngine.Object.DontDestroyOnLoad(_config);
                    _config.hideFlags = HideFlags.HideAndDontSave;
                    _config.SegmentSpawnDistance = Mathf.Max(0.3f, src.SegmentSpawnDistance * ModConfig.TrailSize.Value);
                }

                ModLog.Info($"Snail trail: using the jellyfish trail from {p.Prefab.name} (damage {_trailPrefab.damage:0.#} per {_trailPrefab.delayBetweenDamageTicks:0.##} s, " +
                            $"segment every {(src != null ? src.SegmentSpawnDistance : 0f):0.##} m, segment prefab {(src?.JellyfishDamageTrailSegmentPrefab != null ? "found" : "MISSING")}).");
                return true;
            }
        }

        ModLog.Error("Snail trail: no jellyfish trail among the game's network prefabs; the Shellsnail has no trail.");
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            if (!ModConfig.TrailEnabled.Value) return;
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null || (int)enemy.enemyType != Monsters.Shellsnail.EnemyType || !LookUp() || _config?.JellyfishDamageTrailSegmentPrefab == null) return;
            EnsurePool(enemy.enemyDifficultyParameters != null ? enemy.enemyDifficultyParameters.runData : null);
            var snail = __instance.transform;
            var trail = UnityEngine.Object.Instantiate(_trailPrefab!, snail.position, Quaternion.identity);
            trail.name = "Shellsnail_Trail";
            OurTrails[trail.Pointer] = trail;
            trail.config = _config;
            trail.damage = _trailPrefab!.damage * ModConfig.TrailDamageMultiplier.Value;
            trail.despawnDelay = ModConfig.TrailSeconds.Value;
            if (enemy.enemyDifficultyParameters != null) trail.Construct(enemy.enemyDifficultyParameters);
            var no = __instance.GetComponent<NetworkObject>();
            trail.Initialize(snail, no != null ? no.NetworkObjectId : 0UL);
            TrailBySnail[__instance.Pointer] = trail;
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("trail-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance)
    {
        if (!TrailBySnail.TryGetValue(__instance.Pointer, out var trail)) return;
        TrailBySnail.Remove(__instance.Pointer);
        try
        {
            if (trail != null && !trail.WasCollected) trail.StartDespawn();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("trail-despawn", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>Our trails make their own segments: the jellyfish pool only exists on the jellyfish map.</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(JellyfishDamageTrail), nameof(JellyfishDamageTrail.GetSegmentInstance))]
    private static bool OwnSegment(JellyfishDamageTrail __instance, ref JellyfishDamageTrailSegment __result)
    {
        if (!OurTrails.ContainsKey(__instance.Pointer)) return true;
        var seg = UnityEngine.Object.Instantiate(_config!.JellyfishDamageTrailSegmentPrefab);
        seg.name = "Shellsnail_TrailSegment";
        float k = ModConfig.TrailSize.Value;
        seg.randomScale = seg.randomScale * k;
        seg.randomPositionOffset = seg.randomPositionOffset * k;
        OurSegments[seg.Pointer] = seg;
        SegmentAge[seg.Pointer] = (Time.time, __instance);
        Placed++;
        if (KitSelfTest.Active) Born[seg.Pointer] = (Time.time, seg);
        ModLog.InfoOnce("trail-seg", $"Snail trail: first segment placed (lasts {ModConfig.TrailSeconds.Value:0.#} s, size x{k:0.##}).");
        SlimeDecal(seg);
        __result = seg;
        return false;
    }

    /// <summary>
    /// The trail as a hazard you read at a glance: our own glossy slime puddle under each bit (the jellyfish bit's own
    /// look barely shows on land maps), about as wide as the snail, with a brighter rim, fading out over its last 0.5 s.
    /// </summary>
    private static void SlimeDecal(JellyfishDamageTrailSegment seg)
    {
        var t = seg.transform;
        var last = t.position;
        float width = Mathf.Max(0.6f, 1.25f * ModConfig.Shellsnail.VisualScale.Value) * UnityEngine.Random.Range(0.85f, 1.1f);
        Fx.Spawn("Shellsnail_Slime", Fx.Transparent("slime", Fx.SlimeTex), t.position, new Color(0.88f, 0.3f, 0.78f, 0.62f),
            ModConfig.TrailSeconds.Value, width * 0.8f, width, fadeIn: 0.12f, fadeOut: 0.5f,
            follow: () =>
            {
                if (t != null && !t.WasCollected) last = t.position;
                return last;
            });
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(JellyfishDamageTrail), nameof(JellyfishDamageTrail.DamagePlayer))]
    private static void LogFirstHit(JellyfishDamageTrail __instance)
    {
        if (OurTrails.ContainsKey(__instance.Pointer)) ModLog.InfoOnce("trail-hit", "Snail trail: first damage tick on a player.");
    }

    /// <summary>If the trail hands our segment back to the jellyfish pool, destroy it instead.</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(JellyfishTrailSegmentPool), nameof(JellyfishTrailSegmentPool.Release))]
    private static bool KeepOwnSegmentsOutOfPool(JellyfishDamageTrailSegment segment)
    {
        if (segment == null || !OurSegments.Remove(segment.Pointer)) return true;
        UnityEngine.Object.Destroy(segment.gameObject);
        return false;
    }

    /// <summary>Off the jellyfish map there is no segment pool; the trail may still ask for it, so make an empty one.</summary>
    private static void EnsurePool(IRunData? runData)
    {
        try
        {
            if (Singleton<JellyfishTrailSegmentPool>.Instance != null) return;
            var go = new GameObject("SpellBrigadeMonsters_TrailSegmentPool");
            go.SetActive(false);
            var pool = go.AddComponent<JellyfishTrailSegmentPool>();
            pool.config = _config;
            // the pool's Awake reads the run data (the game injects it): without it Awake threw a
            // NullReferenceException half way through (every round until 30 Nov); the snail's own copy is the same one
            if (runData != null) pool.Construct(runData);
            else ModLog.WarnOnce("pool-rundata", "Snail trail: no run data for the segment pool; its setup may fail.");
            go.SetActive(true);
            ModLog.Info($"Snail trail: no jellyfish segment pool on this map; made one ({(Singleton<JellyfishTrailSegmentPool>.Instance != null ? "registered" : "not registered")}).");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("trail-pool", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>... and destroy them instead of returning them to that pool.</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(JellyfishDamageTrailSegment), nameof(JellyfishDamageTrailSegment.HandleDestroy))]
    private static bool DestroyOwnSegment(JellyfishDamageTrailSegment __instance)
    {
        if (!OurSegments.Remove(__instance.Pointer)) return true;
        UnityEngine.Object.Destroy(__instance.gameObject);
        return false;
    }

    /// <summary>
    /// The jellyfish trail keeps its segments while its jellyfish lives (despawnDelay only applies once the jellyfish is
    /// gone), so our snail trails retire each segment themselves after TrailSeconds: out of the trail's list, its damage
    /// entries cleared, then the game's own despawn animation (which ends in HandleDestroy, see DestroyOwnSegment).
    /// </summary>
    public static void Tick()
    {
        if (SegmentAge.Count == 0) return;
        float now = Time.time, life = ModConfig.TrailSeconds.Value;
        foreach (var kv in SegmentAge)
            if (now - kv.Value.born >= life) Expired.Add(kv.Key);
        foreach (var k in Expired)
        {
            var (_, trail) = SegmentAge[k];
            SegmentAge.Remove(k);
            if (!OurSegments.TryGetValue(k, out var seg) || seg == null || seg.WasCollected) continue;
            try
            {
                // no more damage from it: trigger off, out of the trail's list, its damage entries cleared
                if (seg.trigger != null) seg.trigger.enabled = false;
                if (trail != null && !trail.WasCollected)
                {
                    trail.Segments?.Remove(seg);
                    trail.ClearDamageSourceFromEntries(seg);
                }

                seg.DespawnAnimated();
                Faded++;
            }
            catch (Exception ex)
            {
                ModLog.ErrorThrottled("trail-expire", ex, now);
            }

            // whatever the despawn animation does, the segment is gone 2 s later
            UnityEngine.Object.Destroy(seg.gameObject, 2f);
        }

        if (Expired.Count > 0) ModLog.InfoOnce("trail-expire", $"Snail trail: first segment faded after {life:0.#} s.");
        Expired.Clear();
    }

    private static readonly List<IntPtr> Gone = new();

    /// <summary>Forget trails and segments that no longer exist (despawned, or destroyed with the scene).</summary>
    public static void Prune()
    {
        foreach (var kv in OurTrails) if (kv.Value == null || kv.Value.WasCollected) Gone.Add(kv.Key);
        foreach (var k in Gone) OurTrails.Remove(k);
        Gone.Clear();
        foreach (var kv in OurSegments) if (kv.Value == null || kv.Value.WasCollected) Gone.Add(kv.Key);
        foreach (var k in Gone) OurSegments.Remove(k);
        Gone.Clear();
        foreach (var kv in TrailBySnail) if (kv.Value == null || kv.Value.WasCollected) Gone.Add(kv.Key);
        foreach (var k in Gone) TrailBySnail.Remove(k);
        Gone.Clear();
    }

    /// <summary>Self-test: where one live trail bit is and what it draws (the bits were hard to see in captures).</summary>
    public static string DescribeOne()
    {
        foreach (var kv in Born)
        {
            var seg = kv.Value.seg;
            if (seg == null || seg.WasCollected || !seg.gameObject.activeInHierarchy) continue;
            var sb = new System.Text.StringBuilder();
            sb.Append($"bit at {seg.transform.position}, scale {seg.transform.lossyScale}, age {Time.time - kv.Value.born:0.0} s; renderers: ");
            foreach (var r in seg.GetComponentsInChildren<Renderer>(true))
                sb.Append($"{r.name} {r.GetIl2CppType().Name} {(r.enabled && r.gameObject.activeInHierarchy ? "on" : "OFF")} size {r.bounds.size} mat {(r.sharedMaterial != null ? r.sharedMaterial.name : "none")}; ");
            sb.Append(" | ").Append(MonsterFactory.Describe(seg.transform));
            return sb.ToString();
        }

        return "no live trail bit";
    }
}
