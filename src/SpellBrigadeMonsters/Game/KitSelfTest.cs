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
            add.Invoke(null, new object[] { Mod, "Spine Urchin shoots a fan of spines", 740, (Func<IEnumerator>)UrchinShoots });
            add.Invoke(null, new object[] { Mod, "Sporecap walks and leaves a spore cloud", 750, (Func<IEnumerator>)SporecapCloud });
            ModLog.Info("Test Kit found: Monsters self-test steps added (700-730).");
        }
        catch (Exception ex)
        {
            ModLog.Warn($"Test Kit self-test steps not added: {ex.Message}");
        }
    }

    private static void Capture(string label) => Api?.GetMethod("Capture")!.Invoke(null, new object[] { Mod, label });
    /// <summary>Kit 0.3.7+: no spells and no damage popups while on (off again when the step ends); older kits skip it.</summary>
    private static void Quiet(bool on) => Api?.GetMethod("Quiet")?.Invoke(null, new object[] { on });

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

    private sealed class Track
    {
        public Vector3 LastModel, LastRoot;
        public int Frames, Still;
        public float RootTravel, MaxGap;
    }

    private static IEnumerator Hop()
    {
        // 2.8 s = four hop loops; every frog is followed and the one that travelled furthest is judged (others may be
        // stuck in the crowd around the player): its model should sit still part of the time and stay near its hitbox
        var tracks = new System.Collections.Generic.Dictionary<IntPtr, Track>();
        var now = new System.Collections.Generic.List<(IntPtr key, Vector3 model, Vector3 root)>();
        bool shot = false;
        int frame = 0;
        float end = Time.realtimeSinceStartup + 2.8f;
        while (Time.realtimeSinceStartup < end)
        {
            FrogMotion.All(now);
            foreach (var (key, model, root) in now)
            {
                var gap = model - root;
                gap.y = 0f;
                if (tracks.TryGetValue(key, out var tr) && Time.deltaTime > 0f)
                {
                    var dm = model - tr.LastModel;
                    var dr = root - tr.LastRoot;
                    dm.y = dr.y = 0f;
                    tr.Frames++;
                    if (dm.magnitude / Time.deltaTime < 0.05f) tr.Still++;
                    tr.RootTravel += dr.magnitude;
                }
                else if (tr == null) tracks[key] = tr = new Track();

                tr.MaxGap = Mathf.Max(tr.MaxGap, gap.magnitude);
                tr.LastModel = model;
                tr.LastRoot = root;
            }

            float u = HopMotion.Phase(ShaderClock.Now, HopMotion.Framerate, HopMotion.HopFrames);
            if (!shot && ++frame > 40 && u > 0.45f && u < 0.6f)
            {
                Capture("leaplings-mid-hop");
                shot = true;
            }

            yield return null;
        }

        Track? best = null;
        float worstGap = 0f;
        foreach (var tr in tracks.Values)
        {
            worstGap = Mathf.Max(worstGap, tr.MaxGap);
            if (best == null || tr.RootTravel > best.RootTravel) best = tr;
        }

        if (best == null) throw new InvalidOperationException("no Leapling to follow");
        float share = best.Frames > 0 ? (float)best.Still / best.Frames : 0f;
        Mark($"hop: {tracks.Count} Leaplings followed; furthest moved {best.RootTravel:0.00} m in {best.Frames} frames, its model still {share:P0} of the time; " +
             $"any model at most {worstGap:0.00} m from its hitbox");
        Check(best.RootTravel > 0.8f, $"a Leapling moved ({best.RootTravel:0.00} m in 2.8 s)");
        Check(share > 0.15f && share < 0.65f, $"its model sits still between hops ({share:P0} of frames still; expect about 40 %)");
        Check(worstGap < 1.6f, $"models stay near their hitboxes ({worstGap:0.00} m max)");
    }

    private static IEnumerator Leap()
    {
        // two rounds: a warm-up leap, then the judged one. Quiet: the player's spells freeze and knock frogs back,
        // which locks their movement for a while (round 8: a frog still locked 0.5 s after landing, by the game)
        Quiet(true);
        for (int round = 1; round <= 2; round++)
        {
            int begun = FrogMotion.LeapsBegun, checks = HopDriver.Checks;
            // the earlier frogs are on the player by now: a fresh pack 9 m away leaps as it comes in range
            var me = LocalPlayer();
            if (me == null) throw new InvalidOperationException("no local player");
            SpawnTough(me.position, (Monsters.Leapling, round == 1 ? 250f : 300f, 9f));
            yield return 0.3f;
            FrogMotion.TraceNextLeap();
            HopDriver.LeapSoon();
            yield return (Func<bool>)(() => FrogMotion.LeapsBegun > begun);
            yield return (Func<bool>)(() => FrogMotion.PlayingPhase() >= 0.22f);
            if (round == 2) Capture("leap-charge-up");
            yield return (Func<bool>)(() => FrogMotion.PlayingPhase() >= 0.62f || FrogMotion.PlayingPhase() < 0f);
            if (round == 2) Capture("leap-in-the-air");
            yield return (Func<bool>)(() => HopDriver.Checks > checks);
            if (round == 2) Capture("leap-landed");
            Mark($"leap round {round}: agent {HopDriver.LastAgentMiss:0.00} m from the landing spot when it lands, hitbox {HopDriver.LastRootMiss:0.00} m 0.5 s later");
            Mark($"leap round {round} trace (shader frame:model share of the way:hitbox share): {FrogMotion.TakeTrace()}");
            HopDriver.TestHold = true;
            yield return 1.5f;
        }

        HopDriver.TestHold = false;
        Quiet(false);
        // 1.25 m: in the crowd round the player other mobs' bodies can stop the agent about 1 m short (round 5: 2 of
        // 12 leaps at 1.05 m); the model itself always lands on the spot
        Check(HopDriver.LastAgentMiss >= 0f && HopDriver.LastAgentMiss < 1.25f, $"pathfinding agent carried to the landing spot ({HopDriver.LastAgentMiss:0.00} m off at landing)");
        Check(HopDriver.LastRootMiss >= 0f && HopDriver.LastRootMiss < 2f, $"Leapling (hitbox) arrived at the landing spot ({HopDriver.LastRootMiss:0.00} m off 0.5 s after)");
        Check(!HopDriver.LastOurLockHeld, "the mod released its movement lock after the leap");
        Check(!HopDriver.LastStillLocked, $"Leapling moves again after the leap (movement {(HopDriver.LastStillLocked ? "locked, by " + (HopDriver.LastOurLockHeld ? "the mod" : "the game: freeze or knockback") : "free")})");
    }

    private static IEnumerator Trail()
    {
        float life = ModConfig.TrailSeconds.Value;
        yield return (Func<bool>)(() => SnailTrail.Placed >= 3);
        Quiet(true);
        yield return 1f;
        Capture("snail-trail");
        Mark("trail bit: " + SnailTrail.DescribeOne());
        int faded0 = SnailTrail.Faded;
        int live0 = SnailTrail.Placed - faded0; // bits still out there when the window opens
        yield return life + 3f;
        Capture("snail-trail-later");
        Quiet(false);
        int old = SnailTrail.LiveOlderThan(life + 2.5f);
        Mark($"trail: {SnailTrail.Placed} bits placed, {SnailTrail.Faded} faded, {old} still there after {life + 2.5f:0.#} s");
        // a snail that stopped laying trail (round 8) has nothing left to fade: then only the age check counts
        Check(SnailTrail.Faded > faded0 || (live0 == 0 && SnailTrail.Placed == faded0 + live0),
            $"trail bits fade ({SnailTrail.Faded - faded0} in the last {life + 3f:0.#} s, {live0} were out when it started)");
        Check(old == 0, $"no trail bit lives longer than {life + 2.5f:0.#} s ({old} do)");
        // a fresh snail on open ground (the first one is stuck in the crowd round the player): its trail by eye
        var me = LocalPlayer();
        if (me != null)
        {
            Quiet(true);
            SpawnTough(me.position, (Monsters.Shellsnail, 90f, 11f));
            yield return 4f;
            Capture("snail-trail-open-ground");
            Quiet(false);
        }

        Mark($"upright guard: {Upright.Count} models watched, corrected {Upright.Corrections}x, worst tilt {Upright.WorstTilt:0} deg (see the log for what tilted them)");
    }

    private static IEnumerator UrchinShoots()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        if (!MonsterFactory.ByType.ContainsKey(Monsters.Urchin.EnemyType)) throw new InvalidOperationException("the Urchin was not built (see SpellBrigadeMonsters.log)");
        int fired0 = UrchinSpines.Fired;
        SpawnTough(me.position, (Monsters.Urchin, 60f, 8f), (Monsters.Urchin, 300f, 8f));
        yield return 1.2f;
        Capture("urchins-walking");
        Quiet(true); // the urchins are 500x tough: nothing needs the player's spells here
        float until = Time.realtimeSinceStartup + 15f;
        yield return 1f;
        yield return (Func<bool>)(() => UrchinSpines.InFlight() >= 2 || Time.realtimeSinceStartup > until);
        Capture("urchin-spines-in-flight");
        yield return (Func<bool>)(() => UrchinSpines.Fired >= fired0 + ModConfig.UrchinSpines.Value || Time.realtimeSinceStartup > until);
        Quiet(false);
        int fired = UrchinSpines.Fired - fired0;
        Mark($"urchin: {fired} spines fired, last aim error {UrchinSpines.LastAimError:0.0} deg; models corrected upright {Upright.Corrections}x (worst tilt {Upright.WorstTilt:0} deg)");
        Check(fired >= ModConfig.UrchinSpines.Value, $"Spine Urchins shoot spines ({fired} in 15 s)");
        Check(UrchinSpines.LastAimError >= 0f && UrchinSpines.LastAimError < 2f, $"spines fly point first ({UrchinSpines.LastAimError:0.0} deg off)");
    }

    private static IEnumerator SporecapCloud()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        if (!MonsterFactory.ByType.ContainsKey(Monsters.Sporecap.EnemyType)) throw new InvalidOperationException("the Sporecap was not built (see SpellBrigadeMonsters.log)");
        SpawnTough(me.position, (Monsters.Sporecap, 120f, 7f));
        yield return 1.5f;
        Capture("sporecap-walking");
        int zones0 = UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>().Length;
        // normal health: the player's spells kill these within seconds
        SpawnAt(Monsters.Sporecap, me.position, 200f, 3.5f);
        SpawnAt(Monsters.Sporecap, me.position, 240f, 3.5f);
        float until = Time.realtimeSinceStartup + 20f;
        yield return (Func<bool>)(() => UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>().Length > zones0 || Time.realtimeSinceStartup > until);
        int zones = UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>().Length - zones0;
        Quiet(true); // the kills are done: a clear look at the cloud
        yield return 0.8f;
        Capture("spore-cloud");
        Quiet(false);
        Mark($"sporecap: {zones} spore cloud(s) after the kills; models corrected upright {Upright.Corrections}x (worst tilt {Upright.WorstTilt:0} deg)");
        Check(zones > 0, $"a dead Sporecap leaves a spore cloud ({zones})");
    }
}
