namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Steps for the Test Kit's hands-free self-test (found by reflection; nothing here runs in normal play).
/// Spawns Leaplings and a Shellsnail next to the player, then checks the hop-and-stop, a charge-up leap and that
/// the snail's trail fades, with screenshots at the key moments.
/// </summary>
internal static class KitSelfTest
{
    private const string Mod = "Monsters";
    private static readonly Type? Api = Type.GetType("SpellBrigadeTestKit.SelfTestApi, SpellBrigadeTestKit");

    public static bool Active
    {
        get
        {
            try
            {
                return Api != null && (bool)Api.GetProperty("Active")!.GetValue(null)!;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Register()
    {
        if (Api == null) return;
        try
        {
            var add = Api.GetMethod("AddStep")!;
            add.Invoke(null, new object[] { Mod, "spawn Leaplings + Shellsnail", 700, (Func<IEnumerator>)Spawn });
            add.Invoke(null, new object[] { Mod, "Leapling hop-and-stop", 710, (Func<IEnumerator>)Hop });
            add.Invoke(null, new object[] { Mod, "Leapling charge-up leap", 720, (Func<IEnumerator>)Leap });
            add.Invoke(null, new object[] { Mod, "Shellsnail trail fades", 730, (Func<IEnumerator>)Trail });
            ModLog.Info("Test Kit found: Monsters self-test steps added (700-730).");
        }
        catch (Exception ex)
        {
            ModLog.Warn($"Test Kit self-test steps not added: {ex.Message}");
        }
    }

    private static void Capture(string label) => Api?.GetMethod("Capture")!.Invoke(null, new object[] { Mod, label });
    private static bool Check(bool ok, string what) => (bool)Api!.GetMethod("Check")!.Invoke(null, new object[] { Mod, ok, what })!;
    private static void Mark(string text) => Api?.GetMethod("Mark")!.Invoke(null, new object[] { Mod, text });

    private static Transform? LocalPlayer()
    {
        var nm = NetworkManager.Singleton;
        var players = GameplayPlayerManager.Instance != null ? GameplayPlayerManager.Instance.AlivePlayers : null;
        if (nm == null || players == null) return null;
        foreach (var p in players)
            if (p != null && p.OwnerClientId == nm.LocalClientId) return p.transform;
        return null;
    }

    private static void SpawnAt(MonsterDef def, Vector3 at, float yaw, float distance)
    {
        if (!MonsterFactory.ByType.TryGetValue(def.EnemyType, out var b)) throw new InvalidOperationException($"{def.Name} was not built");
        var pos = at + Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * distance;
        if (NavMesh.SamplePosition(pos, out var hit, 3f, NavMesh.AllAreas)) pos = hit.position;
        EnemySpawner.Instance.SpawnEnemy(b.Prefab, pos, EnemySpawnRotation.TowardsClosestPlayer);
    }

    /// <summary>The player's spells would kill them in seconds: spawn them 500x as tough (test only, restored at once).</summary>
    private static void SpawnTough(Vector3 at, params (MonsterDef def, float yaw, float distance)[] what)
    {
        var tough = new System.Collections.Generic.List<(EnemyHealthContainer h, float hp)>();
        foreach (var b in MonsterFactory.ByType.Values)
        {
            var hc = b.Prefab.GetComponent<EnemyHealthContainer>();
            tough.Add((hc, hc.maxHealth));
            hc.maxHealth *= 500f;
        }

        try
        {
            foreach (var (def, yaw, distance) in what) SpawnAt(def, at, yaw, distance);
        }
        finally
        {
            foreach (var (hc, hp) in tough) hc.maxHealth = hp;
        }
    }

    private static IEnumerator Spawn()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        var at = me.position;
        int frogs0 = FrogMotion.Count, trails0 = SnailTrail.Trails;
        HopDriver.TestHold = true; // no leap until the leap step
        SpawnTough(at, (Monsters.Leapling, 150f, 9f), (Monsters.Leapling, 165f, 9f), (Monsters.Leapling, 180f, 9f), (Monsters.Shellsnail, 40f, 6f));
        yield return (Func<bool>)(() => FrogMotion.Count >= frogs0 + 3 && SnailTrail.Trails >= trails0 + 1);
        yield return 0.3f; // they reach the player in about 3.5 s: the hop step measures them on the way
        Capture("monsters-spawned");
        Mark(ShaderClock.Describe);
        Check(FrogMotion.Count >= 3, $"Leaplings registered for hop/leap drawing ({FrogMotion.Count})");
        Check(SnailTrail.Trails >= 1, $"Shellsnail has its trail ({SnailTrail.Trails})");
    }

    private static IEnumerator Hop()
    {
        // 2.8 s = four hop loops: the model should sit still part of the time and never trail far behind its hitbox
        int frames = 0, still = 0;
        float maxGap = 0f, rootTravel = 0f;
        Vector3 lastModel = default, lastRoot = default;
        bool have = false, shot = false;
        float end = Time.realtimeSinceStartup + 2.8f;
        while (Time.realtimeSinceStartup < end)
        {
            if (FrogMotion.First(out var model, out var root))
            {
                if (have && Time.deltaTime > 0f)
                {
                    var dm = model - lastModel;
                    var dr = root - lastRoot;
                    dm.y = dr.y = 0f;
                    frames++;
                    if (dm.magnitude / Time.deltaTime < 0.05f) still++;
                    rootTravel += dr.magnitude;
                }

                var gap = model - root;
                gap.y = 0f;
                maxGap = Mathf.Max(maxGap, gap.magnitude);
                lastModel = model;
                lastRoot = root;
                have = true;
                float u = HopMotion.Phase(ShaderClock.Now, HopMotion.Framerate, HopMotion.HopFrames);
                if (!shot && frames > 40 && u > 0.45f && u < 0.6f)
                {
                    Capture("leaplings-mid-hop");
                    shot = true;
                }
            }

            yield return null;
        }

        float share = frames > 0 ? (float)still / frames : 0f;
        Mark($"hop: {frames} frames, model still {share:P0} of the time, root moved {rootTravel:0.00} m, model at most {maxGap:0.00} m from it");
        Check(rootTravel > 0.8f, $"the Leapling moved ({rootTravel:0.00} m in 2.8 s)");
        Check(share > 0.15f && share < 0.65f, $"model sits still between hops ({share:P0} of frames still; expect about 40 %)");
        Check(maxGap < 1.6f, $"model stays near its hitbox ({maxGap:0.00} m max)");
    }

    private static IEnumerator Leap()
    {
        int begun = FrogMotion.LeapsBegun, checks = HopDriver.Checks;
        // the first frogs are on the player by now: a fresh pack 9 m away leaps as it comes in range
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        SpawnTough(me.position, (Monsters.Leapling, 250f, 9f));
        yield return 0.3f;
        HopDriver.LeapSoon();
        yield return (Func<bool>)(() => FrogMotion.LeapsBegun > begun || FrogMotion.AnyLeap());
        yield return (Func<bool>)(() => FrogMotion.PlayingPhase() >= 0.22f);
        Capture("leap-charge-up");
        yield return (Func<bool>)(() => FrogMotion.PlayingPhase() >= 0.62f || FrogMotion.PlayingPhase() < 0f);
        Capture("leap-in-the-air");
        yield return (Func<bool>)(() => HopDriver.Checks > checks);
        Capture("leap-landed");
        Check(HopDriver.LastAgentMiss >= 0f && HopDriver.LastAgentMiss < 1f, $"pathfinding agent put down on the landing spot ({HopDriver.LastAgentMiss:0.00} m off)");
        Check(HopDriver.LastRootMiss >= 0f && HopDriver.LastRootMiss < 1.5f, $"Leapling (hitbox) arrived at the landing spot ({HopDriver.LastRootMiss:0.00} m off 0.5 s after)");
        Check(!HopDriver.LastStillLocked, "Leapling moves again after the leap");
    }

    private static IEnumerator Trail()
    {
        float life = ModConfig.TrailSeconds.Value;
        yield return (Func<bool>)(() => SnailTrail.Placed >= 3);
        Capture("snail-trail");
        int faded0 = SnailTrail.Faded;
        yield return life + 3f;
        Capture("snail-trail-later");
        int old = SnailTrail.LiveOlderThan(life + 2.5f);
        Mark($"trail: {SnailTrail.Placed} bits placed, {SnailTrail.Faded} faded, {old} still there after {life + 2.5f:0.#} s");
        Check(SnailTrail.Faded > faded0, $"trail bits fade ({SnailTrail.Faded - faded0} in the last {life + 3f:0.#} s)");
        Check(old == 0, $"no trail bit lives longer than {life + 2.5f:0.#} s ({old} do)");
    }
}
