namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Small, local (every peer draws its own) readability effects made in code: flat ground decals (warning ring,
/// dust ring, blob shadow, slime) on a transparent URP Unlit material, and scale pulses. Ticked by MonstersRunner.
/// </summary>
internal static class Fx
{
    private static Mesh? _quad;
    private static Texture2D? _ring, _disc, _slime;
    private static readonly Dictionary<string, Material> Mats = new();
    private static MaterialPropertyBlock? _mpb;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    public sealed class Decal
    {
        public GameObject Go = null!;
        public SpriteRenderer Renderer = null!;
        public Color Color;
        public float Born, Life;
        public float Size0, Size1;  // diameter at birth and at the end
        public float FadeIn, FadeOut;
        public float Pulse;          // 0 = steady; >0 = flashes this many times a second
        public Func<Vector3>? Follow;  // optional: where it is each frame
        public Func<float>? Scale;     // optional: diameter multiplier each frame
        public bool Dead;
    }

    private sealed class PulseFx
    {
        public Transform T = null!;
        public Vector3 Base;
        public float Born, Life, Amount, PeakAt;
    }

    private static readonly List<Decal> Decals = new();
    private static readonly List<PulseFx> Pulses = new();

    public static int LiveDecals => Decals.Count;
    public static int Spawned { get; private set; }

    // ------------------------------------------------------------------ textures / materials

    private static Texture2D Radial(string name, Func<float, float> alpha, Func<float, float>? bright = null)
    {
        const int n = 128;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            float a = r >= 1f ? 0f : Mathf.Clamp01(alpha(r));
            float b = bright != null ? Mathf.Clamp01(bright(r)) : 1f;
            tex.SetPixel(x, y, new Color(b, b, b, a));
        }

        tex.Apply(false, true);
        tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return tex;
    }

    /// <summary>Ring: a bright 12 %-wide band at the edge and a faint fill inside (a "landing here" marker).</summary>
    public static Texture2D RingTex => Keep(ref _ring, () => Radial("SBM_Ring",
        r => Mathf.Max(Mathf.SmoothStep(0.80f, 0.83f, r) * (1f - Mathf.SmoothStep(0.95f, 0.98f, r)), 0.12f * (1f - Mathf.SmoothStep(0.8f, 0.82f, r)))));

    /// <summary>Soft disc (blob shadow, dust).</summary>
    public static Texture2D DiscTex => Keep(ref _disc, () => Radial("SBM_Disc", r => 1f - Mathf.SmoothStep(0.35f, 1f, r)));

    /// <summary>Slime puddle: solid body, brighter rim, soft outside edge.</summary>
    public static Texture2D SlimeTex => Keep(ref _slime, () => Radial("SBM_Slime",
        r => 1f - Mathf.SmoothStep(0.82f, 1f, r),
        r => 0.72f + 0.28f * Mathf.SmoothStep(0.6f, 0.85f, r)));

    // made once, rebuilt if the game ever unloads it (runtime assets must not be swept by UnloadUnusedAssets)
    private static Texture2D Keep(ref Texture2D? slot, Func<Texture2D> make)
    {
        if (slot == null || slot.WasCollected) slot = make();
        return slot;
    }

    /// <summary>URP Unlit, transparent, alpha blended (or additive), drawn on top of the ground, no depth write.</summary>
    public static Material? Transparent(string key, Texture2D tex, bool additive = false, bool vertexColors = false)
    {
        if (Mats.TryGetValue(key, out var m) && m != null) return m;
        // trails need the particle shader (it multiplies by vertex colour); decals use plain Unlit
        var shader = vertexColors
            ? Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Universal Render Pipeline/Unlit")
            : Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null)
        {
            ModLog.WarnOnce("fx-shader", "Effects: no URP Unlit shader found; ground markers are off.");
            return null;
        }

        m = new Material(shader) { name = "SBM_" + key };
        m.SetTexture("_BaseMap", tex);
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
        m.SetColor(BaseColorId, Color.white);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", additive ? 2f : 0f);
        m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)(additive ? UnityEngine.Rendering.BlendMode.One : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
        m.SetFloat("_ZWrite", 0f);
        m.SetFloat("_Cull", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3000;
        UnityEngine.Object.DontDestroyOnLoad(m);
        Mats[key] = m;
        ModLog.InfoOnce("fx-" + key, $"Effects: material {key} uses {shader.name}.");
        return m;
    }

    private static Mesh Quad()
    {
        if (_quad != null) return _quad;
        // flat on the ground (XZ), 1 m across, facing up
        _quad = new Mesh { name = "SBM_GroundQuad" };
        _quad.vertices = new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(0.5f, 0, -0.5f) };
        _quad.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
        _quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        _quad.RecalculateNormals();
        _quad.RecalculateBounds();
        UnityEngine.Object.DontDestroyOnLoad(_quad);
        return _quad;
    }

    /// <summary>A flat decal lying on the ground at `at` (y lifted 3 cm), parented to `parent` when given.</summary>
    public static GameObject? GroundQuad(string name, Material? mat, Vector3 at, float diameter, float yaw = 0f, Transform? parent = null)
    {
        if (mat == null) return null;
        var go = new GameObject(name);
        if (parent != null) go.transform.SetParent(parent, false);
        go.transform.position = at + Vector3.up * 0.03f;
        go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        go.transform.localScale = new Vector3(diameter, 1f, diameter);
        go.AddComponent<MeshFilter>().sharedMesh = Quad();
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return go;
    }

    public static void SetColor(Renderer r, Color c)
    {
        _mpb ??= new MaterialPropertyBlock();
        r.GetPropertyBlock(_mpb);
        _mpb.SetColor(BaseColorId, c);
        _mpb.SetColor(ColorId, c);
        r.SetPropertyBlock(_mpb);
    }

    // Round 16: decals on a runtime URP Unlit transparent material never showed in game (the build likely strips
    // that shader variant). Sprites do render (Loot Beams' beams are SpriteRenderers on the default sprite material),
    // so decals are sprites lying flat, tinted through SpriteRenderer.color.
    private static readonly Dictionary<string, Sprite> Sprites = new();
    private static Material? _particleBase;
    private static readonly Dictionary<string, Material> DecalMats = new();

    /// <summary>Called with a game particle material: decals are drawn with copies of it (our texture on it).</summary>
    public static void UseParticleMaterial(Material m)
    {
        if (_particleBase != null) return;
        _particleBase = m;
        ModLog.Info($"Effects: ground markers use copies of the game's '{m.name}' ({m.shader?.name}).");
    }

    private static Material? DecalMaterial(Texture2D tex)
    {
        if (_particleBase == null) return null;
        if (DecalMats.TryGetValue(tex.name, out var m) && m != null && !m.WasCollected) return m;
        m = new Material(_particleBase) { name = "SBM_Decal_" + tex.name, hideFlags = HideFlags.HideAndDontSave };
        foreach (var prop in new[] { "_BaseMap", "_MainTex" })
            if (m.HasProperty(prop)) m.SetTexture(prop, tex);
        foreach (var prop in new[] { "_BaseColor", "_Color" })
            if (m.HasProperty(prop)) m.SetColor(prop, Color.white);
        if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
        m.DisableKeyword("_EMISSION");
        if (m.HasProperty("_SoftParticlesEnabled")) m.SetFloat("_SoftParticlesEnabled", 0f);
        m.DisableKeyword("_SOFTPARTICLES_ON");
        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
        ForceAlphaBlend(m);
        DecalMats[tex.name] = m;
        return m;
    }

    /// <summary>
    /// The smoke material's own blend/colour mode, flipbook and fading made the round 24 ring a soft dark smudge:
    /// copies are set to plain alpha blending with the texture and colour used as they are. Logs what it found once.
    /// </summary>
    private static void ForceAlphaBlend(Material m)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var prop in new[] { "_Surface", "_Blend", "_ColorMode", "_FlipbookBlending", "_SoftParticlesEnabled", "_CameraFadingEnabled", "_DistortionEnabled", "_SrcBlend", "_DstBlend", "_ZWrite" })
            if (m.HasProperty(prop)) sb.Append($"{prop} {m.GetFloat(prop):0.##} ");
        sb.Append("keywords: ").Append(string.Join(" ", m.shaderKeywords));
        ModLog.InfoOnce("fx-blend", $"Effects: the smoke material had {sb}; copies now use plain alpha blending.");
        if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
        if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
        if (m.HasProperty("_ColorMode")) m.SetFloat("_ColorMode", 0f);
        if (m.HasProperty("_FlipbookBlending")) m.SetFloat("_FlipbookBlending", 0f);
        if (m.HasProperty("_CameraFadingEnabled")) m.SetFloat("_CameraFadingEnabled", 0f);
        if (m.HasProperty("_DistortionEnabled")) m.SetFloat("_DistortionEnabled", 0f);
        m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
        foreach (var kw in new[] { "_ALPHAPREMULTIPLY_ON", "_ALPHAMODULATE_ON", "_COLOROVERLAY_ON", "_COLORCOLOR_ON", "_COLORADDSUBDIFF_ON",
                     "_FLIPBOOKBLENDING_ON", "_DISTORTION_ON", "_FADING_ON", "_SOFTPARTICLES_ON", "_EMISSION" })
            m.DisableKeyword(kw);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3001;
    }

    // ------------------------------------------------------------------ crisp shapes (mesh geometry, not a texture edge)

    private static Texture2D? _white;
    private static Texture2D WhiteTex => Keep(ref _white, () =>
    {
        var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "SBM_White" };
        var px = new Color[16];
        for (int i = 0; i < 16; i++) px[i] = Color.white;
        t.SetPixels(px);
        t.Apply(false, true);
        t.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return t;
    });

    private static readonly Dictionary<string, Mesh> ShapeMeshes = new();

    /// <summary>A flat ring (inner..0.5 radius) or disc (inner 0) in XZ, 1 m across, white vertex colours.</summary>
    private static Mesh ShapeMesh(float inner)
    {
        string key = "SBM_Ring_" + Mathf.RoundToInt(inner * 1000f);
        if (ShapeMeshes.TryGetValue(key, out var mesh) && mesh != null && !mesh.WasCollected) return mesh;
        const int n = 72;
        mesh = new Mesh { name = key };
        bool disc = inner <= 0.001f;
        var v = new Vector3[disc ? n + 1 : n * 2];
        var c = new Color[v.Length];
        var uv = new Vector2[v.Length];
        var tris = new int[n * (disc ? 3 : 6)];
        for (int i = 0; i < n; i++)
        {
            float a = i * Mathf.PI * 2f / n;
            var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            if (disc) v[i] = dir * 0.5f;
            else
            {
                v[i * 2] = dir * 0.5f;
                v[i * 2 + 1] = dir * inner;
            }
        }

        if (disc) v[n] = Vector3.zero;
        for (int i = 0; i < v.Length; i++)
        {
            c[i] = Color.white;
            uv[i] = new Vector2(0.5f, 0.5f);
        }

        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            if (disc)
            {
                tris[i * 3] = n; tris[i * 3 + 1] = j; tris[i * 3 + 2] = i;
            }
            else
            {
                int o0 = i * 2, i0 = i * 2 + 1, o1 = j * 2, i1 = j * 2 + 1;
                tris[i * 6] = o0; tris[i * 6 + 1] = i0; tris[i * 6 + 2] = o1;
                tris[i * 6 + 3] = o1; tris[i * 6 + 4] = i0; tris[i * 6 + 5] = i1;
            }
        }

        mesh.vertices = v;
        mesh.colors = c;
        mesh.uv = uv;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
        ShapeMeshes[key] = mesh;
        return mesh;
    }

    public sealed class Shape
    {
        public GameObject Go = null!;
        public MeshRenderer Renderer = null!;
        public Color Color;
        public float Born, Life, Size0, Size1, FadeIn, FadeOut;
        public Func<float>? Grow; // optional: 0..1 of the way from Size0 to Size1, instead of time
    }

    private static readonly List<Shape> Shapes = new();
    public static int ShapesSpawned { get; private set; }

    /// <summary>
    /// A crisp flat ring (thickness in metres at the final size) or, with thickness 0, a filled disc, lying on the
    /// ground. Its edge is mesh geometry, so it stays sharp from the game's high camera. Size goes from size0 to size1
    /// over its life (or by `grow`), alpha fades in and out.
    /// </summary>
    public static Shape? Ring(string name, Vector3 at, Color color, float life, float size0, float size1, float thickness,
        float fadeIn = 0.08f, float fadeOut = 0.1f, Func<float>? grow = null, float lift = 0f)
    {
        var dm = DecalMaterial(WhiteTex);
        if (dm == null) return null;
        var go = new GameObject(name);
        Place(go);
        go.transform.position = at + Vector3.up * (Lift + lift);
        go.transform.localScale = new Vector3(size0, 1f, size0);
        float inner = thickness <= 0f ? 0f : Mathf.Clamp(0.5f - thickness / Mathf.Max(0.2f, size1), 0.05f, 0.49f);
        go.AddComponent<MeshFilter>().sharedMesh = ShapeMesh(inner);
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = dm;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        SetColor(r, new Color(color.r, color.g, color.b, 0f));
        var sh = new Shape { Go = go, Renderer = r, Color = color, Born = Time.time, Life = life, Size0 = size0, Size1 = size1, FadeIn = fadeIn, FadeOut = fadeOut, Grow = grow };
        Shapes.Add(sh);
        ShapesSpawned++;
        return sh;
    }

    /// <summary>Self-test: crisp shapes drawn by some camera right now.</summary>
    public static int VisibleShapes()
    {
        int n = 0;
        foreach (var sh in Shapes) if (sh.Renderer != null && !sh.Renderer.WasCollected && sh.Renderer.isVisible) n++;
        return n;
    }

    private static void TickShapes(float now)
    {
        for (int i = Shapes.Count - 1; i >= 0; i--)
        {
            var sh = Shapes[i];
            float age = now - sh.Born;
            if (sh.Go == null || sh.Go.WasCollected || age >= sh.Life)
            {
                if (sh.Go != null && !sh.Go.WasCollected) UnityEngine.Object.Destroy(sh.Go);
                Shapes.RemoveAt(i);
                continue;
            }

            float k = sh.Grow != null ? Mathf.Clamp01(sh.Grow()) : (sh.Life > 0f ? age / sh.Life : 1f);
            float size = Mathf.Lerp(sh.Size0, sh.Size1, k);
            sh.Go.transform.localScale = new Vector3(size, 1f, size);
            float a = Mathf.Min(sh.FadeIn > 0f ? age / sh.FadeIn : 1f, sh.FadeOut > 0f ? (sh.Life - age) / sh.FadeOut : 1f);
            SetColor(sh.Renderer, new Color(sh.Color.r, sh.Color.g, sh.Color.b, sh.Color.a * Mathf.Clamp01(a)));
        }
    }
    private static Material? _spriteMat;

    private static Sprite SpriteOf(Texture2D tex)
    {
        if (Sprites.TryGetValue(tex.name, out var sp) && sp != null && !sp.WasCollected && sp.texture != null) return sp;
        sp = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), tex.width); // 1 unit across
        sp.name = tex.name;
        sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
        Sprites[tex.name] = sp;
        return sp;
    }

    /// <summary>The game's default sprite material (what a new SpriteRenderer gets): renders in this build.</summary>
    public static Material? SpriteMaterial()
    {
        if (_spriteMat != null) return _spriteMat;
        var probe = new GameObject("SBM_SpriteProbe");
        _spriteMat = probe.AddComponent<SpriteRenderer>().sharedMaterial;
        UnityEngine.Object.Destroy(probe);
        ModLog.InfoOnce("fx-sprite", $"Effects: ground decals are sprites on '{(_spriteMat != null ? _spriteMat.name + " / " + _spriteMat.shader?.name : "none")}'.");
        return _spriteMat;
    }

    /// <summary>A timed ground decal: grows from size0 to size1, fades in and out, optionally follows/pulses.
    /// `mat` only says which texture (from Transparent()).</summary>
    public static Decal? Spawn(string name, Material? mat, Vector3 at, Color color, float life, float size0, float size1,
        float fadeIn = 0.08f, float fadeOut = 0.25f, float pulse = 0f, Func<Vector3>? follow = null, Func<float>? scale = null)
    {
        var tex = mat != null ? mat.GetTexture("_BaseMap")?.TryCast<Texture2D>() : null;
        if (tex == null) return null;
        var go = new GameObject(name);
        Place(go);
        go.transform.position = at + Vector3.up * Lift;
        go.transform.rotation = Quaternion.Euler(90f, UnityEngine.Random.Range(0f, 360f), 0f); // flat, facing up
        go.transform.localScale = new Vector3(size0, size0, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = SpriteOf(tex);
        var dm = DecalMaterial(tex);
        if (dm != null) sr.sharedMaterial = dm;
        sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        sr.receiveShadows = false;
        sr.color = new Color(color.r, color.g, color.b, 0f);
        var d = new Decal
        {
            Go = go, Renderer = sr, Color = color, Born = Time.time, Life = life, Size0 = size0, Size1 = size1,
            FadeIn = fadeIn, FadeOut = fadeOut, Pulse = pulse, Follow = follow, Scale = scale,
        };
        Decals.Add(d);
        Spawned++;
        return d;
    }

    // Round 18-22: sprites made in the scene on the Default layer never showed (an effects probe proved it), while
    // Loot Beams' sprites (under a DontDestroyOnLoad root) and our spine meshes (on the projectile's layer) do. So
    // decals live under a DontDestroyOnLoad root, on the layer our monsters' own visuals use.
    private static GameObject? _root;
    public static int Layer = -1;

    private static void Place(GameObject go)
    {
        if (_root == null || _root.WasCollected)
        {
            _root = new GameObject("SpellBrigadeMonsters_Fx");
            UnityEngine.Object.DontDestroyOnLoad(_root);
        }

        go.transform.SetParent(_root.transform, false);
        if (Layer >= 0) go.layer = Layer;
    }

    /// <summary>Height above the NavMesh: the painted ground sits a little above it, grass tufts higher still.</summary>
    private const float Lift = 0.08f;

    /// <summary>Self-test: four 2 m test markers round `at`, one per way of drawing, to see which shows in a capture:
    /// left = flat sprite 8 cm up, right = flat sprite 60 cm up, top = upright sprite, bottom = flat mesh quad on a
    /// copy of the sprite material. Returns them (destroy after) and a log line.</summary>
    public static (List<GameObject> objs, string info) Probe(Vector3 at)
    {
        var objs = new List<GameObject>();
        var sb = new System.Text.StringBuilder();
        var sp = SpriteOf(RingTex);
        GameObject Sprite(string n, Vector3 p, Quaternion r, Color c)
        {
            var go = new GameObject(n);
            go.transform.position = p;
            go.transform.rotation = r;
            go.transform.localScale = new Vector3(2f, 2f, 1f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sp;
            sr.color = c;
            objs.Add(go);
            return go;
        }

        // red: DDOL root, Default layer; green: scene, monster layer; blue: DDOL root + monster layer (what decals
        // now use); yellow: scene, Default layer (the old way, the control)
        var red = Sprite("SBM_Probe_DdolDefault", at + new Vector3(-2.2f, Lift, 0f), Quaternion.Euler(90f, 0f, 0f), new Color(1f, 0.1f, 0.1f, 1f));
        if (_root == null || _root.WasCollected) { _root = new GameObject("SpellBrigadeMonsters_Fx"); UnityEngine.Object.DontDestroyOnLoad(_root); }
        red.transform.SetParent(_root.transform, true);
        var green = Sprite("SBM_Probe_SceneMonsterLayer", at + new Vector3(2.2f, Lift, 0f), Quaternion.Euler(90f, 0f, 0f), new Color(0.1f, 1f, 0.1f, 1f));
        if (Layer >= 0) green.layer = Layer;
        var blue = Sprite("SBM_Probe_DdolMonsterLayer", at + new Vector3(0f, Lift, 2.2f), Quaternion.Euler(90f, 0f, 0f), new Color(0.2f, 0.4f, 1f, 1f));
        blue.transform.SetParent(_root.transform, true);
        if (Layer >= 0) blue.layer = Layer;
        var yellow = Sprite("SBM_Probe_ParticleMat", at + new Vector3(0f, Lift, -2.2f), Quaternion.Euler(90f, 0f, 0f), new Color(1f, 1f, 0.1f, 1f));
        var pm = DecalMaterial(RingTex);
        if (pm != null) yellow.GetComponent<SpriteRenderer>().sharedMaterial = pm;
        var cam = Camera.main;
        sb.Append($"camera culling mask {(cam != null ? cam.cullingMask : 0):X8}, monster layer {Layer}; ");
        foreach (var o in objs)
        {
            var r = o.GetComponent<Renderer>();
            sb.Append($"{o.name}: pos {o.transform.position}, bounds {r.bounds.size}, mat {(r.sharedMaterial != null ? r.sharedMaterial.name + "/" + r.sharedMaterial.shader?.name + " q" + r.sharedMaterial.renderQueue : "none")}; ");
        }

        // where the ground really is under `at` (a ray down from 5 m)
        if (Physics.Raycast(at + Vector3.up * 5f, Vector3.down, out var hit, 10f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            sb.Append($"ground ray hit {hit.collider.name} at y {hit.point.y:0.00} (NavMesh/at y {at.y:0.00})");
        else sb.Append("ground ray hit nothing");
        return (objs, sb.ToString());
    }

    public static string VisibilityOf(List<GameObject> objs)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var o in objs) if (o != null) sb.Append($"{o.name} visible {o.GetComponent<Renderer>().isVisible}; ");
        return sb.ToString();
    }

    /// <summary>Self-test: decals currently drawn by some camera.</summary>
    public static int VisibleDecals()
    {
        int n = 0;
        foreach (var d in Decals) if (d.Renderer != null && !d.Renderer.WasCollected && d.Renderer.isVisible && d.Renderer.color.a > 0.05f) n++;
        return n;
    }

    /// <summary>Scale `t` up by `amount` and back over `life` seconds (a swell, a recoil).</summary>
    public static void Pulse(Transform t, Vector3 baseScale, float amount, float life, float peakAt = 0.3f)
    {
        foreach (var p in Pulses)
            if (p.T == t)
            {
                p.Born = Time.time;
                p.Life = life;
                p.Amount = amount;
                p.PeakAt = peakAt;
                return;
            }

        Pulses.Add(new PulseFx { T = t, Base = baseScale, Born = Time.time, Life = life, Amount = amount, PeakAt = peakAt });
    }

    public static void Tick()
    {
        float now = Time.time;
        TickShapes(now);
        for (int i = Decals.Count - 1; i >= 0; i--)
        {
            var d = Decals[i];
            float age = now - d.Born;
            if (d.Dead || d.Go == null || d.Go.WasCollected || age >= d.Life)
            {
                if (d.Go != null && !d.Go.WasCollected) UnityEngine.Object.Destroy(d.Go);
                Decals.RemoveAt(i);
                continue;
            }

            float k = d.Life > 0f ? age / d.Life : 1f;
            float a = Mathf.Min(d.FadeIn > 0f ? age / d.FadeIn : 1f, d.FadeOut > 0f ? (d.Life - age) / d.FadeOut : 1f);
            if (d.Pulse > 0f) a *= 0.65f + 0.35f * Mathf.Cos(age * d.Pulse * Mathf.PI * 2f);
            float size = Mathf.Lerp(d.Size0, d.Size1, 1f - (1f - k) * (1f - k)) * (d.Scale != null ? d.Scale() : 1f);
            d.Go.transform.localScale = new Vector3(size, size, 1f);
            if (d.Follow != null) d.Go.transform.position = d.Follow() + Vector3.up * Lift;
            d.Renderer.color = new Color(d.Color.r, d.Color.g, d.Color.b, d.Color.a * Mathf.Clamp01(a));
        }

        for (int i = Pulses.Count - 1; i >= 0; i--)
        {
            var p = Pulses[i];
            float age = now - p.Born;
            if (p.T == null || p.T.WasCollected)
            {
                Pulses.RemoveAt(i);
                continue;
            }

            if (age >= p.Life)
            {
                p.T.localScale = p.Base;
                Pulses.RemoveAt(i);
                continue;
            }

            // swell up to the peak (eased), then a springy settle
            float u = age / p.Life, pk = Mathf.Clamp(p.PeakAt, 0.05f, 0.95f);
            float s = u < pk ? Mathf.Sin(u / pk * Mathf.PI * 0.5f) : Mathf.Cos((u - pk) / (1f - pk) * Mathf.PI * 1.5f) * (1f - u) / (1f - pk);
            p.T.localScale = p.Base * (1f + p.Amount * s);
        }
    }

    public static void Clear()
    {
        foreach (var d in Decals)
            if (d.Go != null && !d.Go.WasCollected) UnityEngine.Object.Destroy(d.Go);
        Decals.Clear();
        foreach (var sh in Shapes)
            if (sh.Go != null && !sh.Go.WasCollected) UnityEngine.Object.Destroy(sh.Go);
        Shapes.Clear();
        Pulses.Clear();
    }
}
