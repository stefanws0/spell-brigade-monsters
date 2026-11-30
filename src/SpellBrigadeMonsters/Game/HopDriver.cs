namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Host only: the Leapling's charge-up leap. On a leap clip start (every 1.4 s of shader time), a Leapling whose
/// cooldown is over and that has a player 3.5-10 m away leaps: it stops (LockMovement) for the crouch and wiggle,
/// its navigator is put down on the landing spot when the clip lands, then it moves on. FrogMotion draws it on every
/// player's screen (the host's message tells the clients).
/// </summary>
[HarmonyPatch]
internal static class HopDriver
{
    private sealed class Hopper
    {
        public EnemyNavigationController Nav = null!;
        public float NextLeapAt;
        public bool Leaping, Locked, Landed;
        public double Start;
        public Vector3 Target;
        public int Number;
        public float CheckAt = -1f;
        public int Tries;
        public string How = "";
    }

    private static readonly Dictionary<IntPtr, Hopper> Hoppers = new();
    private static readonly List<IntPtr> Dead = new();
    private static double _lastClip = -1;
    private static int _leaps;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            if (!__instance.IsServer) return;
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null || (int)enemy.enemyType != Monsters.Leapling.EnemyType) return;
            Hoppers[__instance.Pointer] = new Hopper { Nav = __instance, NextLeapAt = Time.time + NextCooldown() };
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("hop-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance)
    {
        if (!Hoppers.TryGetValue(__instance.Pointer, out var h)) return;
        Hoppers.Remove(__instance.Pointer);
        Unlock(h);
    }

    public static void Tick()
    {
        if (Hoppers.Count == 0) return;
        double t = ShaderClock.Now;
        float now = Time.time;
        double clip = HopMotion.LastClipStart(t, HopMotion.LeapSeconds);
        bool clipStart = clip != _lastClip && t - clip < 0.1;
        _lastClip = clip;
        bool leapOn = ModConfig.LeapEnabled.Value;
        foreach (var kv in Hoppers)
        {
            var h = kv.Value;
            if (h.Nav == null || h.Nav.WasCollected)
            {
                Dead.Add(kv.Key);
                continue;
            }

            try
            {
                if (h.Leaping) Continue(h, t, now);
                else if (leapOn && !TestHold && clipStart && now >= h.NextLeapAt) TryLeap(h, clip, now);
                if (h.CheckAt > 0f && now >= h.CheckAt) Check(h);
            }
            catch (Exception ex)
            {
                ModLog.ErrorThrottled("leap", ex, Time.realtimeSinceStartup);
                h.Leaping = false;
                Unlock(h);
                h.NextLeapAt = now + NextCooldown();
            }
        }

        foreach (var k in Dead) Hoppers.Remove(k);
        Dead.Clear();
    }

    private static void TryLeap(Hopper h, double clip, float now)
    {
        var nav = h.Nav;
        if (nav.IsMovementLocked() || nav.GetSpeedMultiplier() < 0.99f) return; // frozen, slowed or busy: not now
        var from = nav.transform.position;
        var player = NearestPlayer(from, out float d);
        float min = _testMin && KitSelfTest.Active ? 2.8f : ModConfig.LeapMinDistance.Value;
        float length = LeapPlan.Length(d, min, ModConfig.LeapMaxDistance.Value);
        if (player == null || length <= 0f) return;
        var dir = player.Value - from;
        dir.y = 0f;
        var target = from + dir.normalized * length;
        if (!NavMesh.SamplePosition(target, out var hit, 1.5f, NavMesh.AllAreas)) return;
        target = hit.position;
        // over other mobs yes, through walls no: stop at the walkable area's edge
        if (NavMesh.Raycast(from, target, out var edge, NavMesh.AllAreas))
        {
            var back = from - edge.position;
            back.y = 0f;
            target = edge.position + (back.sqrMagnitude > 1e-4f ? back.normalized * 0.4f : Vector3.zero);
            var flat = target - from;
            flat.y = 0f;
            length = flat.magnitude;
            if (length < 2f) return;
        }

        var order = new LeapOrder(nav.NetworkObjectId, target.x, target.y, target.z);
        if (!FrogMotion.Order(order, local: true)) return;
        LeapNet.Broadcast(order);
        h.Leaping = true;
        h.Locked = h.Landed = false;
        h.Tries = 0;
        h.How = "";
        h.Start = clip;
        h.Target = target;
        h.Number = ++_leaps;
        nav.LockMovement();
        h.Locked = true;
        if (h.Number <= 3) ModLog.Info($"Leap {h.Number}: a Leapling charges up to leap {length:0.0} m at a player {d:0.0} m away.");
    }

    private static void Continue(Hopper h, double t, float now)
    {
        double u = (t - h.Start) / HopMotion.LeapSeconds;
        if (u < HopMotion.LeapLand) return;
        var nav = h.Nav;
        var miss = nav.GetNavigatorPosition() - h.Target;
        miss.y = 0f;
        // put down while still locked, the way the game's own knockback moves a mob (Lock, Move, Unlock); self-test
        // rounds 2 and 3 showed a NavMeshAgent.Warp does not stick (the agent stayed near the take-off spot)
        if (miss.magnitude > 0.5f && h.Tries < 8)
        {
            if (h.Tries == 0 && (h.Number <= 3 || KitSelfTest.Active)) Diagnose(h, "before");
            h.How = PutDown(h, h.Tries);
            h.Tries++;
            return;
        }

        if (u < 0.9 && miss.magnitude > 0.5f) return;
        if (u < 0.9) return; // stay locked through the landing slide
        h.Leaping = false;
        Unlock(h);
        h.NextLeapAt = now + NextCooldown();
        if (h.Number <= 3 || KitSelfTest.Active)
        {
            ModLog.Info($"Leap {h.Number}: put down with {h.How} in {h.Tries} tries, agent {miss.magnitude:0.00} m from the landing spot.");
            if (miss.magnitude > 0.5f) Diagnose(h, "after");
        }

        h.CheckAt = now + 0.5f;
    }

    /// <summary>Moves the navigator (the host's pathfinding agent the Leapling follows) onto the landing spot.</summary>
    private static string PutDown(Hopper h, int attempt)
    {
        var nav = h.Nav;
        string how;
        if (attempt < 4)
        {
            nav.Move(h.Target - nav.GetNavigatorPosition()); // what knockback uses
            how = "EnemyNavigationController.Move";
        }
        else
        {
            var go = nav.GetNavigator()?.GetGameObject();
            var agent = go != null ? go.GetComponent<NavMeshAgent>() : null;
            if (agent != null && agent.enabled && agent.isOnNavMesh) how = agent.Warp(h.Target) ? "Warp" : "Warp(refused)";
            else how = "none (no active agent)";
            if (go != null) go.transform.position = h.Target;
        }

        try
        {
            nav.AddMovementSnapshotsForImmediateMovement();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("leap-snap", ex, Time.realtimeSinceStartup);
        }

        return how;
    }

    private static void Diagnose(Hopper h, string when)
    {
        try
        {
            var nav = h.Nav;
            var go = nav.GetNavigator()?.GetGameObject();
            var agent = go != null ? go.GetComponent<NavMeshAgent>() : null;
            ModLog.Info($"Leap {h.Number} {when}: target {h.Target}, GetNavigatorPosition {nav.GetNavigatorPosition()}, root {nav.transform.position}, " +
                        $"navigator object {(go != null ? go.name + " at " + go.transform.position : "none")}, " +
                        $"agent {(agent == null ? "none" : $"enabled {agent.enabled}, on mesh {agent.isOnNavMesh}, stopped {(agent.isOnNavMesh && agent.isStopped)}, updatePosition {agent.updatePosition}, nextPosition {agent.nextPosition}")}, " +
                        $"locked {nav.IsMovementLocked()}.");
        }
        catch (Exception ex)
        {
            ModLog.Warn($"Leap diagnose failed: {ex.Message}");
        }
    }

    private static void Unlock(Hopper h)
    {
        if (!h.Locked) return;
        h.Locked = false;
        try
        {
            if (h.Nav != null && !h.Nav.WasCollected && h.Nav.IsMovementLocked()) h.Nav.UnlockMovement();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("leap-unlock", ex, Time.realtimeSinceStartup);
        }
    }

    private static void Check(Hopper h)
    {
        h.CheckAt = -1f;
        var nav = h.Nav;
        if (h.Number > 3 && !KitSelfTest.Active) return;
        var a = nav.GetNavigatorPosition() - h.Target;
        var b = nav.transform.position - h.Target;
        a.y = b.y = 0f;
        Checks++;
        LastAgentMiss = a.magnitude;
        LastRootMiss = b.magnitude;
        LastStillLocked = nav.IsMovementLocked();
        ModLog.Info($"Leap {h.Number} check: 0.5 s after landing the pathfinding agent is {a.magnitude:0.00} m and the Leapling {b.magnitude:0.00} m " +
                    $"from the landing spot; movement {(nav.IsMovementLocked() ? "still LOCKED" : "free")}.");
    }

    public static void Clear() => Hoppers.Clear();

    // ---- for the self-test
    public static int Checks { get; private set; }
    public static float LastAgentMiss { get; private set; } = -1f;
    public static float LastRootMiss { get; private set; } = -1f;
    public static bool LastStillLocked { get; private set; }

    /// <summary>Self-test: no leaps until LeapSoon.</summary>
    public static bool TestHold;

    /// <summary>Self-test: every Leapling may leap at the next clip start, at a player 2.8 m away or more.</summary>
    public static void LeapSoon()
    {
        TestHold = false;
        _testMin = true;
        foreach (var h in Hoppers.Values) if (!h.Leaping) h.NextLeapAt = 0f;
    }

    private static bool _testMin;

    private static float NextCooldown() => ModConfig.LeapCooldown.Value * UnityEngine.Random.Range(0.75f, 1.25f);

    private static Vector3? NearestPlayer(Vector3 from, out float best)
    {
        best = float.MaxValue;
        Vector3? at = null;
        var players = GameplayPlayerManager.Instance != null ? GameplayPlayerManager.Instance.AlivePlayers : null;
        if (players == null) return null;
        foreach (var p in players)
        {
            if (p == null) continue;
            var d = p.transform.position - from;
            d.y = 0f;
            if (d.magnitude >= best) continue;
            best = d.magnitude;
            at = p.transform.position;
        }

        return at;
    }
}
