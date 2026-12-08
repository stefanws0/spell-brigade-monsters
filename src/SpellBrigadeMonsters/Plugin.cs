namespace SpellBrigadeMonsters;

using System;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using SpellBrigadeMonsters.Game;

/// <summary>BepInEx entry point: config, Harmony patches and the per-frame runner.</summary>
[BepInPlugin(Guid, Name, Version)]
[BepInDependency("com.stefanws0.spellbrigadetestkit", BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    public const string Guid = "com.stefanws0.spellbrigademonsters";
    public const string Name = "SpellBrigadeMonsters";
    public const string Version = "0.1.4";

    public override void Load()
    {
        ModLog.Init(Log);
        ModLog.Step("Load: config");
        ModConfig.Init(Config);
        ModLog.Step("Load: registering MonstersRunner");
        Il2CppInterop.Runtime.Injection.ClassInjector.RegisterTypeInIl2Cpp<MonstersRunner>();

        var harmony = new Harmony(Guid);
        foreach (var t in new[] { typeof(SpawnPatches), typeof(NetworkPatches), typeof(HopDriver), typeof(SnailTrail), typeof(FrogMotion), typeof(Upright), typeof(UrchinSpines), typeof(SporecapBurst), typeof(SporeCloud) })
        {
            ModLog.Step($"Load: patching {t.Name}");
            try
            {
                harmony.CreateClassProcessor(t).Patch();
            }
            catch (Exception ex)
            {
                ModLog.Error($"Patch group {t.Name} failed: {ex.Message}");
            }
        }

        AddComponent<MonstersRunner>();
        KitSelfTest.Register();
        ModLog.Step("Load: done");
        ModLog.Info($"{Name} {Version} loaded: {string.Join(", ", System.Linq.Enumerable.Select(Core.Monsters.All, m => $"{m.Name} (EnemyType {m.EnemyType})"))}. " +
                    "Every player in a co-op lobby needs this mod: the game refuses joins between players with different prefab lists.");
    }
}
