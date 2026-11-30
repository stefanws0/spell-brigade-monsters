namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using UnityEngine;

/// <summary>
/// Every peer: lifts a Leapling's model through a high arc while it leaps. No network message is needed: each peer
/// watches the Leapling's own (synced) movement, and a burst well above normal hop speed is a leap.
/// </summary>
[HarmonyPatch]
internal static class LeapVisual
{
    private sealed class Frog
    {
        public Transform Root = null!;
        public Transform Visual = null!;
        public Vector3 LastPos;
        public float Speed;
        public float ArcStart = -1f;
        public float BaseY;
    }

    private const float ArcSeconds = 0.42f; // push + air of one hop (0.2..0.8 of 0.7 s)
    private static readonly Dictionary<IntPtr, Frog> Frogs = new();
    private static readonly List<IntPtr> Gone = new();

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null || (int)enemy.enemyType != Monsters.Leapling.EnemyType || enemy.visualsRoot == null) return;
            var visual = enemy.visualsRoot.Find(Monsters.Leapling.Name + "_Visual");
            if (visual == null) return;
            Frogs[__instance.Pointer] = new Frog { Root = __instance.transform, Visual = visual, LastPos = __instance.transform.position, BaseY = visual.localPosition.y };
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("leap-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance)
    {
        if (!Frogs.TryGetValue(__instance.Pointer, out var f)) return;
        Frogs.Remove(__instance.Pointer);
        if (f.Visual != null && !f.Visual.WasCollected) f.Visual.localPosition = new Vector3(f.Visual.localPosition.x, f.BaseY, f.Visual.localPosition.z);
    }

    public static void Tick()
    {
        if (Frogs.Count == 0) return;
        if (!MonsterFactory.ByType.TryGetValue(Monsters.Leapling.EnemyType, out var built)) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        float air = built.Stats.Speed * HopMotion.SpeedFactor(0.5f); // normal in-air speed
        float boost = Mathf.Max(1.2f, ModConfig.LeapSpeedBoost.Value);
        float trigger = air * (1f + 0.5f * (boost - 1f)); // halfway between a hop and a leap
        float height = ModConfig.LeapHeight.Value;
        foreach (var kv in Frogs)
        {
            var f = kv.Value;
            if (f.Root == null || f.Root.WasCollected || f.Visual == null || f.Visual.WasCollected)
            {
                Gone.Add(kv.Key);
                continue;
            }

            var p = f.Root.position;
            var d = p - f.LastPos;
            d.y = 0f;
            f.LastPos = p;
            float v = d.magnitude / dt;
            f.Speed += (v - f.Speed) * Mathf.Clamp01(dt / 0.05f);
            float now = Time.time;
            if (f.ArcStart < 0f && f.Speed > trigger)
            {
                f.ArcStart = now;
                ModLog.InfoOnce("leap-arc", $"Leap arc shown (speed {f.Speed:0.0} m/s, trigger {trigger:0.0}).");
            }
            float lift = 0f;
            if (f.ArcStart >= 0f)
            {
                float s = (now - f.ArcStart) / ArcSeconds;
                if (s >= 1f)
                {
                    if (f.Speed < air) f.ArcStart = -1f; // ready for the next leap once it has slowed down
                }
                else lift = height * 4f * s * (1f - s);
            }

            var lp = f.Visual.localPosition;
            f.Visual.localPosition = new Vector3(lp.x, f.BaseY + lift, lp.z);
        }

        foreach (var k in Gone) Frogs.Remove(k);
        Gone.Clear();
    }
}
