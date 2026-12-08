namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Stefan 1 Dec: "make the poison dude explode on close range, like the suicide bomber and the poison one". The host
/// watches its Sporecaps; one that gets within BurstTriggerRange of a player stops, and every player sees it swell and
/// flash for the exploding tick's wind-up with the game's own danger circle under it; then every peer sets off the
/// exploding tick's blast there (the way the tick does it: each peer spawns the explosion) and the host kills it with
/// deathByExplosion, so its spore cloud spawns as usual. Killed during the wind-up, it only leaves the cloud.
/// </summary>
[HarmonyPatch]
internal static class SporecapBurst
{
    public const string Prefix = "SBM-Burst1";

    private sealed class Cap
    {
        public EnemyNavigationController Nav = null!;
        public EnemyHealthContainer? Health;
        public Transform? Visual;
        public Vector3 BaseScale;
        public bool Winding;
        public float Start, End;
        public bool Locked, Done;
        public bool DeathSeen;
        public GameObject NavGo = null!;
    }

    private static readonly Dictionary<ulong, Cap> Caps = new();
    private static readonly List<ulong> Gone = new();

    // the exploding tick's blast (found once)
    private static GameObject? _blast;
    private static float _radius = 2.5f, _damage = 30f, _windup = 0.8f;
    private static bool _searched;

