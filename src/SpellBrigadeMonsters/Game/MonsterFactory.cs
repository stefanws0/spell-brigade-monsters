namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Builds one inactive template prefab per monster by cloning a vanilla mob (all its gameplay components, effect
/// visualisers, sounds) and swapping its looks, stats, hitbox and navigator; then registers it with Netcode.
/// The donors come from NetworkManager's prefab lists, which exist on every peer before any lobby starts.
/// </summary>
internal static class MonsterFactory
{
    public sealed class Built
    {
        public MonsterDef Def = null!;
        public NetworkObject Prefab = null!;
        public MonsterStats Stats;
        public int Frames;
        public float Framerate;
    }

    public static readonly Dictionary<int, Built> ByType = new();
    public const string LeapVisualName = "Leapling_LeapVisual";
    private static GameObject? _holder;
    private static IntPtr _registeredOn;
    private static bool _failed;

    public static bool Ready => ByType.Count > 0;

    /// <summary>Called every frame by the runner and before StartHost/StartClient: builds and registers once.</summary>
    public static void Tick(string when)
    {
        var nm = NetworkManager.Singleton;
        if (nm == null || _failed || _registeredOn == nm.Pointer) return;
        var donors = FindDonors(nm);
        if (donors.Count == 0) return; // prefab lists not loaded yet
        if (!Ready) BuildAll(donors);
        if (!Ready) return;
        Register(nm, when);
    }

    private static Dictionary<int, NetworkObject> FindDonors(NetworkManager nm)
    {
        var found = new Dictionary<int, NetworkObject>();
        var lists = nm.NetworkConfig?.Prefabs?.NetworkPrefabsLists;
        if (lists == null) return found;
        foreach (var list in lists)
        {
            if (list == null || list.List == null) continue;
            foreach (var p in list.List)
            {
                if (p?.Prefab == null) continue;
                var enemy = p.Prefab.GetComponent<Enemy>();
                if (enemy == null) continue;
                int t = (int)enemy.enemyType;
                if (!found.ContainsKey(t) && p.Prefab.name == "Enemy_" + ((EnemyType)t).ToString())
                    found[t] = p.Prefab.GetComponent<NetworkObject>();
            }
        }

        return found;
    }

    private static void BuildAll(Dictionary<int, NetworkObject> donors)
    {
        try
        {
            _holder = new GameObject("SpellBrigadeMonsters_Templates");
            _holder.SetActive(false); // templates stay asleep; spawned copies are active as usual
            UnityEngine.Object.DontDestroyOnLoad(_holder);
            _holder.hideFlags = HideFlags.HideAndDontSave;
            foreach (var def in Monsters.All)
            {
                if (!donors.TryGetValue(def.DonorType, out var donor) || donor == null)
                {
                    ModLog.Error($"Donor {(EnemyType)def.DonorType} for the {def.Name} was not found among the game's network prefabs; it is not added.");
                    continue;
                }

                var built = Build(def, donor);
                if (built != null) ByType[def.EnemyType] = built;
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            ModLog.Error($"Building the monsters failed: {ex}");
        }

        if (!Ready) _failed = true;
    }

    private static Built? Build(MonsterDef def, NetworkObject donor)
    {
        var cfg = ModConfig.For(def);
        var assets = MonsterAssets.Load(def.Name);
        if (assets == null) return null;
        ModLog.Step($"MonsterFactory: cloning {donor.name} for {def.Name}");
        var go = UnityEngine.Object.Instantiate(donor.gameObject, _holder!.transform);
        go.name = def.PrefabName;

        var enemy = go.GetComponent<Enemy>();
        var health = go.GetComponent<EnemyHealthContainer>();
        var nav = go.GetComponent<EnemyNavigationController>();
        var xp = go.GetComponent<EnemySpawnPickupsOnDeath>();
        var donorEnemy = donor.GetComponent<Enemy>();

        // ---- looks: the "<Donor>_Visual" child under VisualsRoot holds MeshFilter + MeshRenderer + VertexAnimationSpeedHandler
        var visual = FindVisual(enemy.visualsRoot);
        if (visual == null) throw new InvalidOperationException($"{donor.name} has no MeshFilter under its VisualsRoot: {Describe(go.transform)}");
        visual.name = def.Name + "_Visual";
        if (Fx.Layer < 0) Fx.Layer = visual.gameObject.layer; // effects draw on the layer the mob visuals use
        var filter = visual.GetComponent<MeshFilter>();
        var renderer = visual.GetComponent<MeshRenderer>();
        filter.sharedMesh = assets.Mesh;
        renderer.sharedMaterial = MonsterAssets.BuildMaterial(renderer.sharedMaterial, def.Name, assets);
        float scale = cfg.VisualScale.Value;
        visual.transform.localPosition = Vector3.zero;
        visual.transform.localScale = new Vector3(scale, scale, scale);
        if (def == Monsters.Leapling) AddLeapVisual(enemy.visualsRoot, visual, renderer);
        if (def != Monsters.Leapling && def != Monsters.Shellsnail) ModLog.Info($"{def.Name}: {donor.name} looks like: {Describe(go.transform)}");
        if (def == Monsters.Urchin) UrchinSpines.Setup(go, _holder.transform);
        if (def == Monsters.Sporecap) SporeCloud.Setup(go, _holder.transform);

        // ---- hitbox: one trigger sphere on the root, like every vanilla mob
        var d = assets.Data;
        var (radius, cy) = HitboxFit.Fit(d.Scale[1] + d.Center[1], d.Scale[2] * 2f, d.Scale[0] * 2f, scale);
        var sphere = go.GetComponent<SphereCollider>();
        float donorRadius = 0.3f;
        if (sphere != null)
        {
            donorRadius = sphere.radius;
            sphere.radius = radius;
            sphere.center = new Vector3(0f, cy, 0f);
        }

        // ---- stats
        float donorSpeed = 2.52f;
        var donorNav = nav != null ? nav.navigatorPrefab : null;
        var donorAgent = donorNav != null ? donorNav.GetComponent<NavMeshAgent>() : null;
        if (donorAgent != null) donorSpeed = donorAgent.speed;
        var stats = MonsterStats.From(health.maxHealth, donorEnemy.contactDamage, donorSpeed, xp != null ? xp.numberOfExperience : 1f,
            cfg.HealthMultiplier.Value, cfg.DamageMultiplier.Value, cfg.SpeedMultiplier.Value, cfg.ExperienceMultiplier.Value);
        enemy.enemyType = (EnemyType)def.EnemyType;
        enemy.contactDamage = stats.ContactDamage;
        health.maxHealth = stats.MaxHealth;
        if (xp != null) xp.numberOfExperience = stats.Experience;

        // ---- navigator (host only at runtime): own copy so speed and size are ours, the donor's stays untouched
        if (donorNav != null)
        {
            var navCopy = UnityEngine.Object.Instantiate(donorNav, _holder.transform);
            navCopy.name = def.PrefabName + "_Navigator";
            var agent = navCopy.GetComponent<NavMeshAgent>();
            if (agent != null)
            {
                agent.speed = stats.Speed;
                // the Leapling hops: it must stop and go within a few frames (HopDriver), not ease in over a second
                if (def == Monsters.Leapling) agent.acceleration = Mathf.Max(agent.acceleration, 250f);
                agent.radius = agent.radius * Mathf.Clamp(radius / Mathf.Max(0.05f, donorRadius), 0.5f, 3f);
            }

            nav!.navigatorPrefab = navCopy;
        }

        try
        {
            var hv = go.GetComponentInChildren<HitEffectVisualizer>(true);
            if (hv == null) ModLog.Info($"{def.Name}: no hit effect component on the donor.");
            else
                ModLog.Info($"{def.Name}: hit effect on '{(hv.visualTransform != null ? hv.visualTransform.name : "none")}', squash {hv.scaleAmount:0.##} for {hv.scaleDuration:0.##} s, " +
                            $"{(hv.flashableRenderers != null ? hv.flashableRenderers.Count : 0)} flashing renderer(s), points at our model: {hv.visualTransform == visual}.");
        }
        catch (Exception ex)
        {
            ModLog.Info($"{def.Name}: hit effect probe failed: {ex.Message}");
        }

        var no = go.GetComponent<NetworkObject>();
        no.GlobalObjectIdHash = def.PrefabHash; // re-checked against the game's prefabs in Register
        ModLog.Info($"{def.Name} (EnemyType {def.EnemyType}) built from {donor.name}: base HP {stats.MaxHealth:0}, contact damage {stats.ContactDamage:0}, " +
                    $"speed {stats.Speed:0.00} m/s, XP {stats.Experience:0}, hitbox r {radius:0.00} m, scale {scale:0.##}.");
        return new Built { Def = def, Prefab = no, Stats = stats, Frames = d.Frames, Framerate = d.Framerate };
    }

    /// <summary>
    /// The Leapling's charge-up leap clip: a second, hidden model next to the main one (a sibling, so the game's
    /// animation-speed handler on the main model leaves it alone). FrogMotion shows it during a leap.
    /// </summary>
    private static void AddLeapVisual(Transform visualsRoot, Transform visual, MeshRenderer main)
    {
        var clip = MonsterAssets.Load("Leapling_leap");
        if (clip == null)
        {
            ModLog.Error("Leapling_leap.sbm is missing: Leaplings will not leap.");
            return;
        }

        if (clip.Data.Frames != HopMotion.LeapFrames || Math.Abs(clip.Data.Framerate - HopMotion.Framerate) > 0.01f)
            ModLog.Warn($"Leapling_leap.sbm has {clip.Data.Frames} frames at {clip.Data.Framerate} fps; the mod expects {HopMotion.LeapFrames} at {HopMotion.Framerate}.");
        var go = new GameObject(LeapVisualName);
        go.layer = visual.gameObject.layer;
        go.transform.SetParent(visualsRoot, false);
        go.transform.localPosition = visual.localPosition;
        go.transform.localRotation = visual.localRotation;
        go.transform.localScale = visual.localScale;
        go.AddComponent<MeshFilter>().sharedMesh = clip.Mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = MonsterAssets.BuildClipMaterial(main.sharedMaterial, "Leapling_leap", clip);
        r.shadowCastingMode = main.shadowCastingMode;
        r.receiveShadows = main.receiveShadows;
        r.renderingLayerMask = main.renderingLayerMask;
        r.enabled = false;
        ModLog.Info($"Leapling: leap clip ready ({clip.Data.Frames} frames, {clip.Data.LoopSeconds:0.00} s).");
    }

    /// <summary>One line per transform: path, active flag and component types (for the log, to see a donor's build).</summary>
    public static string Describe(Transform root, int depth = 0)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(' ', depth * 2).Append(root.name).Append(root.gameObject.activeSelf ? "" : " (off)").Append(" [");
        foreach (var c in root.GetComponents<Component>())
            if (c != null) sb.Append(c.GetIl2CppType().Name).Append(' ');
        sb.Append(']');
        if (depth > 4) return sb.ToString();
        for (int i = 0; i < root.childCount; i++) sb.Append(" | ").Append(Describe(root.GetChild(i), depth + 1));
        return sb.ToString();
    }

    private static Transform? FindVisual(Transform? root)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            var c = root.GetChild(i);
            if (c.GetComponent<MeshFilter>() != null && c.GetComponent<MeshRenderer>() != null) return c;
        }

        return null;
    }

    private static void Register(NetworkManager nm, string when)
    {
        if (nm.IsListening)
            ModLog.WarnOnce("late", "The network was already running when the monsters were registered; co-op joins may be refused until the game restarts.");
        var taken = TakenHashes(nm);
        foreach (var b in ByType.Values)
        {
            try
            {
                taken.Remove(b.Prefab.GlobalObjectIdHash);
                var hash = Ids.PickFreeHash(b.Def.HashSeed, taken);
                if (hash != b.Def.PrefabHash) ModLog.Warn($"{b.Def.Name}: prefab hash {b.Def.PrefabHash} is taken; using {hash}.");
                b.Prefab.GlobalObjectIdHash = hash;
                taken.Add(hash);
                ModLog.Step($"NetworkSetup: AddNetworkPrefab {b.Def.Name}");
                nm.AddNetworkPrefab(b.Prefab.gameObject);
                ModLog.Info($"{b.Def.Name} registered with Netcode ({when}), GlobalObjectIdHash {hash}.");
            }
            catch (Exception ex)
            {
                ModLog.Error($"Could not register the {b.Def.Name} with Netcode: {ex}");
            }
        }

        _registeredOn = nm.Pointer;
    }

    private static HashSet<uint> TakenHashes(NetworkManager nm)
    {
        var taken = new HashSet<uint>();
        var lists = nm.NetworkConfig?.Prefabs?.NetworkPrefabsLists;
        if (lists == null) return taken;
        foreach (var list in lists)
        {
            if (list == null || list.List == null) continue;
            foreach (var p in list.List)
            {
                var no = p?.Prefab != null ? p.Prefab.GetComponent<NetworkObject>() : null;
                if (no != null) taken.Add(no.GlobalObjectIdHash);
            }
        }

        return taken;
    }

    public static bool IsOurs(NetworkObject? prefab, out Built? built)
    {
        built = null;
        if (prefab == null) return false;
        foreach (var b in ByType.Values)
            if (b.Prefab.Pointer == prefab.Pointer)
            {
                built = b;
                return true;
            }

        return false;
    }
}
