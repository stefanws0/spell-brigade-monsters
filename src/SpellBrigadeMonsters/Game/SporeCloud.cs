namespace SpellBrigadeMonsters.Game;

using System;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using UnityEngine;

/// <summary>
/// The Sporecap's death cloud: the Stinkbug's own (EnemyLocalSpawnOnDeath spawns a StinkbugDamageZone on every peer),
/// but our copy of it, recoloured from the stink's pale blue to a lilac spore haze that suits the mushroom.
/// </summary>
[HarmonyPatch]
internal static class SporeCloud
{
    private static float _radius = 2f, _life = 4f;
    public static int Bursts { get; private set; }
    public const string Name = "Sporecap_SporeCloud";
    private static readonly Color Spore = new(0.74f, 0.30f, 0.95f); // warm purple: must not read as frost

    public static void Setup(GameObject sporecap, Transform holder)
    {
        var spawn = sporecap.GetComponent<EnemyLocalSpawnOnDeath>();
        var cloud = spawn != null ? spawn.prefabToInstantiateOnDeath : null;
        if (cloud == null)
        {
            ModLog.Warn("Sporecap: its Stinkbug clone spawns nothing on death; it has no spore cloud.");
            return;
        }

        ModLog.Info($"Sporecap: the Stinkbug's death cloud: {MonsterFactory.Describe(cloud.transform)}");
        var copy = UnityEngine.Object.Instantiate(cloud, holder);
        copy.name = Name;
        int systems = 0, mats = 0;
        foreach (var ps in copy.GetComponentsInChildren<ParticleSystem>(true))
        {
            try
            {
                var main = ps.main;
                float a = main.startColor.color.a;
                main.startColor = new ParticleSystem.MinMaxGradient(new Color(Spore.r, Spore.g, Spore.b, a));
                // the colour-over-life gradient multiplies in too (round 22: still frost blue-white): keep its
                // alpha, make its colour white so only our tint is left
                var col = ps.colorOverLifetime;
                if (col.enabled)
                {
                    var g = col.color.gradient;
                    if (g != null)
                    {
                        var keys = g.colorKeys;
                        for (int k = 0; k < keys.Length; k++)
                        {
                            var key = keys[k];
                            key.color = Color.white;
                            keys[k] = key;
                        }

                        var ng = new Gradient();
                        ng.SetKeys(keys, g.alphaKeys);
                        var mg = col.color;
                        mg.mode = ParticleSystemGradientMode.Gradient;
                        mg.gradient = ng;
                        col.color = mg;
                    }
                }
                systems++;
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("spore-ps", $"Sporecap: could not recolour a particle system: {ex.Message}");
            }
        }

        // the game's own particle material (URP Particles/Unlit, renders in this build, takes vertex colour): the base
        // for our ground markers, which come out dark on the default sprite material (round 23)
        foreach (var r in cloud.GetComponentsInChildren<ParticleSystemRenderer>(true))
        {
            var m0 = r.sharedMaterial;
            if (m0 != null && m0.shader != null && m0.shader.name.Contains("Particles")) { Fx.UseParticleMaterial(m0); break; }
        }

        foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
        {
            var shared = r.sharedMaterials;
            for (int i = 0; i < shared.Length; i++)
            {
                var m = shared[i];
                if (m == null) continue;
                var tinted = new Material(m) { name = m.name + " (spores)", hideFlags = HideFlags.HideAndDontSave };
                // every colour property of its shader (shader graphs name theirs freely), not only the usual names
                var sh = tinted.shader;
                var names = new System.Text.StringBuilder();
                int count = sh != null ? sh.GetPropertyCount() : 0;
                for (int pi = 0; pi < count; pi++)
                {
                    if (sh!.GetPropertyType(pi) != UnityEngine.Rendering.ShaderPropertyType.Color) continue;
                    var prop = sh.GetPropertyName(pi);
                    var c = tinted.GetColor(prop);
                    float lum = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                    tinted.SetColor(prop, new Color(Spore.r * lum, Spore.g * lum, Spore.b * lum, c.a));
                    names.Append(prop).Append(' ');
                }

                ModLog.Info($"Sporecap: cloud material '{m.name}' ({sh?.name}) colours tinted: {names}");

                shared[i] = tinted;
                mats++;
            }

            r.sharedMaterials = shared;
        }

        var zone = copy.GetComponentInChildren<StinkbugDamageZone>(true);
        if (zone != null)
        {
            _radius = zone.maxRadius;
            _life = zone.lifetime;
        }

        spawn!.prefabToInstantiateOnDeath = copy;
        ModLog.Info($"Sporecap: spore cloud ready ({systems} particle systems and {mats} materials recoloured; radius {_radius:0.0} m, {_life:0.0} s).");
    }

    /// <summary>
    /// The burst: a ring flies out to the cloud's edge, and the edge stays marked (a faint lilac ring) for as long as
    /// the cloud hurts, so its reach reads on the ground and not only as fog.
    /// </summary>
    // Round 11: a postfix on EnemyLocalSpawnOnDeath.SpawnPrefab never ran (0 bursts with 2 clouds out), so the
    // burst is found from the cloud itself: while Sporecaps are about, look for our cloud objects that were not
    // active on the last look (new, or a pooled one switched on again) and mark each one where it appears.
    private static readonly System.Collections.Generic.HashSet<IntPtr> SeenLast = new();
    private static readonly System.Collections.Generic.HashSet<IntPtr> SeenNow = new();
    private static readonly System.Collections.Generic.HashSet<IntPtr> Marked = new();
    private static float _nextLook, _sporecapSeenAt = -100f, _expectUntil = -100f;
    private const float FastLook = 0.1f, IdleLook = 1f, ExpectSeconds = 1.5f;
    private static readonly Predicate<IntPtr> NotSeenNow = p => !SeenNow.Contains(p);

