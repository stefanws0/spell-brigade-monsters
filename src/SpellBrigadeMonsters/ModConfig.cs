namespace SpellBrigadeMonsters;

using BepInEx.Configuration;

/// <summary>One monster's settings ([Shellsnail], [Leapling], [Urchin], [Sporecap] in the .cfg).</summary>
internal sealed class MonsterConfig
{
    public ConfigEntry<bool> Enabled = null!;
    public ConfigEntry<float> SpawnShare = null!;
    public ConfigEntry<int> FromWave = null!;
    public ConfigEntry<float> HealthMultiplier = null!;
    public ConfigEntry<float> DamageMultiplier = null!;
    public ConfigEntry<float> SpeedMultiplier = null!;
    public ConfigEntry<float> ExperienceMultiplier = null!;
    public ConfigEntry<float> VisualScale = null!;

    public static MonsterConfig Bind(ConfigFile cfg, string section, string donor, float share, int fromWave,
        float hp, float dmg, float speed, float xp, float scale = 1f)
    {
        var m = new MonsterConfig();
        m.Enabled = cfg.Bind(section, "Enabled", true, $"Add the {section} to the waves. Every co-op player needs the mod either way.");
        m.SpawnShare = cfg.Bind(section, "SpawnShare", share,
            new ConfigDescription("Share of the wave's random enemy picks (0.05 = one pick in twenty). Host only.", new AcceptableValueRange<float>(0f, 0.5f)));
        m.FromWave = cfg.Bind(section, "FromWave", fromWave,
            new ConfigDescription("First wave (1-20) it can appear in. Host only.", new AcceptableValueRange<int>(1, 20)));
        m.HealthMultiplier = cfg.Bind(section, "HealthMultiplier", hp,
            new ConfigDescription($"Max health as a multiple of the {donor}'s (the game then scales it for difficulty, world and wave as usual).", new AcceptableValueRange<float>(0.05f, 20f)));
        m.DamageMultiplier = cfg.Bind(section, "DamageMultiplier", dmg,
            new ConfigDescription($"Contact damage as a multiple of the {donor}'s.", new AcceptableValueRange<float>(0f, 10f)));
        m.SpeedMultiplier = cfg.Bind(section, "SpeedMultiplier", speed,
            new ConfigDescription($"Move speed as a multiple of the {donor}'s.", new AcceptableValueRange<float>(0.1f, 4f)));
        m.ExperienceMultiplier = cfg.Bind(section, "ExperienceMultiplier", xp,
            new ConfigDescription($"Experience dropped as a multiple of the {donor}'s (at least one orb).", new AcceptableValueRange<float>(0f, 20f)));
        m.VisualScale = cfg.Bind(section, "VisualScale", scale,
            new ConfigDescription("Size of the model and its hitbox. Restart the game after changing; every co-op player should use the same value.", new AcceptableValueRange<float>(0.3f, 3f)));
        return m;
    }
}

/// <summary>BepInEx/config/com.stefanws0.spellbrigademonsters.cfg</summary>
internal static class ModConfig
{
    public static MonsterConfig Shellsnail = null!;
    public static MonsterConfig Leapling = null!;
    public static MonsterConfig Urchin = null!;
    public static MonsterConfig Sporecap = null!;
    public static ConfigEntry<int> UrchinShards = null!;
    public static ConfigEntry<float> UrchinSplitAfter = null!;
    public static ConfigEntry<int> LeaplingPackSize = null!;
    public static ConfigEntry<bool> Sounds = null!;
    public static ConfigEntry<float> SoundVolume = null!;
    public static ConfigEntry<float> ScreenShake = null!;
    public static ConfigEntry<string> SoundCharge = null!;
    public static ConfigEntry<string> SoundLeap = null!;
    public static ConfigEntry<string> SoundLand = null!;
    public static ConfigEntry<string> SoundSporeWindup = null!;
    public static ConfigEntry<string> SoundSporeBurst = null!;
    public static ConfigEntry<string> SoundUrchinSplit = null!;
    public static ConfigEntry<bool> DebugHotkey = null!;
    public static ConfigEntry<bool> TrailEnabled = null!;
    public static ConfigEntry<float> TrailSeconds = null!;
    public static ConfigEntry<float> TrailDamageMultiplier = null!;
    public static ConfigEntry<float> TrailSize = null!;
    public static ConfigEntry<bool> LeapEnabled = null!;
    public static ConfigEntry<float> LeapCooldown = null!;
    public static ConfigEntry<float> LeapMinDistance = null!;
    public static ConfigEntry<float> LeapMaxDistance = null!;
    public static ConfigEntry<bool> BurstEnabled = null!;
    public static ConfigEntry<float> BurstTriggerRange = null!;
    public static ConfigEntry<float> BurstDamageMultiplier = null!;

