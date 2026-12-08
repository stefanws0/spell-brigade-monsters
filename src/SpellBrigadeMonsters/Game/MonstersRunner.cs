namespace SpellBrigadeMonsters.Game;

using System;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The mod's only injected MonoBehaviour (IL2CPP needs the IntPtr constructor), on BepInEx's persistent manager
/// object. Builds/registers the monsters as soon as the game's prefab lists exist and runs the debug hotkey.
/// </summary>
public class MonstersRunner : MonoBehaviour
{
    public MonstersRunner(IntPtr ptr) : base(ptr)
    {
    }

    public void Update()
    {
        var real = Time.realtimeSinceStartup;
        try
        {
            MonsterFactory.Tick("first frames");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("factory", ex, real);
        }

        try
        {
            Sounds.Tick(Time.unscaledTime);
            ShaderClock.Tick();
            LeapNet.EnsureHandler();
            HopDriver.Tick();
            FrogMotion.Tick();
            SnailTrail.Tick();
            SporeCloud.Tick();
            SporecapBurst.Tick();
            UrchinSpines.Tick();
            Fx.Tick();
            if (Time.frameCount % 300 == 0) SnailTrail.Prune();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("hop", ex, real);
        }

        if (!ModConfig.DebugHotkey.Value) return;
        try
        {
            DebugSpawn();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("debug", ex, real);
        }
    }

    private static void DebugSpawn()
    {
        var k = Keyboard.current;
        if (k == null || !k.mKey.wasPressedThisFrame) return;
        if (!(k.leftCtrlKey.isPressed || k.rightCtrlKey.isPressed) || !(k.leftShiftKey.isPressed || k.rightShiftKey.isPressed)) return;
        var nm = NetworkManager.Singleton;
        var spawner = EnemySpawner.Instance;
        if (nm == null || !nm.IsServer || spawner == null)
        {
            ModLog.Info("Debug spawn: only the host can spawn, during a run.");
            return;
        }

        var players = GameplayPlayerManager.Instance != null ? GameplayPlayerManager.Instance.AlivePlayers : null;
        GameplayPlayer? me = null;
        if (players != null)
            foreach (var p in players)
                if (p != null && p.OwnerClientId == nm.LocalClientId)
                    me = p;
        if (me == null)
        {
            ModLog.Info("Debug spawn: no living local player.");
            return;
        }

        var at = me.transform.position;
        int i = 0;
        foreach (var b in MonsterFactory.ByType.Values)
        {
            var dir = Quaternion.Euler(0f, 60f + 120f * i++, 0f) * Vector3.forward;
            var pos = at + dir * (b.Def == Monsters.Shellsnail ? 7f : 6f);
            if (UnityEngine.AI.NavMesh.SamplePosition(pos, out var hit, 3f, UnityEngine.AI.NavMesh.AllAreas)) pos = hit.position;
            spawner.SpawnEnemy(b.Prefab, pos, EnemySpawnRotation.TowardsClosestPlayer);
            ModLog.Info($"Debug spawn: {b.Def.Name} at {pos}.");
        }
    }

    public void LateUpdate()
    {
        try
        {
            Upright.LateTick();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("upright", ex, Time.realtimeSinceStartup);
        }

        try
        {
            FrogMotion.LateTick();
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("frog-late", ex, Time.realtimeSinceStartup);
        }
    }

    /// <summary>Marks a normal quit, so the next start can tell a crash from a clean exit.</summary>
    public void OnApplicationQuit() => ModLog.Step(ModLog.CleanExit);
}
