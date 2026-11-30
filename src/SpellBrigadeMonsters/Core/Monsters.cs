namespace SpellBrigadeMonsters.Core;

using System;
using System.Collections.Generic;
using System.Text;

/// <summary>The creatures and everything every co-op peer must agree on.</summary>
public sealed class MonsterDef
{
    public string Name { get; init; } = "";

    /// <summary>EnemyType value (the game's own are 0..43).</summary>
    public int EnemyType { get; init; }

    /// <summary>The vanilla EnemyType whose prefab is cloned (components, effects, sounds, navigator).</summary>
    public int DonorType { get; init; }

    public string PrefabName => "Enemy_" + Name;
    public string HashSeed => "com.stefanws0.spellbrigademonsters/" + PrefabName;
    public uint PrefabHash => Ids.Fnv1a(HashSeed);
}

public static class Monsters
{
    public const int Crabling = 0;
    public const int Snipjaw = 3;
    public const int Spitter = 8;
    public const int Stinkbug = 20;

    /// <summary>Slow tank: a fat snail with a spiked shell.</summary>
    public static readonly MonsterDef Shellsnail = new() { Name = "Shellsnail", EnemyType = 1000, DonorType = Snipjaw };

    /// <summary>Fast frog-like hopper that arrives in packs.</summary>
    public static readonly MonsterDef Leapling = new() { Name = "Leapling", EnemyType = 1001, DonorType = Crabling };

    /// <summary>Ranged: a spiky ball on four legs that stays back and shoots a fan of spines (the Spitter's shooter).</summary>
    public static readonly MonsterDef Urchin = new() { Name = "Urchin", EnemyType = 1002, DonorType = Spitter };

    /// <summary>Walking mushroom that bursts into a lingering spore cloud when it dies (the Stinkbug's death cloud).</summary>
    public static readonly MonsterDef Sporecap = new() { Name = "Sporecap", EnemyType = 1003, DonorType = Stinkbug };

    public static readonly MonsterDef[] All = { Shellsnail, Leapling, Urchin, Sporecap };

    /// <summary>Every EnemyType at or above this is a modded one (kept out of analytics).</summary>
    public const int FirstModdedType = 1000;

    public static bool IsModded(int enemyType) => enemyType >= FirstModdedType;
}

public static class Ids
{
    public static uint Fnv1a(string s)
    {
        uint h = 2166136261;
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            h ^= b;
            h *= 16777619;
        }

        return h;
    }

    /// <summary>
    /// The prefab hash, re-salted until it differs from every hash in use (game prefabs and the hashes already picked
    /// for our other monster). Every peer with the same game version sees the same lists, so all pick the same value.
    /// </summary>
    public static uint PickFreeHash(string seed, ICollection<uint> taken)
    {
        uint h = Fnv1a(seed);
        for (int salt = 1; h == 0 || taken.Contains(h); salt++) h = Fnv1a(seed + "#" + salt);
        return h;
    }
}

/// <summary>Stats of a monster from its donor's prefab values and the config multipliers.</summary>
public readonly struct MonsterStats
{
    public float MaxHealth { get; init; }
    public float ContactDamage { get; init; }
    public float Speed { get; init; }
    public float Experience { get; init; }

    public static MonsterStats From(float donorHealth, float donorDamage, float donorSpeed, float donorXp,
        float healthMul, float damageMul, float speedMul, float xpMul) => new()
    {
        MaxHealth = Math.Max(1f, donorHealth * healthMul),
        ContactDamage = Math.Max(0f, donorDamage * damageMul),
        Speed = Math.Max(0.1f, donorSpeed * speedMul),
        // XP drops are whole orbs in practice; never less than one
        Experience = Math.Max(1f, (float)Math.Round(donorXp * xpMul, MidpointRounding.AwayFromZero)),
    };
}

/// <summary>Fits the root SphereCollider (the hitbox spells and contact use) to a creature's size.</summary>
public static class HitboxFit
{
    /// <summary>
    /// height / length / width of the animated mesh (all frames), times the visual scale. The game's mobs use one
    /// sphere a bit smaller than the body (Crabling 0.67 m tall: r 0.30 at y 0.40; Snipjaw 1.63 m: r 0.65 at y 0.50),
    /// so: radius = 0.85 x half the smaller of height and length, raised off the ground by the radius.
    /// </summary>
    public static (float radius, float centerY) Fit(float height, float length, float width, float scale)
    {
        float r = 0.85f * 0.5f * Math.Min(height, Math.Max(length, width)) * scale;
        float cy = Math.Min(r, height * scale * 0.5f);
        return (r, cy);
    }
}
