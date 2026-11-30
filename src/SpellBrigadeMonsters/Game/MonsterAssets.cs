namespace SpellBrigadeMonsters.Game;

using System.Collections.Generic;
using System.IO;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SpellBrigadeMonsters.Core;
using UnityEngine;

/// <summary>
/// Turns the files next to the DLL into Unity objects: the mesh (vertex order = VAT columns), the VAT texture and a
/// copy of the donor's "Shader Graphs/BakedVertexAnimation_Lit" material pointed at our textures.
/// </summary>
internal static class MonsterAssets
{
    public sealed class Loaded
    {
        public SbmFile Data = null!;
        public Mesh Mesh = null!;
        public Texture2D Vat = null!;
    }

    private static readonly Dictionary<string, Loaded?> Cache = new();

    public static string Folder => Path.GetDirectoryName(typeof(MonsterAssets).Assembly.Location) ?? ".";

    public static Loaded? Load(string name)
    {
        if (Cache.TryGetValue(name, out var c)) return c;
        Loaded? result = null;
        var path = Path.Combine(Folder, name + ".sbm");
        if (!File.Exists(path)) ModLog.Error($"{name}.sbm not found next to the DLL ({Folder}).");
        else
        {
            ModLog.Step($"MonsterAssets: {name}.sbm");
            var data = SbmFile.Parse(File.ReadAllBytes(path));
            result = new Loaded { Data = data, Mesh = BuildMesh(name, data), Vat = BuildVat(name, data) };
            ModLog.Info($"{name}: {data.VertexCount} vertices, {data.Indices.Length / 3} triangles, {data.Frames} frames at {data.Framerate:0.#} fps " +
                        $"({data.LoopSeconds:0.00} s loop), {data.Height:0.00} m tall.");
        }

        Cache[name] = result;
        return result;
    }

    private static Mesh BuildMesh(string name, SbmFile d)
    {
        int n = d.VertexCount;
        var verts = new Il2CppStructArray<Vector3>(n);
        var normals = new Il2CppStructArray<Vector3>(n);
        var uvs = new Il2CppStructArray<Vector2>(n);
        for (int i = 0; i < n; i++)
        {
            verts[i] = new Vector3(d.Positions[3 * i], d.Positions[3 * i + 1], d.Positions[3 * i + 2]);
            normals[i] = new Vector3(d.Normals[3 * i], d.Normals[3 * i + 1], d.Normals[3 * i + 2]);
            uvs[i] = new Vector2(d.Uvs[2 * i], d.Uvs[2 * i + 1]);
        }

        var tris = new Il2CppStructArray<int>(d.Indices.Length);
        for (int i = 0; i < d.Indices.Length; i++) tris[i] = d.Indices[i];
        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.normals = normals;
        mesh.uv = uvs;
        mesh.triangles = tris;
        // the shader moves the vertices; the bounds must hold every frame or the mob is culled at screen edges
        mesh.bounds = new Bounds(new Vector3(d.Center[0], d.Center[1], d.Center[2]),
            new Vector3(d.Scale[0] * 2f, d.Scale[1] * 2f, d.Scale[2] * 2f));
        mesh.hideFlags = HideFlags.HideAndDontSave;
        return mesh;
    }

    private static Texture2D BuildVat(string name, SbmFile d)
    {
        // same settings as the game's own *_move_baked textures: RGB24, linear, no mips, bilinear, repeat
        var tex = new Texture2D(d.VertexCount, d.Frames, TextureFormat.RGB24, false, true)
        {
            name = name + "_move_baked",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Repeat,
            hideFlags = HideFlags.HideAndDontSave,
        };
        tex.LoadRawTextureData((Il2CppStructArray<byte>)d.Vat);
        tex.Apply(false, true);
        return tex;
    }

    public static Texture2D? Png(string file, bool linear = false)
    {
        var path = Path.Combine(Folder, file);
        if (!File.Exists(path))
        {
            ModLog.Warn($"{file} not found next to the DLL.");
            return null;
        }

        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
        if (!ImageConversion.LoadImage(tex, (Il2CppStructArray<byte>)File.ReadAllBytes(path)))
        {
            ModLog.Error($"{file} could not be decoded.");
            return null;
        }

        tex.name = Path.GetFileNameWithoutExtension(file);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.wrapMode = TextureWrapMode.Clamp;
        return tex;
    }

    /// <summary>A copy of the donor's mob material with our textures and VAT parameters.</summary>
    public static Material BuildMaterial(Material donor, string name, Loaded a)
    {
        var m = new Material(donor) { name = name, hideFlags = HideFlags.HideAndDontSave };
        var d = a.Data;
        m.SetTexture("_AnimationTexture", a.Vat);
        var albedo = Png(name + ".png");
        if (albedo != null) m.SetTexture("_BaseMap", albedo);
        var em = Png(name + "_em.png");
        if (em != null) m.SetTexture("_EmissionMap", em);
        var dark = Png(name + "_dark.png");
        if (dark != null) m.SetTexture("_DarkColor", dark);
        var darkEm = Png(name + "_dark_em.png");
        if (darkEm != null) m.SetTexture("_DarkEmmision", darkEm);
        m.SetFloat("_Frames", d.Frames);
        m.SetFloat("_Framerate", d.Framerate);
        m.SetFloat("_VertexCount", d.VertexCount);
        m.SetFloat("_AnimationOffset", 0f);
        m.SetVector("_BakedAnimationCenter", new Vector4(d.Center[0], d.Center[1], d.Center[2], 0f));
        m.SetVector("_BakedAnimationScale", new Vector4(d.Scale[0], d.Scale[1], d.Scale[2], 0f));
        return m;
    }

    /// <summary>A copy of a monster's material that plays another of its clips (same textures, other VAT).</summary>
    public static Material BuildClipMaterial(Material main, string name, Loaded clip)
    {
        var m = new Material(main) { name = name, hideFlags = HideFlags.HideAndDontSave };
        var d = clip.Data;
        m.SetTexture("_AnimationTexture", clip.Vat);
        m.SetFloat("_Frames", d.Frames);
        m.SetFloat("_Framerate", d.Framerate);
        m.SetFloat("_VertexCount", d.VertexCount);
        m.SetFloat("_AnimationOffset", 0f);
        m.SetVector("_BakedAnimationCenter", new Vector4(d.Center[0], d.Center[1], d.Center[2], 0f));
        m.SetVector("_BakedAnimationScale", new Vector4(d.Scale[0], d.Scale[1], d.Scale[2], 0f));
        return m;
    }
}
