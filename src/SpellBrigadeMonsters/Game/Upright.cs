namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using SpellBrigadeMonsters.Core;
using UnityEngine;

/// <summary>
/// Keeps our walking monsters' models standing up. Self-test rounds on 30 Nov caught the Shellsnail lying on its
/// side or upside down later in a run (the Snipjaw it is cloned from leans or tumbles in ways that suit the Snipjaw's
/// own model, not ours). Every frame, after the game's own updates, a tilted model is set upright again (its heading
/// kept), and the first time each one tilts the transforms above it are logged so the cause can be found.
/// Runs on every peer (it only touches the local model). The Leapling is left alone: FrogMotion draws it.
/// </summary>
[HarmonyPatch]
internal static class Upright
{
    private sealed class Mob
    {
        public GameObject VisualGo = null!;
        public Transform Root = null!;
        public Transform Visual = null!;
        public string Name = "";
        public bool Logged;
    }

    private static readonly Dictionary<IntPtr, Mob> Mobs = new();
    private static readonly List<IntPtr> Dead = new();
    public const float MaxTilt = 12f;

    /// <summary>Self-test: the largest tilt (degrees) seen before correcting, and how often a model was corrected.</summary>
    public static float WorstTilt { get; private set; }
    public static int Corrections { get; private set; }
    public static int Count => Mobs.Count;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkSpawn))]
    private static void OnSpawn(EnemyNavigationController __instance)
    {
        try
        {
            var enemy = __instance.GetComponent<Enemy>();
            if (enemy == null) return;
            int t = (int)enemy.enemyType;
            if (!Monsters.IsModded(t) || t == Monsters.Leapling.EnemyType) return;
            MonsterDef? def = null;
            foreach (var d in Monsters.All) if (d.EnemyType == t) def = d;
            if (def == null || enemy.visualsRoot == null) return;
            var visual = enemy.visualsRoot.Find(def.Name + "_Visual");
            if (visual == null) return;
            Mobs[__instance.Pointer] = new Mob { Root = __instance.transform, Visual = visual, VisualGo = visual.gameObject, Name = def.Name };
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("upright-spawn", ex, Time.realtimeSinceStartup);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(EnemyNavigationController), nameof(EnemyNavigationController.OnNetworkDespawn))]
    private static void OnDespawn(EnemyNavigationController __instance) => Mobs.Remove(__instance.Pointer);

    /// <summary>The visual of the nearest live modded mob of this kind within max metres (flat distance).</summary>
    public static Transform? Nearest(string name, Vector3 at, float max)
    {
        Transform? best = null;
        float bestD = max * max;
        foreach (var kv in Mobs)
        {
            var m = kv.Value;
            if (m.Name != name || m.Root == null || m.Root.WasCollected || m.Visual == null || m.Visual.WasCollected) continue;
            var d = m.Root.position - at;
            d.y = 0f;
            if (d.sqrMagnitude < bestD) { bestD = d.sqrMagnitude; best = m.Visual; }
        }
        return best;
    }

    public static bool Any(string name)
    {
        foreach (var kv in Mobs) if (kv.Value.Name == name) return true;
        return false;
    }

    public static void LateTick()
    {
        if (Mobs.Count == 0) return;
        foreach (var kv in Mobs)
        {
            var m = kv.Value;
            if (m.Visual == null || m.Visual.WasCollected || m.Root == null || m.Root.WasCollected)
            {
                Dead.Add(kv.Key);
                continue;
            }

            if (!m.VisualGo.activeInHierarchy) continue;
            float tilt = Vector3.Angle(m.Visual.up, Vector3.up);
            if (tilt <= MaxTilt) continue;
            if (tilt > WorstTilt) WorstTilt = tilt;
            Corrections++;
            if (!m.Logged)
            {
                m.Logged = true;
                ModLog.Warn($"{m.Name} model tilted {tilt:0} deg; set upright again. Transforms: {Chain(m.Visual, m.Root)}");
            }

            var fwd = m.Visual.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f)
            {
                fwd = m.Root.forward;
                fwd.y = 0f;
            }

            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            m.Visual.rotation = Quaternion.LookRotation(fwd.normalized, Vector3.up);
        }

        foreach (var k in Dead) Mobs.Remove(k);
        Dead.Clear();
    }

    private static string Chain(Transform from, Transform root)
    {
        var sb = new StringBuilder();
        for (var t = from; t != null; t = t.parent)
        {
            sb.Append($"{t.name} local {t.localEulerAngles} world-up tilt {Vector3.Angle(t.up, Vector3.up):0}; ");
            if (t == root) break;
        }

        return sb.ToString();
    }

    public static void Clear() => Mobs.Clear();
}
