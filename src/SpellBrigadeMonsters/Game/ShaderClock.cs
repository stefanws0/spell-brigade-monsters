namespace SpellBrigadeMonsters.Game;

using UnityEngine;

/// <summary>
/// The time the vertex-animation shader animates by (its _Time.y), so the Leapling's model moves and swaps clips in
/// step with the frames it shows. URP sets _Time from Time.time; Unity's docs say "time since level load". The
/// global _Time the renderer set last frame is compared with both and the closer one is used (logged once).
/// </summary>
internal static class ShaderClock
{
    private static readonly int TimeId = Shader.PropertyToID("_Time");
    private static float _prevTime = -1f, _prevLevel = -1f;
    private static int _votesTime, _votesLevel;
    private static bool _logged;

    /// <summary>True: shader time is Time.time; false: Time.timeSinceLevelLoad.</summary>
    public static bool UsesTime { get; private set; } = true;

    public static string Describe => $"shader clock {(UsesTime ? "Time.time" : "timeSinceLevelLoad")} (votes {_votesTime}:{_votesLevel})";

    public static double Now => UsesTime ? Time.time : Time.timeSinceLevelLoad;

    /// <summary>Once per frame, before the others.</summary>
    public static void Tick()
    {
        if (_votesTime + _votesLevel < 30)
        {
            float g = Shader.GetGlobalVector(TimeId).y;
            if (g > 0f && _prevTime >= 0f && Mathf.Abs(Time.time - Time.timeSinceLevelLoad) > 0.5f)
            {
                float dT = Mathf.Abs(g - _prevTime), dL = Mathf.Abs(g - _prevLevel);
                if (dT < 0.25f || dL < 0.25f)
                {
                    if (dT <= dL) _votesTime++;
                    else _votesLevel++;
                }
            }

            UsesTime = _votesTime >= _votesLevel;
            if (!_logged && _votesTime + _votesLevel >= 30)
            {
                _logged = true;
                ModLog.Info($"Shader clock: _Time.y {g:0.000}, Time.time {Time.time:0.000}, timeSinceLevelLoad {Time.timeSinceLevelLoad:0.000}; " +
                            $"votes {_votesTime}:{_votesLevel} -> the hop/leap timing uses {(UsesTime ? "Time.time" : "timeSinceLevelLoad")}.");
            }
        }

        _prevTime = Time.time;
        _prevLevel = Time.timeSinceLevelLoad;
    }
}