    // Our cloud objects, collected as each one wakes (StinkbugDamageZone.Awake runs once per object, on its first
    // activation, pooled or not), so a look only checks these instead of searching the whole level by type (a
    // FindObjectsOfType walks every loaded object: about 4 ms, a dropped frame on a slower laptop).
    private static readonly System.Collections.Generic.Dictionary<IntPtr, StinkbugDamageZone> Zones = new();
    private static readonly System.Collections.Generic.List<IntPtr> ZonesGone = new();
    private static int _fallbacks;
    public static int HookedZones { get; private set; }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(StinkbugDamageZone), nameof(StinkbugDamageZone.Awake))]
    private static void OnZoneAwake(StinkbugDamageZone __instance)
    {
        try
        {
            if (__instance == null || !__instance.gameObject.name.StartsWith(Name)) return;
            if (Zones.TryAdd(__instance.Pointer, __instance)) HookedZones++;
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spore-awake", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>A Sporecap just died or left: its cloud is about to appear, so look every 0.1 s for a moment.</summary>
    public static void Expect()
    {
        float now = Time.time;
        _expectUntil = now + ExpectSeconds;
        _expectMarks = Bursts;
        if (_nextLook > now + FastLook) _nextLook = now;
    }

    private static int _expectMarks = -1;

    public static Vector3 LastBurstAt { get; private set; }

    public static void Tick()
    {
        try
        {
            float now = Time.time;
            if (now < _nextLook) return;
            _nextLook = now + FastLook;
            if (Upright.Any(Monsters.Sporecap.Name)) _sporecapSeenAt = now;
            if (now - _sporecapSeenAt > 3f && SeenLast.Count == 0 && Marked.Count == 0 && now >= _expectUntil) return; // no Sporecap about: nothing to look at
            SeenNow.Clear();
            foreach (var kv in Zones)
            {
                var zone = kv.Value;
                if (zone == null || zone.WasCollected) { ZonesGone.Add(kv.Key); continue; }
                if (!zone.gameObject.activeInHierarchy) continue;
                Look(zone);
            }

            foreach (var k in ZonesGone) Zones.Remove(k);
            ZonesGone.Clear();

            // safety net: a Sporecap died a moment ago and no cloud of ours woke or showed up: search the level once
            // (once per such death, not every look) and keep what it finds
            if (_expectMarks >= 0 && now >= _expectUntil - 0.5f && Bursts == _expectMarks && SeenNow.Count == 0)
            {
                _expectMarks = -1;
                foreach (var zone in UnityEngine.Object.FindObjectsOfType<StinkbugDamageZone>())
                {
                    if (zone == null || !zone.gameObject.name.StartsWith(Name)) continue;
                    if (Zones.TryAdd(zone.Pointer, zone) && _fallbacks++ < 3)
                        ModLog.Info("Sporecap: a spore cloud was found by a level search, not by its wake-up hook.");
                    Look(zone);
                }
            }

            Marked.RemoveWhere(NotSeenNow); // switched off: a pooled one may come back as a new cloud
            SeenLast.Clear();
            bool unmarked = false;
            foreach (var p in SeenNow)
            {
                SeenLast.Add(p);
                unmarked |= !Marked.Contains(p);
            }

            if (!unmarked && now >= _expectUntil) _nextLook = now + IdleLook;
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spore-look", ex, Time.realtimeSinceStartup);
        }
    }

    private static void Look(StinkbugDamageZone zone)
    {
        SeenNow.Add(zone.Pointer);
        // round 16: a cloud object also flicks on for a moment when a Sporecap spawns (the game warming its pool),
        // with no cloud drawn; a real cloud stays on, so mark it on its second look (0.1 s later)
        if (SeenLast.Contains(zone.Pointer) && !Marked.Contains(zone.Pointer))
        {
            Marked.Add(zone.Pointer);
            Burst(zone.transform.position);
        }
    }

    /// <summary>
    /// The burst: a ring flies out to the cloud's edge, and the edge stays marked (a faint lilac ring) for as long as
    /// the cloud hurts, so its reach reads on the ground and not only as fog.
    /// </summary>
    private static void Burst(Vector3 at)
    {
        float d = 2f * _radius;
        Fx.Spawn("Sporecap_Burst", Fx.Transparent("ring", Fx.RingTex), at, new Color(Spore.r, Spore.g, Spore.b, 0.95f), 0.35f, 0.4f, d, fadeIn: 0.02f, fadeOut: 0.15f);
        Fx.Spawn("Sporecap_CloudEdge", Fx.Transparent("ring", Fx.RingTex), at, new Color(Spore.r, Spore.g, Spore.b, 0.55f), _life, d, d, fadeIn: 0.3f, fadeOut: 0.6f, pulse: 0.8f);
        Bursts++;
        LastBurstAt = at;
        ModLog.InfoOnce("spore-burst", $"Sporecap: first spore burst marked at {at}.");
    }
}
