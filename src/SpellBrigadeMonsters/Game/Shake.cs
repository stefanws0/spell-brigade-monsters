namespace SpellBrigadeMonsters.Game;

using System;
using UnityEngine;

/// <summary>
/// A short camera shake for the heaviest impacts, through the game's own CameraShaker (so the game's screen-shake
/// setting and its distance falloff apply). Rate-limited: several impacts in the same moment are one shake.
/// </summary>
internal static class Shake
{
    private const float Gap = 0.3f;
    private static float _last = -10f;
    private static bool _broken;

    /// <summary>Self-test: shakes started this session.</summary>
    public static int Count { get; private set; }

    public static void Play(Vector3 at, float amplitude, float frequency, float seconds)
    {
        float k = ModConfig.ScreenShake.Value;
        if (_broken || k <= 0f) return;
        float now = Time.unscaledTime;
        if (now - _last < Gap) return;
        _last = now;
        try
        {
            var cs = Singleton<CameraShaker>.Instance;
            if (cs == null) return;
            cs.StartScreenShake(amplitude * k, frequency, seconds, at);
            Count++;
        }
        catch (Exception ex)
        {
            _broken = true;
            ModLog.Warn($"Screen shake is not available ({ex.Message}); impacts stay without it.");
        }
    }
}