    public static void Init(ConfigFile cfg)
    {
        Shellsnail = MonsterConfig.Bind(cfg, "Shellsnail", "Snipjaw", share: 0.03f, fromWave: 4, hp: 3f, dmg: 1.5f, speed: 0.6f, xp: 2.5f, scale: 0.75f);
        Leapling = MonsterConfig.Bind(cfg, "Leapling", "Crabling", share: 0.02f, fromWave: 2, hp: 0.6f, dmg: 1f, speed: 1.0f, xp: 1f);
        Urchin = MonsterConfig.Bind(cfg, "Urchin", "Spitter", share: 0.025f, fromWave: 3, hp: 1.2f, dmg: 1f, speed: 1f, xp: 1.5f);
        Sporecap = MonsterConfig.Bind(cfg, "Sporecap", "Stinkbug", share: 0.03f, fromWave: 2, hp: 0.5f, dmg: 1f, speed: 0.5f, xp: 0.5f); // Stinkbug: 1000 HP, 2.5 m/s, 12 XP; the waddle is made for 1.25 m/s
        UrchinShards = cfg.Bind("Urchin", "ClusterShards", 6,
            new ConfigDescription("The Spine Urchin's cluster spike splits into this many small spines, in a ring. Every co-op player should use the same value.", new AcceptableValueRange<int>(3, 12)));
        UrchinSplitAfter = cfg.Bind("Urchin", "SplitAfterSeconds", 0.55f,
            new ConfigDescription("How long the big spine flies before it splits. Every co-op player should use the same value.", new AcceptableValueRange<float>(0.2f, 2f)));
        LeaplingPackSize = cfg.Bind("Leapling", "PackSize", 5,
            new ConfigDescription("Leaplings arrive in packs: when the wave picks one, this many spawn together. Host only.", new AcceptableValueRange<int>(1, 12)));
        TrailEnabled = cfg.Bind("Shellsnail", "Trail", true, "The Shellsnail leaves a damaging trail behind it (the game's own jellyfish trail). Every co-op player should use the same settings.");
        TrailSeconds = cfg.Bind("Shellsnail", "TrailSeconds", 3f,
            new ConfigDescription("How long each bit of the trail stays on the ground.", new AcceptableValueRange<float>(0.5f, 15f)));
        TrailDamageMultiplier = cfg.Bind("Shellsnail", "TrailDamageMultiplier", 1f,
            new ConfigDescription("Trail damage per tick as a multiple of the jellyfish trail's (the game then scales it for difficulty as usual).", new AcceptableValueRange<float>(0f, 10f)));
        TrailSize = cfg.Bind("Shellsnail", "TrailSize", 0.6f,
            new ConfigDescription("Size of the trail bits (and their damage area) as a multiple of the jellyfish trail's.", new AcceptableValueRange<float>(0.2f, 3f)));
        LeapEnabled = cfg.Bind("Leapling", "Leap", true, "Now and then a Leapling charges up (blinks red, swells and trembles), then leaps in one high arc (over other mobs, up to 7 m) to land just short of a player. Host only.");
        LeapCooldown = cfg.Bind("Leapling", "LeapCooldown", 6f,
            new ConfigDescription("Average seconds between one Leapling's leaps (each waits 75-125 % of this).", new AcceptableValueRange<float>(1f, 60f)));
        LeapMinDistance = cfg.Bind("Leapling", "LeapMinDistance", 3.5f,
            new ConfigDescription("Only leaps at a player at least this far away (m).", new AcceptableValueRange<float>(0f, 30f)));
        LeapMaxDistance = cfg.Bind("Leapling", "LeapMaxDistance", 10f,
            new ConfigDescription("... and at most this far away (m).", new AcceptableValueRange<float>(1f, 40f)));
        BurstEnabled = cfg.Bind("Sporecap", "Burst", true, "A Sporecap that gets close to a player swells and flashes for a moment, then bursts (the exploding tick's blast) and leaves its spore cloud. Killed before that, it only leaves the cloud. Every co-op player should use the same settings.");
        BurstTriggerRange = cfg.Bind("Sporecap", "BurstTriggerRange", 2.2f,
            new ConfigDescription("Starts its wind-up when a player is this close (m). Host only.", new AcceptableValueRange<float>(0.5f, 8f)));
        BurstDamageMultiplier = cfg.Bind("Sporecap", "BurstDamageMultiplier", 1f,
            new ConfigDescription("Blast damage on players as a multiple of the exploding tick's.", new AcceptableValueRange<float>(0f, 10f)));
        ScreenShake = cfg.Bind("Feel", "ScreenShake", 1f,
            new ConfigDescription("Strength of the short camera shake when a Sporecap bursts near you (0 = off; the game's own screen-shake setting also applies).", new AcceptableValueRange<float>(0f, 3f)));
        const string how = " One of the game's own sounds: words from its event name, or a full event:/ path. Empty = silent.";
        Sounds = cfg.Bind("Sound", "Enabled", true, "The new monsters' attacks make sound (borrowed from the game's own sounds).");
        SoundVolume = cfg.Bind("Sound", "Volume", 0.7f,
            new ConfigDescription("Volume of these sounds (1 = as loud as the game plays that sound).", new AcceptableValueRange<float>(0f, 1f)));
        SoundCharge = cfg.Bind("Sound", "LeaplingCharge", "event:/Enemies/Mole/SFX_Mole_ChargeAnticipation", "A Leapling charging up its leap." + how);
        SoundLeap = cfg.Bind("Sound", "LeaplingLeap", "event:/Enemies/BounceEvent/SFX_BounceEvent_Jump", "A Leapling taking off." + how);
        SoundLand = cfg.Bind("Sound", "LeaplingLanding", "event:/Enemies/BounceEvent/SFX_BounceEvent_Impact", "A Leapling landing." + how);
        SoundSporeWindup = cfg.Bind("Sound", "SporecapWindUp", "event:/Enemies/ExplodingTick/SFX_ExplodingTick_Windup", "A Sporecap swelling up before it bursts." + how);
        SoundSporeBurst = cfg.Bind("Sound", "SporecapBurst", "event:/Enemies/StinkBug/SFX_StinkBug_Explode", "A Sporecap bursting." + how);
        SoundUrchinSplit = cfg.Bind("Sound", "UrchinSplit", "event:/Environment/SFX_FrozenAncients_Breakable_IceCrystal", "An Urchin's big spine splitting into small ones." + how);
        DebugHotkey = cfg.Bind("Debug", "Hotkey", false,
            "For testing: Ctrl+Shift+M spawns one of each monster (a Leapling pack) a few metres from you (host only).");
    }

    public static MonsterConfig For(Core.MonsterDef def) =>
        def == Core.Monsters.Shellsnail ? Shellsnail : def == Core.Monsters.Urchin ? Urchin : def == Core.Monsters.Sporecap ? Sporecap : Leapling;
}