    public static int Bursts { get; private set; }
    public static int WindUps { get; private set; }
    public static int Cancelled { get; private set; }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null || (int)enemy.enemyType != Monsters.Sporecap.EnemyType) return;
            var vis = enemy.visualsRoot != null ? enemy.visualsRoot.Find(Monsters.Sporecap.Name + "_Visual") : null;
            Caps[__instance.NetworkObjectId] = new Cap
            {
                Nav = __instance, NavGo = __instance.gameObject, Health = __instance.GetComponent<EnemyHealthContainer>(), Visual = vis,
                BaseScale = vis != null ? vis.localScale : Vector3.one,
            };
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("burst-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance)
    {
        if (!Caps.TryGetValue(__instance.NetworkObjectId, out var c) || c.Nav.Pointer != __instance.Pointer) return;
        SporeCloud.Expect();
        Restore(c);
        Caps.Remove(__instance.NetworkObjectId);
    }

    private static void Find()
    {
        if (_blast != null && !_blast.WasCollected) return;
        if (_searched && Time.frameCount % 600 != 0) return;
        _searched = true;
        try
        {
            var lists = NetworkManager.Singleton?.NetworkConfig?.Prefabs?.NetworkPrefabsLists;
            if (lists == null) return;
            foreach (var list in lists)
            {
                if (list?.List == null) continue;
                foreach (var p in list.List)
                {
                    var e = p?.Prefab != null ? p.Prefab.GetComponent<Enemy>() : null;
                    if (e == null || e.enemyType != EnemyType.ExplodingTick) continue;
                    var x = p!.Prefab.GetComponentInChildren<EnemyExplodeOnDeath>(true);
                    if (x == null || x.explosionPrefab == null) continue;
                    _blast = x.explosionPrefab;
                    if (x.explosionRadius > 0.1f) _radius = x.explosionRadius;
                    if (x.explosionDamageOnPlayers > 0f) _damage = x.explosionDamageOnPlayers;
                    if (x.anticipationDurationBeforeExplosion > 0.2f) _windup = Mathf.Clamp(x.anticipationDurationBeforeExplosion, 0.5f, 1.5f);
                    ModLog.Info($"Sporecap burst: the exploding tick's blast '{_blast.name}', radius {_radius:0.0} m, {_damage:0} damage on players, wind-up {_windup:0.00} s.");
                    return;
                }
            }

            ModLog.WarnOnce("burst-blast", "Sporecap burst: the exploding tick's blast was not found; Sporecaps do not burst.");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("burst-find", ex, Time.realtimeSinceStartup);
        }
    }

    public static void Tick()
    {
        if (Caps.Count == 0) return;
        float now = Time.time;
        var nm = NetworkManager.Singleton;
        bool host = nm != null && nm.IsServer;
        if (host && ModConfig.BurstEnabled.Value) Find();
        foreach (var kv in Caps)
        {
            var c = kv.Value;
            if (c.Nav == null || c.Nav.WasCollected)
            {
                Gone.Add(kv.Key);
                SporeCloud.Expect();
                continue;
            }

            try
            {
                bool dead = !c.NavGo.activeInHierarchy || (c.Health != null && !c.Health.WasCollected && c.Health.CurrentHealth <= 0f);
                if (dead && !c.DeathSeen)
                {
                    c.DeathSeen = true;
                    SporeCloud.Expect(); // its cloud appears now: look for it right away
                }

                if (c.Winding)
                {
                    if (dead)
                    {
                        // killed during the wind-up: only its cloud (the reward for killing it first)
                        c.Winding = false;
                        Cancelled++;
                        Restore(c);
                        continue;
                    }

                    Swell(c, now);
                    if (now >= c.End) Blow(c, kv.Key, host);
                    continue;
                }

                if (!host || dead || c.Done || !ModConfig.BurstEnabled.Value || _blast == null || Time.timeScale <= 0f) continue;
                if (NearestPlayer(c.Nav.transform.position) > ModConfig.BurstTriggerRange.Value) continue;
                var at = c.Nav.transform.position;
                LeapNet.Broadcast(string.Join(";", Prefix, kv.Key.ToString(CultureInfo.InvariantCulture)));
                BeginWindUp(c);
                c.Nav.LockMovement(); // it stops where it is
                c.Locked = true;
            }
            catch (Exception ex)
            {
                ModLog.ErrorThrottled("burst", ex, Time.realtimeSinceStartup);
            }
        }

        foreach (var k in Gone) Caps.Remove(k);
        Gone.Clear();
    }

    /// <summary>A client: the host's "this Sporecap winds up now".</summary>
    public static bool TryHandle(string payload)
    {
        if (!payload.StartsWith(Prefix + ";", StringComparison.Ordinal)) return false;
        var p = payload.Split(';');
        if (p.Length >= 2 && ulong.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && Caps.TryGetValue(id, out var c) && !c.Winding)
        {
            Find();
            BeginWindUp(c);
        }

        return true;
    }

    private static void BeginWindUp(Cap c)
    {
        c.Winding = true;
        c.Start = Time.time;
        c.End = c.Start + _windup;
        WindUps++;
        Sounds.Play(Sounds.Kind.SporeWindup, c.Nav.transform.position);
        // the game's own warning: the blast's reach on the ground for the wind-up
        DangerCircle.Show(c.Nav.transform.position, _radius, _windup, "Sporecap_BurstWarning");
        if (WindUps <= 3) ModLog.Info($"Sporecap winds up to burst ({_windup:0.00} s, blast radius {_radius:0.0} m).");
    }

    /// <summary>Swells (up to 1.35x, faster and faster wobble) and flashes, like the tick's wind-up.</summary>
    private static void Swell(Cap c, float now)
    {
        if (c.Visual == null || c.Visual.WasCollected) return;
        float k = Mathf.Clamp01((now - c.Start) / Mathf.Max(0.05f, c.End - c.Start));
        float wobble = Mathf.Sin(k * k * 30f) * 0.06f * k;
        float s = 1f + 0.35f * k * k + wobble;
        c.Visual.localScale = new Vector3(c.BaseScale.x * (s + wobble), c.BaseScale.y * (s - wobble), c.BaseScale.z * (s + wobble));
    }

    private static void Restore(Cap c)
    {
        if (c.Visual != null && !c.Visual.WasCollected) c.Visual.localScale = c.BaseScale;
        if (c.Locked && c.Nav != null && !c.Nav.WasCollected && c.Nav.IsMovementLocked()) c.Nav.UnlockMovement();
        c.Locked = false;
    }

    private static void Blow(Cap c, ulong id, bool host)
    {
        c.Winding = false;
        c.Done = true;
        var at = c.Nav.transform.position;
        try
        {
            if (_blast != null)
            {
                var go = UnityEngine.Object.Instantiate(_blast, at, Quaternion.identity);
                var ex = go.GetComponent<Explosion>() ?? go.GetComponentInChildren<Explosion>();
                if (ex != null)
                {
                    var info = new ExplosionDamageInfo();
                    float dmg = _damage * ModConfig.BurstDamageMultiplier.Value;
                    info.Damage = dmg;
                    info.DamageOnPlayers = dmg;
                    info.DamageOnEnemies = 0f;
                    info.ExplosionSource = ExplosionSource.ExplodingTickExplosion;
                    ex.Explode(info, _radius, ExplosionEffectOnCaster.Immune);
                }
                else ModLog.WarnOnce("burst-noexp", "Sporecap burst: the blast has no Explosion component.");
            }

            Bursts++;
            Sounds.Play(Sounds.Kind.SporeBurst, at);
            Shake.Play(at, 0.16f, 25f, 0.14f);
            if (Bursts <= 3) ModLog.Info($"Sporecap burst {Bursts} at {at}.");
        }
        catch (Exception e)
        {
            ModLog.ErrorThrottled("burst-blow", e, Time.realtimeSinceStartup);
        }

        Restore(c);
        // the host ends it: its death spawns the spore cloud on every peer as usual
        if (host && c.Health != null && !c.Health.WasCollected && c.Health.CurrentHealth > 0f) c.Health.HealthDepleted(true);
    }

    private static float NearestPlayer(Vector3 from)
    {
        float best = float.MaxValue;
        foreach (var pos in Players.Positions)
        {
            var d = pos - from;
            d.y = 0f;
            best = Mathf.Min(best, d.magnitude);
        }

        return best;
    }

    public static void Clear() => Caps.Clear();
}
