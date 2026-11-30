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

        int count = ModConfig.UrchinSpines.Value;
        ModLog.Info($"Urchin: Spitter shooter shoots {spawner.amountOfProjectiles} projectile(s), spread {spawner.spread}, shootForward {spawner.shootForward}; " +
                    $"now {count}, spread {ModConfig.UrchinSpread.Value}.");
        spawner.amountOfProjectiles = count;
        spawner.spread = count > 1 ? ModConfig.UrchinSpread.Value : 0f;
        var cfg = spawner.projectileConfig;
        if (cfg != null) ModLog.Info($"Urchin: projectile speed {cfg.speed}, life {cfg.lifeTime} s, damage {cfg.damage}, radius {cfg.radius}.");

        var blob = spawner.projectilePrefab;
        if (blob == null)
        {
            ModLog.Warn("Urchin: the Spitter has no projectile prefab; spines keep the game's look.");
            return;
        }

        ModLog.Info($"Urchin: the Spitter's projectile: {MonsterFactory.Describe(blob.transform)}");
        var spine = UnityEngine.Object.Instantiate(blob, holder);
        spine.name = SpineName;
        Material? baseMat = null;
        foreach (var r in spine.GetComponentsInChildren<Renderer>(true))
        {
            if (baseMat == null && r.TryCast<MeshRenderer>() != null && r.sharedMaterial != null) baseMat = r.sharedMaterial;
            r.enabled = false; // the green blob, its glow and sparkles
        }

        var vis = new GameObject(SpineVisualName);
        vis.transform.SetParent(spine.transform, false);
        vis.layer = spine.layer;
        vis.AddComponent<MeshFilter>().sharedMesh = SpineMesh();
        var mr = vis.AddComponent<MeshRenderer>();
        mr.sharedMaterial = SpineMaterial(baseMat);
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        AddTrail(vis);
        spawner.projectilePrefab = spine;
        ModLog.Info($"Urchin: spine projectile ready (material shader {mr.sharedMaterial?.shader?.name ?? "none"}).");
    }

    public const float WindUp = 0.4f;

    private static Transform? UrchinVisual(Component c)
    {
        var enemy = c.GetComponentInParent<Enemy>();
        if (enemy == null || (int)enemy.enemyType != Monsters.Urchin.EnemyType || enemy.visualsRoot == null) return null;
        return enemy.visualsRoot.Find(Monsters.Urchin.Name + "_Visual");
    }

    /// <summary>The Spitter shoots without a wind-up; the urchin gets one: 0.4 s in which it swells up, bristling.</summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NullProjectileShooterAnimationPlayer), nameof(NullProjectileShooterAnimationPlayer.GetShootTelegraphDuration))]
    private static void TelegraphTime(NullProjectileShooterAnimationPlayer __instance, ref float __result)
    {
        try
        {
            if (UrchinVisual(__instance) != null) __result = Math.Max(__result, WindUp);
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spine-telegraph", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(NullProjectileShooterAnimationPlayer), nameof(NullProjectileShooterAnimationPlayer.StartTelegraph))]
    private static void Swell(NullProjectileShooterAnimationPlayer __instance)
    {
        try
        {
            var vis = UrchinVisual(__instance);
            if (vis == null) return;
            float k = ModConfig.Urchin.VisualScale.Value;
            // grows for the whole wind-up, snaps back as the spines leave (a recoil)
            Fx.Pulse(vis, new Vector3(k, k, k), 0.2f, WindUp + 0.3f, WindUp / (WindUp + 0.3f));
            WindUps++;
            ModLog.InfoOnce("urchin-windup", "Urchin: first wind-up before a shot.");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spine-swell", ex, Time.realtimeSinceStartup);
        }
    }

    public static int WindUps { get; private set; }

    /// <summary>Point the spine along its flight on every peer (the projectile itself does not turn).</summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyProjectile), nameof(EnemyProjectile.SetupInternal))]
    private static void Aim(EnemyProjectile __instance, Vector3 direction)
    {
        try
        {
            var vis = __instance.transform.Find(SpineVisualName);
            if (vis == null) return;
            var d = direction;
            d.y = 0f;
            if (d.sqrMagnitude < 1e-6f) return;
            vis.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
            var trail = vis.GetComponent<TrailRenderer>();
            if (trail != null) trail.Clear(); // a reused projectile must not streak from where it was
            Fired++;
            LastAimError = Vector3.Angle(vis.forward, d);
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("spine-aim", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>A short glowing streak behind each spine so a fan of them reads from the high camera.</summary>
    private static void AddTrail(GameObject vis)
    {
        var mat = Fx.Transparent("spine-trail", Fx.DiscTex, additive: true, vertexColors: true);
        if (mat == null) return;
        var tr = vis.AddComponent<TrailRenderer>();
        tr.sharedMaterial = mat;
        tr.time = 0.22f;
        tr.minVertexDistance = 0.05f;
        tr.widthMultiplier = 0.16f;
        tr.startColor = new Color(1f, 0.45f, 0.75f, 0.9f);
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
        const float length = 0.65f, radius = 0.08f, back = -0.28f;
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
            if (p != null && p.transform.Find(SpineVisualName) != null) n++;
        return n;
    }
}
