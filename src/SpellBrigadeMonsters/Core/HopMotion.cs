namespace SpellBrigadeMonsters.Core;

using System;
using System.Globalization;

/// <summary>
/// How far along the ground a vertex-animated creature should be at each moment of its clip: still while it sits,
/// a push at take-off, full speed in the air, a short slide on landing. Times are fractions of the clip.
/// </summary>
public sealed class MotionCurve
{
    public readonly float PushStart, AirStart, AirEnd, SlideEnd;
    private readonly float _norm;
    private readonly float[] _cumulative;
    private const int Steps = 1024;

    public MotionCurve(float pushStart, float airStart, float airEnd, float slideEnd)
    {
        PushStart = pushStart;
        AirStart = airStart;
        AirEnd = airEnd;
        SlideEnd = slideEnd;
        _cumulative = new float[Steps + 1];
        double sum = 0;
        for (int i = 0; i < Steps; i++)
        {
            sum += Raw((i + 0.5f) / Steps) / Steps;
            _cumulative[i + 1] = (float)sum;
        }

        _norm = (float)(1.0 / sum);
        for (int i = 0; i <= Steps; i++) _cumulative[i] *= _norm;
        _cumulative[Steps] = 1f;
    }

    /// <summary>Speed at clip phase u (0..1, wraps), averaging 1 over the clip.</summary>
    public float Speed(float u) => Raw(Wrap(u)) * _norm;

    /// <summary>Share of the clip's ground distance covered by clip phase u (0 at 0, 1 at 1; clamped).</summary>
    public float Progress(float u)
    {
        if (u <= 0f) return 0f;
        if (u >= 1f) return 1f;
        float x = u * Steps;
        int i = (int)x;
        float k = x - i;
        return _cumulative[i] + (_cumulative[i + 1] - _cumulative[i]) * k;
    }

    private static float Wrap(float u) => u - (float)Math.Floor(u);

    private float Raw(float u)
    {
        if (u < PushStart || u >= SlideEnd) return 0f;
        if (u < AirStart) { float s = (u - PushStart) / (AirStart - PushStart); return s * s; }
        if (u < AirEnd) return 1f;
        float k = (u - AirEnd) / (SlideEnd - AirEnd);
        return (1f - k) * (1f - k);
    }
}

/// <summary>
/// The Leapling's two clips (tools/anim/leapling.py). The hop loop: front feet leave 0.20, hind feet leave 0.30,
/// hands touch 0.76. The charge-up leap (two hop loops long, so it starts and ends on a hop loop's first frame):
/// crouch and wiggle until 0.40, push 0.40-0.47, in the air until 0.82, slide until 0.87.
/// </summary>
public static class HopMotion
{
    public const float PushStart = 0.20f;
    public const float AirStart = 0.30f;
    public const float AirEnd = 0.74f;
    public const float SlideEnd = 0.82f;

    public static readonly MotionCurve Hop = new(PushStart, AirStart, AirEnd, SlideEnd);
    public static readonly MotionCurve Leap = new(0.40f, 0.47f, 0.82f, 0.87f);

    public const int HopFrames = 28;
    public const int LeapFrames = 56;
    public const float Framerate = 40f;
    public const float LeapSeconds = LeapFrames / Framerate;
    public const float Period = HopFrames / Framerate;

    /// <summary>The leap's landing (hands touch) as a share of the leap clip.</summary>
    public const float LeapLand = 0.82f;

    /// <summary>Speed factor of the hop loop at phase u (0..1, wraps); averages 1.</summary>
    public static float SpeedFactor(float u) => Hop.Speed(u);

    /// <summary>Loop phase of a vertex-animated mob at shader time t (the game's shaders use Time.timeSinceLevelLoad).</summary>
    public static float Phase(double time, float framerate, int frames, float offsetFrames = 0f)
    {
        if (frames <= 0 || framerate <= 0f) return 0f;
        double f = time * framerate + offsetFrames;
        return (float)(f / frames - Math.Floor(f / frames));
    }

    /// <summary>
    /// The first moment at or after t where a clip of the given length starts its loop in the shader
    /// (time x framerate is a whole multiple of the frame count). The leap clip swaps in at such a moment.
    /// </summary>
    public static double NextClipStart(double t, double seconds)
    {
        if (seconds <= 0) return t;
        double n = Math.Ceiling(t / seconds - 1e-9);
        return n * seconds;
    }

    /// <summary>The clip start at or before t.</summary>
    public static double LastClipStart(double t, double seconds) => seconds <= 0 ? t : Math.Floor(t / seconds + 1e-9) * seconds;
}

/// <summary>The host's "this Leapling leaps now, to here" message.</summary>
public readonly struct LeapOrder
{
    public const string Prefix = "SBM-Leap1";
    public readonly ulong NetworkObjectId;
    public readonly float X, Y, Z;

    public LeapOrder(ulong id, float x, float y, float z)
    {
        NetworkObjectId = id;
        X = x;
        Y = y;
        Z = z;
    }

    public string Encode() => string.Join(";", Prefix, NetworkObjectId.ToString(CultureInfo.InvariantCulture),
        X.ToString("R", CultureInfo.InvariantCulture), Y.ToString("R", CultureInfo.InvariantCulture), Z.ToString("R", CultureInfo.InvariantCulture));

    public static bool TryDecode(string? s, out LeapOrder order)
    {
        order = default;
        if (s == null) return false;
        var p = s.Split(';');
        if (p.Length != 5 || p[0] != Prefix) return false;
        const NumberStyles f = NumberStyles.Float;
        var c = CultureInfo.InvariantCulture;
        if (!ulong.TryParse(p[1], NumberStyles.None, c, out var id) || !float.TryParse(p[2], f, c, out var x) ||
            !float.TryParse(p[3], f, c, out var y) || !float.TryParse(p[4], f, c, out var z)) return false;
        if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z)) return false;
        order = new LeapOrder(id, x, y, z);
        return true;
    }
}

/// <summary>Where a Leapling leaps to: toward the player, stopping a little short, at most MaxLength.</summary>
public static class LeapPlan
{
    public const float StopShort = 0.8f;
    public const float MaxLength = 7f;

    /// <summary>Leap length for a player d metres away (0 = don't leap).</summary>
    public static float Length(float d, float minDistance, float maxDistance)
    {
        if (d < minDistance || d > maxDistance) return 0f;
        return Math.Max(0f, Math.Min(d - StopShort, MaxLength));
    }
}
