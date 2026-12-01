namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Host only: the Leapling's charge-up leap. On its next hop-loop start (at most 0.7 s away), a Leapling whose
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
        public Vector3 From;
        public float Wanted;
        public float OrderedAt;
        public float LastU;
    }

    private static readonly Dictionary<IntPtr, Hopper> Hoppers = new();
    private static readonly List<IntPtr> Dead = new();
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
                else if (leapOn && !TestHold && now >= h.NextLeapAt && Time.timeScale > 0f) TryLeap(h, now);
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

    private static void TryLeap(Hopper h, float now)
    {
        var nav = h.Nav;
        if (nav.IsMovementLocked() || nav.GetSpeedMultiplier() < 0.99f) return; // frozen, slowed or busy: not now
        var from = nav.transform.position;
        var player = NearestPlayer(from, out float d);
        if (player == null) return;
        // it keeps walking towards the player until the leap starts (its next hop loop, up to 0.7 s): plan the leap
        // from where it will be then, so it never ends up a tiny hop from close by (self-test round 5, leap 11)
        double start = FrogMotion.PlanStart(nav.NetworkObjectId);
        if (start < 0) return;
        float speed = MonsterFactory.ByType.TryGetValue(Monsters.Leapling.EnemyType, out var built) ? built.Stats.Speed : 2.5f;
        float walk = Mathf.Clamp((float)(start - ShaderClock.Now), 0f, 1f) * speed;
        float min = _testMin && KitSelfTest.Active ? 2.8f : ModConfig.LeapMinDistance.Value;
        float length = LeapPlan.Length(d - walk, min, ModConfig.LeapMaxDistance.Value);
        if (length <= 0f) return;
        var dir = player.Value - from;
        dir.y = 0f;
        var target = from + dir.normalized * (walk + length);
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
            length = flat.magnitude - walk;
            if (length < 2f) return;
        }

        var order = new LeapOrder(nav.NetworkObjectId, target.x, target.y, target.z);
        if (!FrogMotion.Order(order, local: true, out start)) return;
        LeapNet.Broadcast(order);
        h.Leaping = true;
        h.Locked = h.Landed = false;
        h.Start = start; // this frog's next hop-loop start (estimate; the leap starts when its clip gets there)
        h.OrderedAt = now;
        h.LastU = -1f;
        h.Target = target;
        h.Number = ++_leaps;
        if (h.Number <= 3) ModLog.Info($"Leap {h.Number}: a Leapling charges up to leap {length:0.0} m (after walking about {walk:0.0} m) at a player {d:0.0} m away.");
    }

    private static void Continue(Hopper h, double t, float now)
    {
        if (Time.deltaTime <= 0f || Time.timeScale <= 0f) return; // paused (level-up shop): nothing moves
        var nav = h.Nav;
        // how far the frog's leap clip has played (FrogMotion follows the frame the shader shows, slowed or frozen
        // included), so the hitbox moves in step with the model and its clip, not by a separate timer
        double u = FrogMotion.LeapProgress(nav.NetworkObjectId);
        if (u < 0)
        {
            if (now - h.OrderedAt > 3f)
            {
                // stayed frozen and never reached its loop start: give the leap up
                FrogMotion.Cancel(nav.NetworkObjectId);
                h.Leaping = false;
                Unlock(h);
                h.NextLeapAt = now + NextCooldown();
            }

            return; // walking on until the clip starts
        }

        if (u > 1.5)
        {
            // the leap is over on screen (landed, called off or the frog died): finish here too
            if (h.LastU < 0f)
            {
                // it never started (the frog died or stayed frozen before its loop start)
                h.Leaping = false;
                Unlock(h);
                h.NextLeapAt = now + NextCooldown();
                return;
            }

            if (h.LastU < HopMotion.Leap.SlideEnd)
            {
                // ended early on screen: the frog died or the leap was called off mid-air. Its hitbox stays where it
                // is; this is not a landing, so it is not measured as one
                h.Leaping = false;
                Unlock(h);
                h.NextLeapAt = now + NextCooldown();
                EndedEarly++;
                if (h.Number <= 3 || KitSelfTest.Active) ModLog.Info($"Leap {h.Number}: ended early at u {h.LastU:0.00} (the frog died or the leap was called off); not counted as a landing.");
                return;
            }

            u = 1.0;
        }

        h.LastU = (float)u;
        if (u < HopMotion.Leap.PushStart)
        {
            if (!h.Locked)
            {
                nav.LockMovement(); // sits still for the crouch and wiggle
                h.Locked = true;
            }

            return;
        }

        float airEnd = HopMotion.Leap.SlideEnd;
        if (!h.Landed)
        {
            // push-off (the arc's ground share is 0 here). Leaplings (Crabling clones) have no knockback controller (self-test round 7), and Warp,
            // transform writes and Move while LOCKED do not stick (rounds 2-6, the agent is off the NavMesh while
            // locked). So movement is unlocked again and the navigator is steered with Move every frame, closed loop:
            // each frame asks for the gap between where the arc says it should be and where it is, which also
            // cancels the agent's own walking.
            h.Landed = true;
            Unlock(h);
            h.From = nav.transform.position; // the drawn hitbox, which the model's arc starts from too
            SnapshotLag(nav); // logged once: how far behind its navigator the game draws an enemy
            var d = h.Target - h.From;
            d.y = 0f;
            h.Wanted = d.magnitude;
            h.Tries = 0;
            if (h.Number <= 2 || KitSelfTest.Active) Diagnose(h, "take-off");
        }

        if (u < 0.92)
        {
            // where the arc puts the model now (same curve FrogMotion draws). Every peer, the host too, draws the
            // hitbox trailing the navigator (snapshot interpolation; round 45: hitbox 45 % of the way at touch-down).
            // Closed loop on the DRAWN hitbox: the navigator is sent ahead by however far the hitbox trails, so the
            // hitbox follows the model's arc (round 46's fixed 0.6 s lead sent it off during the crouch).
            float share = HopMotion.Leap.Progress((float)Math.Min(u, airEnd));
            var want = Vector3.Lerp(h.From, h.Target, share);
            var trail = want - nav.transform.position;
            trail.y = 0f;
            var dir = h.Target - h.From;
            dir.y = 0f;
            float len = dir.magnitude;
            var goal = want + trail;
            if (len > 0.01f)
            {
                dir /= len;
                float ahead = Mathf.Clamp(Vector3.Dot(goal - h.From, dir), 0f, len);
                goal = h.From + dir * ahead;
            }

            var at = nav.GetNavigatorPosition();
            var gap = goal - at;
            gap.y = 0f;
            if (gap.sqrMagnitude > 0.0004f)
            {
                nav.Move(Vector3.ClampMagnitude(gap, Mathf.Max(2.5f, 14f * Time.deltaTime))); // a long frame (hitch, screenshot) must not leave it short
                h.Tries++;
            }

            return;
        }

        if (u < 0.92) return;
        h.Leaping = false;
        Unlock(h);
        h.NextLeapAt = now + NextCooldown();
        var got = nav.GetNavigatorPosition() - h.From;
        var miss = nav.GetNavigatorPosition() - h.Target;
        got.y = miss.y = 0f;
        float along = h.Wanted > 0.1f ? Vector3.Dot(got, (h.Target - h.From).normalized) : 0f;
        LastAgentMiss = miss.magnitude;
        if (h.Number <= 3 || KitSelfTest.Active || _gainLogs++ < 6)
            ModLog.Info($"Leap {h.Number}: {h.Tries} Move calls carried it {along:0.00} of {h.Wanted:0.00} m, " +
                        $"agent {miss.magnitude:0.00} m from the landing spot.");
        h.CheckAt = now + 0.5f;
    }

    private static int _gainLogs;
    private static bool _lagLogged;

    /// <summary>Seconds the drawn enemy trails its navigator (SnapshotDelay snapshots of SnapshotInterval), 0.6 s at most.</summary>
    private static float SnapshotLag(EnemyNavigationController nav)
    {
        float lag;
        try
        {
            lag = Mathf.Clamp(EnemyNavigationController.SnapshotDelay * nav.SnapshotInterval, 0f, 0.6f);
        }
        catch
        {
            lag = 0f;
        }

        if (!_lagLogged)
        {
            _lagLogged = true;
            ModLog.Info($"Leap: the drawn Leapling trails its navigator by {lag:0.000} s (snapshot delay {EnemyNavigationController.SnapshotDelay} x {nav.SnapshotInterval:0.000} s); the leap steers the navigator ahead by however far the drawn hitbox trails.");
        }

        return lag;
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
        LastRootMiss = b.magnitude;
        LastStillLocked = nav.IsMovementLocked();
        LastOurLockHeld = h.Locked;
        ModLog.Info($"Leap {h.Number} check: 0.5 s after landing the pathfinding agent is {a.magnitude:0.00} m and the Leapling {b.magnitude:0.00} m " +
                    $"from the landing spot; movement {(nav.IsMovementLocked() ? (h.Locked ? "still LOCKED by the mod" : "locked by the game (freeze or knockback)") : "free")}.");
    }

    public static void Clear() => Hoppers.Clear();

    // ---- for the self-test
    public static int Checks { get; private set; }
    public static int EndedEarly { get; private set; }
    public static float LastAgentMiss { get; private set; } = -1f;
    public static float LastRootMiss { get; private set; } = -1f;
    public static bool LastStillLocked { get; private set; }
    public static bool LastOurLockHeld { get; private set; }

    /// <summary>Self-test: no leaps until LeapSoon.</summary>
    public static bool TestHold;

    /// <summary>Self-test: every Leapling may leap at its next hop-loop start, at a player 2.8 m away or more.</summary>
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
