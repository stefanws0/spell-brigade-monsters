namespace SpellBrigadeMonsters.Core;

using System;

/// <summary>
/// The Leapling moves only while it hops: still while it sits, a push at take-off, full speed in the air, a short
/// slide on landing. Times are fractions of the 0.7 s hop loop and match tools/anim/leapling.py
/// (front feet leave 0.20, hind feet leave 0.30, hands touch 0.76). The factor averages 1 over the loop, so the
/// configured speed stays the average speed.
/// </summary>
public static class HopMotion
{
    public const float PushStart = 0.20f;
    public const float AirStart = 0.30f;
    public const float AirEnd = 0.74f;
    public const float SlideEnd = 0.82f;

    private static readonly float Norm = 1f / RawMean();

    /// <summary>Speed factor at loop phase u (0..1, wraps).</summary>
    public static float SpeedFactor(float u) => Raw(Wrap(u)) * Norm;

    /// <summary>Loop phase of a vertex-animated mob at shader time t (the game's shaders use Time.timeSinceLevelLoad).</summary>
    public static float Phase(double time, float framerate, int frames, float offsetFrames = 0f)
    {
        if (frames <= 0 || framerate <= 0f) return 0f;
        double f = time * framerate + offsetFrames;
        return Wrap((float)(f / frames - Math.Floor(f / frames)));
    }

    private static float Wrap(float u) => u - (float)Math.Floor(u);

    private static float Raw(float u)
    {
        if (u < PushStart || u >= SlideEnd) return 0f;
        if (u < AirStart) { float s = (u - PushStart) / (AirStart - PushStart); return s * s; }
        if (u < AirEnd) return 1f;
        float k = (u - AirEnd) / (SlideEnd - AirEnd);
        return (1f - k) * (1f - k);
    }

    private static float RawMean()
    {
        const int n = 2000;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += Raw((i + 0.5f) / n);
        return (float)(sum / n);
    }
}
