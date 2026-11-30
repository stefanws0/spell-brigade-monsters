namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Host only: makes Leaplings move in hops that match their animation (still while sitting, fast in the air) instead
/// of gliding at a constant speed. Each frame it sets the navigator's speed multiplier to (the game's own multiplier,
/// e.g. a slow) x HopMotion.SpeedFactor(animation phase). The phase is computed the way the vertex-animation shader
/// computes its frame: Time.timeSinceLevelLoad x framerate. If something else changes the multiplier in between, that
/// value is taken as the game's new own multiplier.
/// </summary>
[HarmonyPatch]
internal static class HopDriver
{
    private sealed class Hopper
    {
        public EnemyNavigationController Nav = null!;
        public float Base = 1f;
        public float Written = float.NaN;
    }

    private static readonly Dictionary<IntPtr, Hopper> Hoppers = new();
    private static readonly List<IntPtr> Dead = new();

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            if (!__instance.IsServer) return;
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null || (int)enemy.enemyType != Monsters.Leapling.EnemyType) return;
            Hoppers[__instance.Pointer] = new Hopper { Nav = __instance, Base = __instance.GetSpeedMultiplier() };
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("hop-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance) => Hoppers.Remove(__instance.Pointer);

    public static void Tick()
    {
        if (Hoppers.Count == 0) return;
        if (!MonsterFactory.ByType.TryGetValue(Monsters.Leapling.EnemyType, out var built)) return;
        float factor = HopMotion.SpeedFactor(HopMotion.Phase(Time.timeSinceLevelLoad, built.Framerate, built.Frames));
        foreach (var kv in Hoppers)
        {
            var h = kv.Value;
            if (h.Nav == null || h.Nav.WasCollected)
            {
                Dead.Add(kv.Key);
                continue;
            }

            float cur = h.Nav.GetSpeedMultiplier();
            if (!float.IsNaN(h.Written) && Math.Abs(cur - h.Written) > 1e-4f) h.Base = cur; // the game changed it (slow, freeze ...)
            float want = h.Base * factor;
            if (float.IsNaN(h.Written) || Math.Abs(want - h.Written) > 1e-4f)
            {
                h.Nav.SetSpeedMultiplier(want);
                h.Written = want;
            }
        }

        Trace(factor);
        foreach (var k in Dead) Hoppers.Remove(k);
        Dead.Clear();
    }

    public static void Clear() => Hoppers.Clear();

    // ---- one-shot check for the log: how the first Leapling actually moves over its first 2 s (no screen needed)
    private static IntPtr _traced;
    private static float _traceStart;
    private static Vector3 _lastPos;
    private static readonly System.Text.StringBuilder TraceText = new();

    private static void Trace(float factor)
    {
        if (_traced == IntPtr.Zero)
        {
            foreach (var kv in Hoppers)
            {
                if (kv.Value.Nav == null || kv.Value.Nav.WasCollected) continue;
                _traced = kv.Key;
                _traceStart = Time.time;
                _lastPos = kv.Value.Nav.transform.position;
                break;
            }

            return;
        }

        if (_traceStart < 0f || !Hoppers.TryGetValue(_traced, out var h) || h.Nav == null || h.Nav.WasCollected) return;
        var p = h.Nav.transform.position;
        float dt = Time.deltaTime;
        if (dt > 0f) TraceText.Append($"{factor:0.0}/{(p - _lastPos).magnitude / dt:0.0} ");
        _lastPos = p;
        if (Time.time - _traceStart > 2f)
        {
            ModLog.Info($"Hop check, first Leapling, speed factor / actual speed m/s per frame: {TraceText}");
            _traceStart = -1f;
        }
    }
}
