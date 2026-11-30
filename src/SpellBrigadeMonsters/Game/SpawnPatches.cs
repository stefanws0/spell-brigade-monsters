namespace SpellBrigadeMonsters.Game;

using System;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using Il2CppList = Il2CppSystem.Collections.Generic;

/// <summary>
/// Hooks into the game's spawner (findings: research/spawn-research.md):
///  - EnemySpawner.CreateEnemyTypeToPrefabDictionary (EnemySpawner.Awake): our EnemyTypes -> our prefabs, so every
///    lookup the spawner does (wave pick, elites, group spawns) resolves them;
///  - WaveConfiguration.EnemyProbabilitiesForSelectedWorld (a fresh list per call, read on every host spawn): our
///    monsters join the random pick with a configured share;
///  - EnemySpawner.SpawnEnemy: a Leapling spawn brings the rest of its pack;
///  - PlayerHealthContainer.LogPlayerDeathEvent: deaths to modded enemies are not sent to the game's analytics.
/// </summary>
[HarmonyPatch]
internal static class SpawnPatches
{
    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemySpawner), nameof(EnemySpawner.CreateEnemyTypeToPrefabDictionary))]
    private static void AfterDictionary(EnemySpawner __instance)
    {
        MonsterFactory.Tick("EnemySpawner.Awake");
        var dict = __instance.enemyTypeToPrefab;
        if (dict == null) return;
        foreach (var b in MonsterFactory.ByType.Values)
            dict[(EnemyType)b.Def.EnemyType] = b.Prefab; // indexer, never Add (Add throws on a repeat)
        ModLog.InfoOnce("dict", $"Spawner knows the monsters: {MonsterFactory.ByType.Count} added to its prefab table.");
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(WaveConfiguration), nameof(WaveConfiguration.EnemyProbabilitiesForSelectedWorld), MethodType.Getter)]
    private static void AddToWave(WaveConfiguration __instance, Il2CppList.List<WaveConfiguration.EnemyProbability> __result)
    {
        if (__result == null || !MonsterFactory.Ready) return;
        try
        {
            float total = 0f;
            foreach (var p in __result)
                if (p != null && !Monsters.IsModded((int)p.Type))
                    total += p.Probability;
            int? wave = WaveMix.WaveNumber(__instance.name);
            foreach (var b in MonsterFactory.ByType.Values)
            {
                var cfg = ModConfig.For(b.Def);
                if (!cfg.Enabled.Value) continue;
                var w = WaveMix.Weight(total, cfg.SpawnShare.Value, cfg.FromWave.Value, wave);
                if (w <= 0f) continue;
                __result.Add(new WaveConfiguration.EnemyProbability { Type = (EnemyType)b.Def.EnemyType, Probability = w });
            }
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("wave", ex, Time.realtimeSinceStartup);
        }
    }

    private static bool _inPack;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemySpawner), nameof(EnemySpawner.SpawnEnemy))]
    private static void AfterSpawn(EnemySpawner __instance, NetworkObject enemy, Vector3 position, EnemySpawnRotation enemySpawnRotation)
    {
        if (_inPack || !MonsterFactory.IsOurs(enemy, out var built) || built!.Def != Monsters.Leapling) return;
        int extra = ModConfig.LeaplingPackSize.Value - 1;
        if (extra <= 0) return;
        _inPack = true;
        try
        {
            var offsets = WaveMix.PackOffsets(extra, 0.9f * ModConfig.Leapling.VisualScale.Value, UnityEngine.Random.Range(0, int.MaxValue));
            foreach (var (x, z) in offsets)
            {
                var pos = position + new Vector3(x, 0f, z);
                if (NavMesh.SamplePosition(pos, out var hit, 2f, NavMesh.AllAreas)) pos = hit.position;
                else continue;
                __instance.SpawnEnemy(enemy, pos, enemySpawnRotation);
            }
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("pack", ex, Time.realtimeSinceStartup);
        }
        finally
        {
            _inPack = false;
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(PlayerHealthContainer), nameof(PlayerHealthContainer.LogPlayerDeathEvent))]
    private static bool SkipModdedDeathAnalytics(DamageInfo damageInfo)
    {
        var e = damageInfo?.TryCast<EnemyDamageInfo>();
        return e == null || !Monsters.IsModded((int)e.EnemyType);
    }
}
