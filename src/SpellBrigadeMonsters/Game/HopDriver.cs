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
        public float NextLeapAt;
        public bool Leaping;
        public float LastPhase;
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
            Hoppers[__instance.Pointer] = new Hopper { Nav = __instance, Base = __instance.GetSpeedMultiplier(), NextLeapAt = Time.time + NextCooldown() };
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
        float phase = HopMotion.Phase(Time.timeSinceLevelLoad, built.Framerate, built.Frames);
        float factor = HopMotion.SpeedFactor(phase);
        bool leapOn = ModConfig.LeapEnabled.Value;
        foreach (var kv in Hoppers)
        {
            var h = kv.Value;
            if (h.Nav == null || h.Nav.WasCollected)
            {
                Dead.Add(kv.Key);
                continue;
            }

            // a leap: one hop, chosen just before take-off, that goes LeapSpeedBoost times as fast (and so as far)
            if (phase < h.LastPhase) h.Leaping = false; // new cycle
            h.LastPhase = phase;
            if (leapOn && !h.Leaping && Time.time >= h.NextLeapAt && phase >= 0.12f && phase < HopMotion.PushStart)
            {
                float d = NearestPlayerDistance(h.Nav.transform.position);
                if (d >= ModConfig.LeapMinDistance.Value && d <= ModConfig.LeapMaxDistance.Value)
                {
                    h.Leaping = true;
                    _leaps++;
                    if (_leaps <= 3) ModLog.Info($"Leap {_leaps}: a Leapling leaps at a player {d:0.0} m away.");
                    h.NextLeapAt = Time.time + NextCooldown();
                }
            }

            float boost = h.Leaping && phase >= HopMotion.PushStart && phase < HopMotion.SlideEnd ? ModConfig.LeapSpeedBoost.Value : 1f;
            float cur = h.Nav.GetSpeedMultiplier();
            if (!float.IsNaN(h.Written) && Math.Abs(cur - h.Written) > 1e-4f) h.Base = cur; // the game changed it (slow, freeze ...)
            float want = h.Base * factor * boost;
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

    private static int _leaps;

    private static float NextCooldown() => ModConfig.LeapCooldown.Value * UnityEngine.Random.Range(0.75f, 1.25f);

    private static float NearestPlayerDistance(Vector3 from)
    {
        float best = float.MaxValue;
        var players = GameplayPlayerManager.Instance != null ? GameplayPlayerManager.Instance.AlivePlayers : null;
        if (players == null) return best;
        foreach (var p in players)
        {
            if (p == null) continue;
            var d = p.transform.position - from;
            d.y = 0f;
            best = Mathf.Min(best, d.magnitude);
        }

        return best;
    }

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
