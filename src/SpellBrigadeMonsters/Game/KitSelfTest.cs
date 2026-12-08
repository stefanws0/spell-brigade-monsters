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
            add.Invoke(null, new object[] { Mod, "Leapling moves in step with its clip, frame by frame (normal and slowed)", 725, (Func<IEnumerator>)ClipSync });
            add.Invoke(null, new object[] { Mod, "Leapling leap pose close-up: clip probe and a full jump frame by frame", 722, (Func<IEnumerator>)LeapPoses });
            add.Invoke(null, new object[] { Mod, "Shellsnail trail fades", 730, (Func<IEnumerator>)Trail });
            add.Invoke(null, new object[] { Mod, "Spine Urchin shoots a fan of spines", 740, (Func<IEnumerator>)UrchinShoots });
            add.Invoke(null, new object[] { Mod, "Sporecap walks and leaves a spore cloud", 750, (Func<IEnumerator>)SporecapCloud });
            add.Invoke(null, new object[] { Mod, "Sporecap swells and bursts next to a player (and only clouds if killed first)", 755, (Func<IEnumerator>)SporecapBurstStep });
            add.Invoke(null, new object[] { Mod, "close-up showcase, one monster at a time", 760, (Func<IEnumerator>)Showcase });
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
        public Vector3 BucketModel; // model position at the start of the current 0.05 s look
        public float BucketAt = -1f;
    }

    private static IEnumerator Hop()
    {
        // 2.8 s = four hop loops; every frog is followed and the one that travelled furthest is judged (others may be
        // stuck in the crowd around the player): its model should sit still part of the time and stay near its hitbox
        // Quiet: the player's spells knock frogs back, and a knocked-back hitbox drags the model along (round 24: the
        // furthest mover, 6.7 m in 2.8 s, was such a frog, still only 8 % of the time). Stillness is judged per 0.05 s
        // look, not per frame, so it does not depend on the frame rate (round 24 ran at 250 fps).
        Quiet(true);
        int slides0 = FrogMotion.Slides;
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
                    tr.RootTravel += dr.magnitude;
                    float tn = Time.time;
                    if (tn - tr.BucketAt >= 0.05f)
                    {
                        var bm = model - tr.BucketModel;
                        bm.y = 0f;
                        if (tr.BucketAt >= 0f)
                        {
                            tr.Frames++;
                            if (bm.magnitude / (tn - tr.BucketAt) < 0.1f) tr.Still++;
                        }

                        tr.BucketModel = model;
                        tr.BucketAt = tn;
                    }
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

        Quiet(false);
        Track? best = null;
        float worstGap = 0f;
        var movers = new System.Collections.Generic.List<Track>();
        foreach (var tr in tracks.Values)
        {
            worstGap = Mathf.Max(worstGap, tr.MaxGap);
            if (best == null || tr.RootTravel > best.RootTravel) best = tr;
            if (tr.RootTravel > 0.8f && tr.Frames > 10) movers.Add(tr);
        }

        if (best == null) throw new InvalidOperationException("no Leapling to follow");
        // judge the typical walking frog (the median share of the ones that moved), not one outlier
        movers.Sort((a, b) => ((float)a.Still / a.Frames).CompareTo((float)b.Still / b.Frames));
        var judged = movers.Count > 0 ? movers[movers.Count / 2] : best;
        float share = judged.Frames > 0 ? (float)judged.Still / judged.Frames : 0f;
        Mark($"hop: {tracks.Count} Leaplings followed, {movers.Count} moved; furthest {best.RootTravel:0.00} m; median mover {judged.RootTravel:0.00} m, " +
             $"model still in {share:P0} of {judged.Frames} looks; any model at most {worstGap:0.00} m from its hitbox");
        Check(best.RootTravel > 0.5f, $"a Leapling moved ({best.RootTravel:0.00} m in 2.8 s)");
        Check(share > 0.15f && share < 0.65f, $"its model sits still between hops ({share:P0} of frames still; expect about 40 %)");
        Check(worstGap < 2.0f, $"models stay near their hitboxes ({worstGap:0.00} m max)");
        Check(FrogMotion.Slides - slides0 <= 1, $"no model would have teleported while hopping ({FrogMotion.Slides - slides0} catch-up slides)");
    }

    private static IEnumerator Leap()
    {
        // two rounds: a warm-up leap, then the judged one. Quiet: the player's spells freeze and knock frogs back,
        // which locks their movement for a while (round 8: a frog still locked 0.5 s after landing, by the game)
        Quiet(true);
        int leapSlides0 = FrogMotion.Slides, leaps0 = FrogMotion.LeapsBegun;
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
            int fx0 = Fx.Spawned, visibleFx = -1, visibleRing = -1;
            // five frames across the action (round 2): crouch, take-off, top of the arc, touch-down (dust), after
            foreach (var (phase, label) in new[] { (0.22f, "leap-1-crouch"), (0.47f, "leap-2-take-off"), (0.64f, "leap-3-top-of-arc"), (0.84f, "leap-4-touch-down") })
            {
                yield return (Func<bool>)(() => FrogMotion.PlayingPhase() >= phase || FrogMotion.PlayingPhase() < 0f);
                if (round == 2) Capture(label);
                if (round == 2 && label == "leap-2-take-off") { visibleFx = Fx.VisibleDecals(); visibleRing = Fx.VisibleShapes() + DangerCircle.Visible(); }
            }

            yield return (Func<bool>)(() => HopDriver.Checks > checks);
            if (round == 2) Capture("leap-5-after");
            if (round == 2) Check(Fx.Spawned - fx0 >= 3, $"leap effects shown: warning ring, blob shadow, landing dust ({Fx.Spawned - fx0} decals)");
            if (round == 2) Check(visibleFx > 0, $"leap ground markers are drawn on screen at take-off ({visibleFx} visible)");
            if (round == 2) Check(visibleRing > 0, $"the landing warning circle is drawn on screen at take-off ({visibleRing} visible; game circle from {DangerCircle.Source})");
            Mark($"leap round {round}: agent {HopDriver.LastAgentMiss:0.00} m from the landing spot when it lands, hitbox {HopDriver.LastRootMiss:0.00} m 0.5 s later");
            Mark($"leap round {round} trace (shader frame:model share of the way:hitbox share): {FrogMotion.TakeTrace()}");
            HopDriver.TestHold = true;
            yield return 1.5f;
        }

        // a frog killed during its crouch takes its landing warning with it (Stefan 30 Nov: circles left by dead frogs)
        {
            var me = LocalPlayer();
            int begun = FrogMotion.LeapsBegun;
            if (me != null)
            {
                SpawnTough(me.position, (Monsters.Leapling, 200f, 9f));
                yield return 0.3f;
                HopDriver.LeapSoon();
                float until = Time.realtimeSinceStartup + 6f;
                yield return (Func<bool>)(() => FrogMotion.LeapsBegun > begun || Time.realtimeSinceStartup > until);
                var vis = FrogMotion.PlayingVisual();
                var hc = vis != null ? vis.GetComponentInParent<EnemyHealthContainer>() : null;
                // only this frog's own warnings count: its pack mates may start their own leaps meanwhile (round 28)
                int before = FrogMotion.WarningsOf(vis);
                if (hc != null) hc.HealthDepleted(false);
                yield return 0.25f;
                int after = FrogMotion.WarningsOf(vis);
                Mark($"leap kill: a leaping frog was killed; its warnings before {before}, after {after}; all frogs' warnings now {FrogMotion.LiveWarnings()}, cleared {FrogMotion.WarningsCleared}");
                Check(hc != null && before > 0, $"a leaping frog was found and killed ({before} warnings up)");
                Check(after <= 0, $"its landing warning is gone once it dies ({after} left)");
            }
        }

        HopDriver.TestHold = false;
        Quiet(false);
        int leapSlides = FrogMotion.Slides - leapSlides0, leapsN = FrogMotion.LeapsBegun - leaps0;
        Check(leapSlides <= leapsN / 2 + 1, $"models do not snap after their leaps ({leapSlides} catch-up slides over {leapsN} leaps)");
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
        yield return 1f;
        int early = SnailTrail.Placed - faded0; // bits out (or laid) in the first second: all must be gone by the end
        yield return life + 2f;
        Capture("snail-trail-later");
        Quiet(false);
        int old = SnailTrail.LiveOlderThan(life + 2.5f);
        Mark($"trail: {SnailTrail.Placed} bits placed, {SnailTrail.Faded} faded, {old} still there after {life + 2.5f:0.#} s");
        // a snail that stopped laying trail (round 8) has nothing left to fade: then only the age check counts
        Check(early == 0 || SnailTrail.Faded - faded0 >= early,
            $"trail bits fade ({SnailTrail.Faded - faded0} in the last {life + 3f:0.#} s; {early} were out in its first second, {live0} at its start)");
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
        int wind0 = UrchinSpines.WindUps;
        yield return (Func<bool>)(() => UrchinSpines.WindUps > wind0 || Time.realtimeSinceStartup > until);
        yield return 0.3f;
        Capture("urchin-recoil");
        int splits0 = UrchinSpines.Splits, shards0 = UrchinSpines.Shards, dropped0 = UrchinSpines.Dropped;
        yield return (Func<bool>)(() => UrchinSpines.Splits > splits0 || Time.realtimeSinceStartup > until);
        yield return 0.12f;
        Capture("urchin-cluster-split");
        yield return 2.5f; // a few more volleys: most spikes should split, few should be stopped first
        // a spike in flight outlives its urchin (Stefan 30 Nov: "shouldn't disappear when the mob dies"): kill the
        // urchin right as it shoots, the spike must still split
        {
            // deterministic (round 34 kit review): an empty field, one urchin in the open, kill it as it shoots
            ClearEnemies();
            yield return 0.5f;
            var me2 = LocalPlayer();
            if (me2 != null)
            {
                float y2 = OpenYaw(me2.position, 120f, 8f);
                SpawnTough(me2.position, (Monsters.Urchin, y2, 8f));
            }

            UrchinSpines.Verbose = true;
            int w1 = UrchinSpines.WindUps, sp1 = UrchinSpines.Splits, sh1 = UrchinSpines.Shards;
            float killUntil = Time.realtimeSinceStartup + 8f;
            yield return (Func<bool>)(() => UrchinSpines.WindUps > w1 || Time.realtimeSinceStartup > killUntil);
            int killed = 0;
            foreach (var hc in UnityEngine.Object.FindObjectsOfType<EnemyHealthContainer>())
            {
                var en = hc != null ? hc.GetComponent<Enemy>() : null;
                if (en == null || (int)en.enemyType != Monsters.Urchin.EnemyType || hc.CurrentHealth <= 0f) continue;
                hc.HealthDepleted(false);
                killed++;
            }

            yield return 1.2f;
            UrchinSpines.Verbose = false;
            Mark($"urchin kill: {killed} urchin(s) killed right after a shot; then {UrchinSpines.Splits - sp1} split(s), {UrchinSpines.Shards - sh1} shards, spikes kept flying after death {UrchinSpines.KeptAfterDeath}x, carried on after the game removed them {UrchinSpines.Revived}x, early bursts near a player {UrchinSpines.EarlySplits} so far");
            Check(killed > 0 && UrchinSpines.Splits > sp1, $"a spike still splits after its urchin died ({UrchinSpines.Splits - sp1} splits, {UrchinSpines.Shards - sh1} shards)");
        }

        Quiet(false);
        int splitN = UrchinSpines.Splits - splits0, droppedN = UrchinSpines.Dropped - dropped0;
        // spikes are legitimately stopped by the player's spells (dark energy zones, summons) and by the crowd from the
        // earlier steps (round 28: 5 of 8, all real hits); the bug this guards against was 1 in 20 splitting
        Check(splitN >= 1, $"cluster spikes split in flight ({splitN} split, {droppedN} stopped first by hits)");
        int fired = UrchinSpines.Fired - fired0;
        Mark($"urchin: {fired} projectiles set up, {UrchinSpines.Splits - splits0} split(s) into {UrchinSpines.Shards - shards0} shards, last aim error {UrchinSpines.LastAimError:0.0} deg");
        Check(UrchinSpines.Splits > splits0, $"the cluster spike splits in flight ({UrchinSpines.Splits - splits0} splits)");
        Check(UrchinSpines.Shards - shards0 >= ModConfig.UrchinShards.Value, $"each split makes {ModConfig.UrchinShards.Value} shards ({UrchinSpines.Shards - shards0} made)");
        Check(UrchinSpines.WindUps > wind0, $"urchins puff up as they shoot ({UrchinSpines.WindUps - wind0} recoils)");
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
        // two more next to the player; killed through the game's own death path after 2 s, so a shop pause or a
        // spell lull cannot leave them alive (round 20: no death in 20.9 s after a level-up shop)
        var before = Existing();
        SpawnAt(Monsters.Sporecap, me.position, 200f, 3.5f);
        SpawnAt(Monsters.Sporecap, me.position, 240f, 3.5f);
        yield return 0.3f;
        var victims = new System.Collections.Generic.List<Transform>();
        foreach (var e in UnityEngine.Object.FindObjectsOfType<Enemy>())
            if (e != null && (int)e.enemyType == Monsters.Sporecap.EnemyType && !before.Contains(e.Pointer)) victims.Add(e.transform);
        yield return 2f;
        int killed = 0;
        foreach (var v in victims)
        {
            if (v == null || v.WasCollected || !v.gameObject.activeInHierarchy) continue;
            var hc = v.GetComponent<EnemyHealthContainer>();
            if (hc == null) continue;
            hc.HealthDepleted(false);
            killed++;
        }
        Mark($"sporecap: {victims.Count} spawned next to the player, {killed} still alive after 2 s were killed directly");
        float until = Time.realtimeSinceStartup + 20f;
        yield return (Func<bool>)(() => UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>().Length > zones0 || Time.realtimeSinceStartup > until);
        int zones = UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>().Length - zones0;
        Quiet(true); // the kills are done: a clear look at the cloud
        yield return 0.8f;
        Capture("spore-cloud");
        Quiet(false);
        Mark($"sporecap: {zones} spore cloud(s) after the kills; models corrected upright {Upright.Corrections}x (worst tilt {Upright.WorstTilt:0} deg)");
        Check(zones > 0, $"a dead Sporecap leaves a spore cloud ({zones})");
        Check(SporeCloud.Bursts > 0, $"the cloud's edge is marked on the ground ({SporeCloud.Bursts} bursts)");
    }

    // ---- kit 0.3.8+: empty the arena and film one monster up close (older kits skip these)
    private static int ClearEnemies() => (int?)Api?.GetMethod("ClearEnemies")?.Invoke(null, null) ?? -1;
    private static void Follow(Transform t, float distance) => Api?.GetMethod("CloseUpFollow")?.Invoke(null, new object[] { t, distance });
    private static void CloseUpOff() => Api?.GetMethod("CloseUpOff")?.Invoke(null, null);

    private static Transform? Newest(MonsterDef def, Vector3 near, System.Collections.Generic.HashSet<IntPtr>? before = null)
    {
        Transform? best = null;
        float bd = float.MaxValue;
        foreach (var e in UnityEngine.Object.FindObjectsOfType<Enemy>())
        {
            if (e == null || (int)e.enemyType != def.EnemyType) continue;
            if (before != null && before.Contains(e.Pointer)) continue; // one spawned earlier (or a pooled leftover)
            float d = (e.transform.position - near).sqrMagnitude;
            if (d < bd)
            {
                bd = d;
                best = e.transform;
            }
        }

        return best;
    }

    private static System.Collections.Generic.HashSet<IntPtr> Existing()
    {
        var set = new System.Collections.Generic.HashSet<IntPtr>();
        foreach (var e in UnityEngine.Object.FindObjectsOfType<Enemy>()) if (e != null) set.Add(e.Pointer);
        return set;
    }

    private const float CloseDistance = 5f; // the game camera sits ~15-20 m out: about a third of it

    /// <summary>A spawn yaw (from the player) with open ground: on the NavMesh, nothing solid around the spot, and
    /// nothing between the spot and where the close-up camera will be (it looks along the game camera's angle).</summary>
    private static float OpenYaw(Vector3 me, float preferred, float distance)
    {
        var cam = Camera.main;
        var back = cam != null ? -cam.transform.forward : new Vector3(0f, 0.8f, -0.6f);
        for (int i = 0; i < 12; i++)
        {
            float yaw = preferred + (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2) * 30f;
            var p = Around(me, yaw, distance);
            if (!NavMesh.SamplePosition(p, out var hit, 1f, NavMesh.AllAreas)) continue;
            p = hit.position;
            if (Physics.CheckSphere(p + Vector3.up * 1.6f, 1.3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
            if (Physics.Raycast(p + Vector3.up * 0.6f, back, CloseDistance + 2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
            // and a clear way to the player: it walks (and shoots) that way, round 16's urchin ended up behind a pillar
            if (Physics.Linecast(p + Vector3.up * 0.6f, me + Vector3.up * 0.6f, out var block, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                && block.distance < Vector3.Distance(p, me) - 1.5f && block.collider.GetComponentInParent<Enemy>() == null
                && block.collider.GetComponentInParent<GameplayPlayer>() == null) continue;
            if (i > 0) Mark($"showcase: spot at {preferred:0} deg is blocked, using {yaw:0} deg");
            return yaw;
        }

        Mark($"showcase: no open spot found around {preferred:0} deg");
        return preferred;
    }

    /// <summary>Capture only with the subject in the middle half of the frame; say where it was either way.</summary>
    private static void FramedCapture(string label, Vector3? subject, Transform? body = null)
    {
        var cam = Camera.main;
        if (body != null)
        {
            // the thing itself must be there and drawn, not only its last position
            bool alive = !body.WasCollected && body.gameObject.activeInHierarchy;
            int drawn = 0;
            if (alive)
                foreach (var r in body.GetComponentsInChildren<Renderer>())
                    if (r.enabled && r.isVisible) drawn++;
            Check(alive && drawn > 0, $"{label}: the subject is alive and drawn ({(alive ? "active" : "gone")}, {drawn} renderer(s) on screen)");
        }
        if (subject != null && cam != null)
        {
            var v = cam.WorldToViewportPoint(subject.Value);
            bool inMiddle = v.z > 0f && v.x > 0.25f && v.x < 0.75f && v.y > 0.25f && v.y < 0.75f;
            Check(inMiddle, $"{label}: subject in the middle of the frame (viewport {v.x:0.00}, {v.y:0.00}, {v.z:0.0} m)");
        }
        else
        {
            Check(false, $"{label}: subject found to frame");
        }

        Capture(label);
    }

    // ---- 755: Stefan 1 Dec, the Sporecap bursts at close range like the exploding tick
    private static IEnumerator SporecapBurstStep()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        if (!ModConfig.BurstEnabled.Value)
        {
            Mark("sporecap burst: switched off in the config");
            yield break;
        }

        Quiet(true);
        Api?.GetMethod("HideLootBeams")?.Invoke(null, new object[] { true });
        bool closeUps = Api?.GetMethod("CloseUp") != null;
        try
        {
            // 1) one Sporecap walks up and bursts
            ClearEnemies();
            foreach (var x in WaitReal(0.5f)) yield return x;
            int wind0 = SporecapBurst.WindUps, bursts0 = SporecapBurst.Bursts, clouds0 = SporeCloud.Bursts;
            int shakes0 = Shake.Count;
            float yaw = OpenYaw(me.position, 60f, 6f);
            var before = Existing();
            SpawnTough(me.position, (Monsters.Sporecap, yaw, 6f));
            Transform? cap = null;
            float until = Time.realtimeSinceStartup + 3f;
            yield return (Func<bool>)(() => (cap = Newest(Monsters.Sporecap, me.position, before)) != null || Time.realtimeSinceStartup > until);
            if (!Check(cap != null, "sporecap burst: the test Sporecap spawned")) yield break;
            if (closeUps) Api!.GetMethod("CloseUp")!.Invoke(null, new object[] { (me.position + cap!.position) * 0.5f, CloseDistance + 2f });
            until = Time.realtimeSinceStartup + 15f;
            yield return (Func<bool>)(() => SporecapBurst.WindUps > wind0 || Time.realtimeSinceStartup > until);
            Check(SporecapBurst.WindUps > wind0, "a Sporecap next to the player starts its wind-up");
            foreach (var x in WaitReal(0.45f)) yield return x;
            Check(DangerCircle.Visible("Sporecap_BurstWarning") > 0, $"its blast warning circle is on screen ({DangerCircle.Visible("Sporecap_BurstWarning")})");
            Capture("sporecap-burst-windup");
            until = Time.realtimeSinceStartup + 3f;
            yield return (Func<bool>)(() => SporecapBurst.Bursts > bursts0 || Time.realtimeSinceStartup > until);
            yield return null;
            Capture("sporecap-burst-blast");
            Check(SporecapBurst.Bursts > bursts0, $"it bursts ({SporecapBurst.Bursts - bursts0})");
            Check(Shake.Count > shakes0 || ModConfig.ScreenShake.Value <= 0f, $"the burst shakes the camera ({Shake.Count - shakes0})");
            float burstAt = Time.realtimeSinceStartup;
            until = burstAt + 3f;
            yield return (Func<bool>)(() => SporeCloud.Bursts > clouds0 || Time.realtimeSinceStartup > until);
            Check(SporeCloud.Bursts > clouds0, "the burst leaves its spore cloud");
            float ringDelay = Time.realtimeSinceStartup - burstAt;
            // the cloud search only runs quickly around a Sporecap's death (SporeCloud.Expect): the lilac ring must
            // still burst out with the cloud, not up to a second later
            Check(SporeCloud.Bursts > clouds0 && ringDelay <= 0.5f, $"the spore ring bursts with the cloud ({ringDelay:0.00} s after the blast)");
            foreach (var x in WaitReal(0.6f)) yield return x;
            Capture("sporecap-burst-cloud");

            // 2) one killed during its wind-up: no blast, only the cloud
            ClearEnemies();
            foreach (var x in WaitReal(0.5f)) yield return x;
            int cancel0 = SporecapBurst.Cancelled;
            wind0 = SporecapBurst.WindUps;
            bursts0 = SporecapBurst.Bursts;
            before = Existing();
            SpawnTough(me.position, (Monsters.Sporecap, OpenYaw(me.position, 240f, 6f), 6f));
            until = Time.realtimeSinceStartup + 3f;
            yield return (Func<bool>)(() => (cap = Newest(Monsters.Sporecap, me.position, before)) != null || Time.realtimeSinceStartup > until);
            until = Time.realtimeSinceStartup + 15f;
            yield return (Func<bool>)(() => SporecapBurst.WindUps > wind0 || Time.realtimeSinceStartup > until);
            foreach (var x in WaitReal(0.2f)) yield return x;
            var hc = cap != null && !cap.WasCollected ? cap.GetComponent<EnemyHealthContainer>() : null;
            if (hc != null) hc.HealthDepleted(false);
            foreach (var x in WaitReal(1.5f)) yield return x;
            Check(SporecapBurst.Cancelled > cancel0 && SporecapBurst.Bursts == bursts0,
                $"killed during its wind-up it does not burst (cancelled {SporecapBurst.Cancelled - cancel0}, bursts {SporecapBurst.Bursts - bursts0})");
        }
        finally
        {
            if (closeUps) CloseUpOff();
        }
    }

    // ---- 722: Stefan 2 Dec (5th report): "the frogs don't have a charge-up, they just float to the spot". Look at the
    // leap clip's POSE up close: first force known frames three ways (which way does the shader take?), then film a
    // real leap frozen at nine moments.
    private static IEnumerator LeapPoses()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        if (Api?.GetMethod("CloseUpFollow") == null)
        {
            Mark("leap poses skipped: no close-up camera");
            yield break;
        }

        Quiet(true);
        Api?.GetMethod("HideLootBeams")?.Invoke(null, new object[] { true });
        HopDriver.TestHold = true;
        try
        {
            foreach (var x in NewFrog(me, 300f)) yield return x;
            var frog = _syncFrog;
            if (!Check(frog != null, "leap poses: a test frog")) yield break;
            var enemy = frog!.GetComponent<Enemy>();
            Follow(enemy != null && enemy.visualsRoot != null ? enemy.visualsRoot : frog, 3.5f);
            foreach (var x in WaitReal(0.8f)) yield return x;
            Mark($"leap poses: {FrogMotion.LeapMaterialInfo(frog)}; shader clock {ShaderClock.Describe}");

            // 1) probe: the same five frames set three ways, game paused
            float scale = Time.timeScale;
            Time.timeScale = 0f;
            try
            {
                double t = Shader.GetGlobalVector("_Time").y;
                Mark($"leap-probe: global _Time.y {t:0.###}, ShaderClock.Now {ShaderClock.Now:0.###}");
                // rounds 58/58b: the shader ignored _AnimationOffset on the leap renderer (every offset, same pose).
                // a) does the hop renderer honour it? fps 0, four offsets across its 28-frame hop
                foreach (var off in new[] { 0f, 7f, 14f, 21f })
                {
                    string had = FrogMotion.ProbeMain(frog, 0f, off);
                    foreach (var x in WaitReal(0.15f)) yield return x;
                    Mark($"main-probe offset {off:0} at fps 0 ({had})");
                    Capture($"main-probe-off{off:00}");
                    foreach (var x in WaitReal(0.3f)) yield return x;
                }
                FrogMotion.ProbeEnd(frog);
                // c) the charge flash: what _HitFlash does (round 58e: full flat tint even where it was 0)
                Mark($"flash-probe: {FrogMotion.FlashInfo(frog)}");
                var red = new Color(1f, 0.3f, 0.15f, 1f);
                foreach (var (label, col, fl) in new (string, Color?, float)[] { ("none", null, -1f), ("color-only", red, -1f), ("flash0", red, 0f), ("flash01", red, 0.1f), ("flash03", red, 0.3f), ("flash06", red, 0.6f), ("flash1", red, 1f), ("flash-time", red, (float)t) })
                {
                    FrogMotion.ProbeFlash(frog, col, fl);
                    foreach (var x in WaitReal(0.15f)) yield return x;
                    Mark($"flash-probe {label}: color {(col.HasValue ? "red" : "unset")}, _HitFlash {(fl >= 0f ? fl.ToString("0.###") : "unset")}");
                    Capture($"flash-probe-{label}");
                    foreach (var x in WaitReal(0.3f)) yield return x;
                }
                FrogMotion.ProbeEnd(frog);
                // b) the leap clip driven the way the leap now does it (fps = frame / shader time, no offset)
                foreach (var frame in new[] { 0f, 12f, 22f, 30f, 36f, 46f })
                {
                    FrogMotion.ProbeLeapFrame(frog, frame);
                    foreach (var x in WaitReal(0.15f)) yield return x;
                    Mark($"leap-fps frame {frame:0}");
                    Capture($"leap-fps-f{frame:00}");
                    foreach (var x in WaitReal(0.3f)) yield return x;
                }
            }
            finally
            {
                FrogMotion.ProbeEnd(frog);
                Time.timeScale = scale > 0f ? scale : 1f;
            }

            // 2) a real leap, frozen at nine moments: sitting, crouch, wiggle, push, rise, apex, fall, touch-down, slide
            foreach (var x in NewFrog(me, 300f)) yield return x;
            frog = _syncFrog;
            if (frog == null) yield break;
            enemy = frog.GetComponent<Enemy>();
            Follow(enemy != null && enemy.visualsRoot != null ? enemy.visualsRoot : frog, 4.5f);
            foreach (var x in WaitReal(0.5f)) yield return x;
            HopDriver.LeapSoon();
            float until = Time.realtimeSinceStartup + 8f;
            float U() => FrogMotion.Info(frog, out _, out _, out _, out var u, out _, out _, out _, out _, out _) ? u : -2f;
            yield return (Func<bool>)(() => U() >= 0f || Time.realtimeSinceStartup > until);
            HopDriver.TestHold = true;
            if (!Check(U() >= 0f, "leap poses: the test frog leapt")) yield break;
            foreach (var target in new[] { 0.02f, 0.08f, 0.12f, 0.16f, 0.2f, 0.24f, 0.28f, 0.32f, 0.36f, 0.4f, 0.43f, 0.5f, 0.58f, 0.66f, 0.74f, 0.82f, 0.9f })
            {
                yield return (Func<bool>)(() => U() >= target || U() < 0f || Time.realtimeSinceStartup > until);
                if (U() < 0f) break;
                foreach (var x in FrozenShot(frog, $"leap-pose-{(int)(target * 100):00}")) yield return x;
            }
        }
        finally
        {
            HopDriver.TestHold = false;
            FrogMotion.FlashOn = true;
            CloseUpOff();
        }
    }

    // ---- 725: the frog's movement against the frame its clip shows, one hop and one leap, normal speed and slowed
    // (Stefan 1 Dec: "the frogs are still not synced with their animation"). Each shot pauses the game (time scale 0)
    // on the exact frame, so the picture and the logged numbers are the same moment.

    private static IEnumerable WaitReal(float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        yield return (Func<bool>)(() => Time.realtimeSinceStartup >= until);
    }

    private static string SyncLine(Transform frog)
    {
        if (!FrogMotion.Info(frog, out var fps, out var baseFps, out var phase, out var leapU, out var leapFrame, out var model, out var hit, out var from, out var to))
            return "frog gone";
        var gap = model - hit;
        gap.y = 0f;
        if (leapU >= 0f)
        {
            var whole = to - from;
            whole.y = 0f;
            var m = model - from;
            var r = hit - from;
            m.y = r.y = 0f;
            float len = Mathf.Max(0.01f, whole.magnitude);
            return $"LEAP clip frame {leapFrame:0.0}/56 (u {leapU:0.00}, expected model share {HopMotion.Leap.Progress(leapU):0.00}), model share {Vector3.Dot(m, whole.normalized) / len:0.00}, " +
                   $"hitbox share {Vector3.Dot(r, whole.normalized) / len:0.00}, model height {model.y - from.y:0.00} m, clip {fps:0.#}/{baseFps:0.#} fps";
        }

        return $"HOP clip frame {phase * HopMotion.HopFrames:0.0}/28 (phase {phase:0.00}: {(phase < HopMotion.PushStart ? "sitting" : phase < HopMotion.AirStart ? "push-off" : phase < HopMotion.AirEnd ? "in the air" : phase < HopMotion.SlideEnd ? "landing" : "sitting")}, " +
               $"expected share of the hop {HopMotion.Hop.Progress(phase):0.00}), model {gap.magnitude:0.00} m from its hitbox, clip {fps:0.#}/{baseFps:0.#} fps";
    }

    /// <summary>Pauses on this frame, logs the numbers, takes the shot, resumes.</summary>
    private static IEnumerable FrozenShot(Transform frog, string label)
    {
        float scale = Time.timeScale;
        Time.timeScale = 0f;
        try
        {
            Mark($"{label}: {SyncLine(frog)}");
            Capture(label);
            foreach (var x in WaitReal(0.4f)) yield return x;
        }
        finally
        {
            Time.timeScale = scale > 0f ? scale : 1f;
        }
    }

    private static IEnumerable HopShots(Transform frog, string tag, float limit)
    {
        // six shots across ONE hop loop: wait for the loop start, then for each phase
        float until = Time.realtimeSinceStartup + limit;
        float Ph() => FrogMotion.Info(frog, out _, out _, out var ph, out _, out _, out _, out _, out _, out _) ? ph : -1f;
        yield return (Func<bool>)(() => Ph() < 0.05f || Time.realtimeSinceStartup > until);
        foreach (var target in new[] { 0.1f, 0.25f, 0.4f, 0.55f, 0.7f, 0.9f })
        {
            yield return (Func<bool>)(() => Ph() >= target || Ph() < 0f || Time.realtimeSinceStartup > until);
            foreach (var x in FrozenShot(frog, $"sync-hop-{tag}-{(int)(target * 100):00}")) yield return x;
        }
    }

    private static IEnumerable LeapShots(Transform frog, string tag, bool slowMidLeap)
    {
        int begun = FrogMotion.LeapsBegun;
        float until = Time.realtimeSinceStartup + 8f;
        HopDriver.LeapSoon();
        float U() => FrogMotion.Info(frog, out _, out _, out _, out var u, out _, out _, out _, out _, out _) ? u : -2f;
        yield return (Func<bool>)(() => U() >= 0f || Time.realtimeSinceStartup > until);
        if (U() < 0f)
        {
            Check(false, $"sync-leap-{tag}: the test frog leapt");
            yield break;
        }

        HopDriver.TestHold = true;
        if (slowMidLeap)
        {
            Slow(true);
            Mark($"sync-leap-{tag}: slowed at leap u {U():0.00} (game slow {_syncNav?.CurrentSlowdown ?? 0f:0.00}, speed x{_syncNav?.GetSpeedMultiplier() ?? 0f:0.00})");
        }

        until = Time.realtimeSinceStartup + 8f;
        foreach (var target in new[] { 0.2f, 0.42f, 0.5f, 0.6f, 0.72f, 0.84f })
        {
            yield return (Func<bool>)(() => U() >= target || U() < 0f || Time.realtimeSinceStartup > until);
            if (U() < 0f) break;
            foreach (var x in FrozenShot(frog, $"sync-leap-{tag}-{(int)(target * 100):00}")) yield return x;
            if (_syncNav != null && !_syncNav.WasCollected)
            {
                var nd = _syncNav.GetNavigatorPosition() - frog.position;
                nd.y = 0f;
                Mark($"sync-leap-{tag}-{(int)(target * 100):00}: navigator {nd.magnitude:0.00} m from the drawn hitbox, movement {(_syncNav.IsMovementLocked() ? "locked" : "free")}, speed x{_syncNav.GetSpeedMultiplier():0.00}");
            }
            if (FrogMotion.Info(frog, out _, out _, out _, out var u, out var lf, out var model, out var hitbox, out var from, out var to) && u >= 0f)
            {
                var whole = to - from;
                whole.y = 0f;
                var m = model - from;
                m.y = 0f;
                float share = whole.magnitude > 0.5f ? Vector3.Dot(m, whole.normalized) / whole.magnitude : HopMotion.Leap.Progress(u);
                LeapErrors.Add(Mathf.Abs(share - HopMotion.Leap.Progress(u)));
                LeapFrameErrors.Add(Mathf.Abs(lf - u * HopMotion.LeapFrames));
                if (whole.magnitude > 0.5f)
                {
                    var r0 = hitbox - from;
                    r0.y = 0f;
                    HitboxGaps.Add(Mathf.Abs(Vector3.Dot(r0, whole.normalized) / whole.magnitude - share));
                }

                if (target >= 0.84f && whole.magnitude > 0.5f)
                {
                    var r = hitbox - from;
                    r.y = 0f;
                    HitboxAtLanding.Add(Vector3.Dot(r, whole.normalized) / whole.magnitude);
                }
            }
        }

        yield return (Func<bool>)(() => U() < 0f || Time.realtimeSinceStartup > until);
    }

    private static readonly System.Collections.Generic.List<float> LeapErrors = new(), LeapFrameErrors = new(), HitboxAtLanding = new(), HitboxGaps = new();

    private static Transform? _syncFrog;
    private static EnemyNavigationController? _syncNav;

    /// <summary>Empties the arena and spawns one fresh frog 9 m out (walking in, so it hops and can leap), filmed up close.</summary>
    private static IEnumerable NewFrog(Transform me, float preferredYaw)
    {
        _syncFrog = null;
        _syncNav = null;
        CloseUpOff();
        ClearEnemies();
        foreach (var x in WaitReal(0.5f)) yield return x;
        var before = Existing();
        float yaw = OpenYaw(me.position, preferredYaw, 9f);
        SpawnTough(me.position, (Monsters.Leapling, yaw, 9f));
        Transform? frog = null;
        float until = Time.realtimeSinceStartup + 3f;
        yield return (Func<bool>)(() => ((frog = Newest(Monsters.Leapling, me.position, before)) != null
                                         && FrogMotion.Info(frog, out _, out _, out _, out _, out _, out _, out _, out _, out _)) || Time.realtimeSinceStartup > until);
        if (frog == null || !FrogMotion.Info(frog, out _, out _, out _, out _, out _, out _, out _, out _, out _)) yield break;
        var enemy = frog.GetComponent<Enemy>();
        Follow(enemy != null && enemy.visualsRoot != null ? enemy.visualsRoot : frog, CloseDistance);
        _syncFrog = frog;
        _syncNav = frog.GetComponent<EnemyNavigationController>();
        foreach (var x in WaitReal(0.4f)) yield return x;
    }

    private static void Slow(bool on)
    {
        if (_syncNav == null || _syncNav.WasCollected) return;
        _slowSource ??= new GameObject("SBM_SelfTestSlow");
        if (on) _syncNav.AddOrUpdateSlowDownStack(_slowSource, 0.5f);
        else _syncNav.RemoveSlowDownStack(_slowSource);
    }

    private static GameObject? _slowSource;

    private static IEnumerator ClipSync()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        if (Api?.GetMethod("CloseUpFollow") == null)
        {
            Mark("clip sync skipped: this test kit has no close-up camera");
            yield break;
        }

        Quiet(true);
        Api?.GetMethod("HideLootBeams")?.Invoke(null, new object[] { true });
        HopDriver.TestHold = true;
        LeapErrors.Clear();
        LeapFrameErrors.Clear();
        HitboxAtLanding.Clear();
        HitboxGaps.Clear();
        try
        {
            // normal speed: one hop loop, then the share of model movement that falls on the clip's air frames
            foreach (var x in NewFrog(me, 300f)) yield return x;
            if (!Check(_syncFrog != null, "clip sync: a fresh test frog is tracked")) yield break;
            FrogMotion.MovedInAir = FrogMotion.MovedSitting = 0f;
            foreach (var x in HopShots(_syncFrog!, "normal", 3f)) yield return x;
            foreach (var x in WaitReal(0.7f)) yield return x;
            float airN = FrogMotion.MovedInAir, sitN = FrogMotion.MovedSitting;
            Mark($"clip sync normal: model moved {airN:0.00} m on air frames, {sitN:0.00} m on sitting frames");
            Check(airN > 0.5f && sitN <= 0.12f * (airN + sitN), $"normal speed: the frog moves only while its clip shows it in the air ({airN:0.00} m air, {sitN:0.00} m sitting)");

            // slowed by the game's own slow (what ice, time slows etc. use): the clip plays slower, and so must the hop
            foreach (var x in NewFrog(me, 300f)) yield return x;
            if (!Check(_syncFrog != null, "clip sync: a second test frog is tracked")) yield break;
            FrogMotion.Info(_syncFrog, out var fps0, out var baseFps, out _, out _, out _, out _, out _, out _, out _);
            Slow(true);
            foreach (var x in WaitReal(0.3f)) yield return x;
            FrogMotion.Info(_syncFrog, out var fps1, out _, out _, out _, out _, out _, out _, out _, out _);
            Mark($"clip sync: game slow {_syncNav!.CurrentSlowdown:0.00}, speed x{_syncNav.GetSpeedMultiplier():0.00}, clip {fps0:0.#} -> {fps1:0.#} fps (normal {baseFps:0.#})");
            Check(fps1 < baseFps * 0.9f, $"the game's slow slows the frog's clip and the mod sees it ({fps0:0.#} -> {fps1:0.#} fps)");
            FrogMotion.MovedInAir = FrogMotion.MovedSitting = 0f;
            foreach (var x in HopShots(_syncFrog!, "slowed", 5f)) yield return x;
            foreach (var x in WaitReal(1.2f)) yield return x;
            float airS = FrogMotion.MovedInAir, sitS = FrogMotion.MovedSitting;
            Mark($"clip sync slowed: model moved {airS:0.00} m on air frames, {sitS:0.00} m on sitting frames");
            Check(airS > 0.3f && sitS <= 0.12f * (airS + sitS), $"slowed: the frog still moves only while its clip shows it in the air ({airS:0.00} m air, {sitS:0.00} m sitting)");
            Slow(false);

            // a leap at normal speed, and one slowed just after the crouch starts (each with a fresh frog 9 m out)
            foreach (var x in NewFrog(me, 300f)) yield return x;
            if (_syncFrog != null) foreach (var x in LeapShots(_syncFrog, "normal", false)) yield return x;
            foreach (var x in NewFrog(me, 300f)) yield return x;
            if (_syncFrog != null) foreach (var x in LeapShots(_syncFrog, "slowed", true)) yield return x;
            Slow(false);
            float worst = 0f, worstFrame = 0f;
            foreach (var e in LeapErrors) worst = Mathf.Max(worst, e);
            foreach (var e in LeapFrameErrors) worstFrame = Mathf.Max(worstFrame, e);
            Check(LeapErrors.Count >= 8, $"leap shots taken ({LeapErrors.Count})");
            Check(worstFrame < 0.6f, $"the leap clip shows the frame its clock says (worst {worstFrame:0.00} frames off)");
            Check(worst < 0.08f, $"the leaping model is where its clip frame puts it (worst {worst:0.00} of the way off)");
            float hb = 1f;
            foreach (var x in HitboxAtLanding) hb = Mathf.Min(hb, x);
            float gapMax = 0f;
            foreach (var x in HitboxGaps) gapMax = Mathf.Max(gapMax, x);
            Check(HitboxGaps.Count >= 8 && gapMax <= 0.3f, $"the hitbox keeps up with the model through every leap shot (worst {gapMax:0.00} of the way apart; round 46 was 0.46 early)");
            Check(HitboxAtLanding.Count >= 2 && hb >= 0.75f, $"the hitbox lands with the model: at touch-down it is {hb:0.00} of the way ({HitboxAtLanding.Count} leaps; round 45 was 0.45)");
        }
        finally
        {
            Slow(false);
            Time.timeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            HopDriver.TestHold = false;
            CloseUpOff();
        }
    }

    private static Vector3 Around(Vector3 at, float yaw, float distance) => at + Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * distance;

    private static IEnumerator Showcase()
    {
        var me = LocalPlayer();
        if (me == null) throw new InvalidOperationException("no local player");
        if (Api?.GetMethod("CloseUpFollow") == null)
        {
            Mark("showcase skipped: this test kit has no close-up camera (0.3.8+)");
            yield break;
        }

        Quiet(true);
        Api?.GetMethod("HideLootBeams")?.Invoke(null, new object[] { true }); // kit 0.3.12+, read by Loot Beams; resets at step end
        Vector3? At(Transform? t) => t != null && !t.WasCollected ? t.position + Vector3.up * 0.5f : null;


        // Shellsnail: walks across open ground, slime behind it
        int cleared = ClearEnemies();
        yield return 1f; // spells already in flight land first
        // which way of drawing ground markers shows at all (round 16-18: none of the decals could be seen)
        {
            var (probe, info) = Fx.Probe(me.position);
            Mark("fx probe: " + info);
            Follow(me, CloseDistance + 3f);
            yield return 0.6f;
            Mark("fx probe: " + Fx.VisibilityOf(probe));
            Capture("closeup-fx-probe");
            yield return 0.2f;
            foreach (var o in probe) if (o != null) UnityEngine.Object.Destroy(o);
        }
        float yaw = OpenYaw(me.position, 90f, 10f);
        var before = Existing();
        SpawnTough(me.position, (Monsters.Shellsnail, yaw, 10f));
        yield return 0.3f;
        var snail = Newest(Monsters.Shellsnail, Around(me.position, yaw, 10f), before);
        if (snail != null)
        {
            Follow(snail, CloseDistance);
            yield return 2.5f;
            FramedCapture("closeup-snail-walking", At(snail), snail);
            yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
            yield return 2f;
            FramedCapture("closeup-snail-trail-fading", At(snail), snail);
            yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
        }
        else Check(false, "showcase: the new Shellsnail was found");

        // Spine Urchin: recoil puff and a fan of spines
        ClearEnemies();
        yield return 0.5f;
        yaw = OpenYaw(me.position, 200f, 7f);
        before = Existing();
        SpawnTough(me.position, (Monsters.Urchin, yaw, 7f));
        yield return 0.3f;
        var urchin = Newest(Monsters.Urchin, Around(me.position, yaw, 7f), before);
        if (urchin != null)
        {
            Follow(urchin, CloseDistance + 1f);
            float until = Time.realtimeSinceStartup + 8f;
            int w0 = UrchinSpines.WindUps;
            yield return (Func<bool>)(() => UrchinSpines.WindUps > w0 || Time.realtimeSinceStartup > until);
            yield return 0.05f;
            FramedCapture("closeup-urchin-recoil", At(urchin), urchin);
            yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
            yield return 0.2f;
            // Quiet: the player's dark energy zone destroys enemy projectiles (round 28: the one spike in the window
            // was stopped by it); wait over several volleys for a split
            Quiet(true);
            int sp0 = UrchinSpines.Splits, shd0 = UrchinSpines.Shards;
            float splitUntil = Time.realtimeSinceStartup + 7f;
            yield return (Func<bool>)(() => UrchinSpines.Splits > sp0 || Time.realtimeSinceStartup > splitUntil);
            yield return 0.1f;
            Mark($"closeup urchin: {UrchinSpines.Splits - sp0} split(s) in the window, {UrchinSpines.Fired} set up so far, {UrchinSpines.Dropped} stopped so far, {UrchinSpines.InFlight()} spike/shard objects in flight");
            // shards that reach the wizard are gone at once (round 36), so judge the ones made, not the ones still flying
            Check(UrchinSpines.Shards - shd0 >= ModConfig.UrchinShards.Value, $"closeup-urchin-split: the spike burst into shards ({UrchinSpines.Shards - shd0} made, {UrchinSpines.InFlight()} still in flight)");
            FramedCapture("closeup-urchin-split", At(urchin), urchin);
            yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
            Quiet(false);
        }
        else Check(false, "showcase: the new Spine Urchin was found");

        // Leapling: one pack leaps at the player; the camera rides with the leaping frog
        ClearEnemies();
        yield return 0.5f;
        yaw = OpenYaw(me.position, 330f, 9f);
        SpawnTough(me.position, (Monsters.Leapling, yaw, 9f));
        yield return 0.3f;
        HopDriver.LeapSoon();
        int begun = FrogMotion.LeapsBegun;
        float leapUntil = Time.realtimeSinceStartup + 6f;
        yield return (Func<bool>)(() => FrogMotion.LeapsBegun > begun || Time.realtimeSinceStartup > leapUntil);
        var leaper = FrogMotion.PlayingVisual();
        var landing = FrogMotion.PlayingTarget();
        // hold the camera on the middle of the leap, a little further out: the frog in the air and the landing ring
        // (on the player) are both in the shot
        Vector3? mid = leaper != null && landing != null ? (leaper.position + landing.Value) * 0.5f : null;
        if (mid != null) Api?.GetMethod("CloseUp")?.Invoke(null, new object[] { mid.Value, CloseDistance + 3f });
        else Check(false, "showcase: a leaping frog was found");
        foreach (var (phase, label) in new[] { (0.25f, "closeup-leap-crouch"), (0.62f, "closeup-leap-air"), (0.86f, "closeup-leap-touch-down") })
        {
            // this frog's own phase (a pack leaps together but not in step; round 50 followed another frog's clock)
            yield return (Func<bool>)(() => FrogMotion.PhaseOf(leaper) >= phase || FrogMotion.PhaseOf(leaper) < 0f || Time.realtimeSinceStartup > leapUntil);
            if (label == "closeup-leap-air") Mark($"closeup-leap-air: the filmed frog is at leap phase {FrogMotion.PhaseOf(leaper):0.00}, its own warnings {FrogMotion.WarningsOf(leaper)}");
            FramedCapture(label, mid, leaper != null && !leaper.WasCollected ? leaper.parent : null); // the frog's visuals root: leap model or, once landed, its hop model
            if (label == "closeup-leap-air" && landing != null)
            {
                var cam = Camera.main;
                var v = cam != null ? cam.WorldToViewportPoint(landing.Value) : Vector3.zero;
                Check(v.z > 0f && v.x > 0.05f && v.x < 0.95f && v.y > 0.05f && v.y < 0.95f, $"closeup-leap-air: the landing spot is in the shot (viewport {v.x:0.00}, {v.y:0.00})");
                Check(Fx.VisibleDecals() > 0, $"closeup-leap-air: ground markers on screen ({Fx.VisibleDecals()})");
                Check(Fx.VisibleShapes() + DangerCircle.Visible() > 0, $"closeup-leap-air: landing warning circle on screen (game {DangerCircle.Visible()}, own {Fx.VisibleShapes()})");
            }
            yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
        }

        HopDriver.TestHold = true;

        // Sporecap: walks, then dies into its cloud (spells back on for the kill)
        ClearEnemies();
        yield return 0.5f;
        yaw = OpenYaw(me.position, 140f, 6f);
        before = Existing();
        SpawnTough(me.position, (Monsters.Sporecap, yaw, 6f));
        yield return 0.3f;
        var cap = Newest(Monsters.Sporecap, Around(me.position, yaw, 6f), before);
        if (cap != null)
        {
            Follow(cap, CloseDistance);
            yield return 1.2f;
            FramedCapture("closeup-sporecap-walking", At(cap), cap);
            yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
        }
        else Check(false, "showcase: the new Sporecap was found");

        // the kill: a normal Sporecap next to the player, spells on; the camera holds on the spot it dies at
        ClearEnemies();
        yaw = OpenYaw(me.position, 60f, 3f);
        before = Existing();
        SpawnAt(Monsters.Sporecap, me.position, yaw, 3f);
        yield return 0.3f;
        var victim = Newest(Monsters.Sporecap, Around(me.position, yaw, 3f), before);
        if (victim != null) Follow(victim, CloseDistance + 3f);
        int b0 = SporeCloud.Bursts;
        Vector3 lastSeen = Around(me.position, yaw, 3f);
        // the kill: Quiet (kit 0.3.12+) blocks player damage, so end it through the game's own death path
        yield return 0.8f;
        if (victim != null && !victim.WasCollected) lastSeen = victim.position;
        var hcv = victim != null && !victim.WasCollected ? victim.GetComponent<EnemyHealthContainer>() : null;
        if (hcv != null) hcv.HealthDepleted(false);
        else Quiet(false);
        Mark($"showcase: Sporecap killed through {(hcv != null ? "HealthDepleted" : "the player's spells")}");
        float cloudUntil = Time.realtimeSinceStartup + 12f;
        bool Alive() => victim != null && !victim.WasCollected && victim.gameObject.activeInHierarchy;
        yield return (Func<bool>)(() =>
        {
            if (Alive()) lastSeen = victim!.position;
            return !Alive() || Time.realtimeSinceStartup > cloudUntil;
        });
        float burstUntil = Time.realtimeSinceStartup + 1.5f;
        yield return (Func<bool>)(() => SporeCloud.Bursts > b0 || Time.realtimeSinceStartup > burstUntil);
        Check(SporeCloud.Bursts > b0, $"closeup-spore-burst: the Sporecap died and its cloud was marked (dead {!Alive()}, bursts {SporeCloud.Bursts - b0})");
        Quiet(true);
        Api?.GetMethod("CloseUp")?.Invoke(null, new object[] { lastSeen, CloseDistance + 3f });
        yield return 0.2f;
        FramedCapture("closeup-spore-burst", lastSeen);
        yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
        yield return 1f;
        int clouds = 0;
        foreach (var z in UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>())
            if (z != null && z.gameObject.name.StartsWith(SporeCloud.Name) && (z.transform.position - lastSeen).sqrMagnitude < 9f) clouds++;
        float nearest = -1f;
        foreach (var z in UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>())
            if (z != null && z.gameObject.name.StartsWith(SporeCloud.Name))
            {
                float d = Vector3.Distance(z.transform.position, lastSeen);
                if (nearest < 0f || d < nearest) nearest = d;
            }
        Check(clouds > 0, $"closeup-spore-cloud: a spore cloud is out at the filmed spot ({clouds} within 3 m; nearest {nearest:0.0} m, last burst at {SporeCloud.LastBurstAt})");
        FramedCapture("closeup-spore-cloud", lastSeen);
        yield return 0.1f; // the kit grabs the frame at the end of a later frame: keep the scene until then
        CloseUpOff();
        Quiet(false);
        HopDriver.TestHold = false;
        Mark($"showcase: cleared {cleared} enemies first; wind-ups {UrchinSpines.WindUps}, spore bursts {SporeCloud.Bursts}, decals {Fx.Spawned}");
    }
}
