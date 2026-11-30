using System.IO;
using SpellBrigadeMonsters.Core;
using Xunit;

public class SbmFileTests
{
    private static SbmFile Load(string name) => SbmFile.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", name + ".sbm")));

    [Theory]
    [InlineData("Shellsnail", 48, 40f)]
    [InlineData("Leapling", 28, 40f)]
    [InlineData("Leapling_leap", 56, 40f)]
    [InlineData("Urchin", 16, 40f)]
    [InlineData("Sporecap", 15, 40f)]
    public void ShippedFilesParse(string name, int frames, float fps)
    {
        var f = Load(name);
        Assert.Equal(frames, f.Frames);
        Assert.Equal(fps, f.Framerate);
        Assert.Equal(3 * f.VertexCount * f.Frames, f.Vat.Length);
        Assert.Equal(0, f.Indices.Length % 3);
        Assert.InRange(f.Indices.Length / 3, 900, 1100); // about 1000 triangles, like the brief
    }

    [Theory]
    [InlineData("Shellsnail", 2.0f, 2.4f)]   // 1.3 x Snipjaw (1.63 m)
    [InlineData("Leapling", 0.6f, 1.15f)]    // Crabling-sized (0.67 m), plus the hop
    [InlineData("Urchin", 1.0f, 1.15f)]
    [InlineData("Sporecap", 1.1f, 1.3f)]
    public void Heights(string name, float min, float max) => Assert.InRange(Load(name).Height, min, max);

    [Theory]
    [InlineData("Shellsnail")]
    [InlineData("Leapling")]
    [InlineData("Urchin")]
    [InlineData("Sporecap")]
    public void Frame0MatchesStoredPositionsAndLoopIsSeamless(string name)
    {
        var f = Load(name);
        float worstStep = 0, wrap = 0;
        for (int v = 0; v < f.VertexCount; v++)
        {
            var p0 = f.Decode(0, v);
            Assert.Equal(f.Positions[3 * v], p0.x, 3);
            Assert.Equal(f.Positions[3 * v + 1], p0.y, 3);
            for (int fr = 1; fr < f.Frames; fr++) worstStep = Math.Max(worstStep, Dist(f.Decode(fr - 1, v), f.Decode(fr, v)));
            wrap = Math.Max(wrap, Dist(f.Decode(f.Frames - 1, v), p0));
        }

        // the jump from the last frame back to frame 0 is no bigger than an ordinary frame step
        Assert.True(wrap <= worstStep * 1.05f + 0.005f, $"wrap {wrap:0.000} vs worst step {worstStep:0.000}");
    }

    [Theory]
    [InlineData("Shellsnail")]
    [InlineData("Leapling")]
    [InlineData("Urchin")]
    [InlineData("Sporecap")]
    public void StaysOnTheGround(string name)
    {
        var f = Load(name);
        for (int fr = 0; fr < f.Frames; fr++)
        {
            float low = float.MaxValue;
            for (int v = 0; v < f.VertexCount; v++) low = Math.Min(low, f.Decode(fr, v).y);
            Assert.True(low > -0.03f, $"frame {fr} sinks {low:0.000} m into the floor");
        }
    }

    [Fact]
    public void RejectsGarbage()
    {
        Assert.Throws<InvalidDataException>(() => SbmFile.Parse(new byte[64]));
        var good = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", "Leapling.sbm"));
        Assert.Throws<InvalidDataException>(() => SbmFile.Parse(good[..^1]));
    }

    private static float Dist((float x, float y, float z) a, (float x, float y, float z) b) =>
        MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y) + (a.z - b.z) * (a.z - b.z));
}

public class MonsterTests
{
    [Fact]
    public void IdsAreOutsideTheGameEnumAndDistinct()
    {
        Assert.Equal(1000, Monsters.Shellsnail.EnemyType);
        Assert.Equal(1001, Monsters.Leapling.EnemyType);
        Assert.NotEqual(Monsters.Shellsnail.PrefabHash, Monsters.Leapling.PrefabHash);
        Assert.True(Monsters.IsModded(1000) && !Monsters.IsModded(43));
    }

    [Fact]
    public void HashesAreStableAcrossPeers() =>
        // every co-op peer must compute the same value: pin it
        Assert.Equal(Ids.Fnv1a("com.stefanws0.spellbrigademonsters/Enemy_Shellsnail"), Monsters.Shellsnail.PrefabHash);

    [Fact]
    public void PickFreeHashAvoidsTakenOnes()
    {
        var seed = Monsters.Leapling.HashSeed;
        var taken = new HashSet<uint> { Ids.Fnv1a(seed) };
        var h = Ids.PickFreeHash(seed, taken);
        Assert.DoesNotContain(h, taken);
        Assert.Equal(h, Ids.PickFreeHash(seed, taken));
    }

    [Fact]
    public void StatsFollowTheBrief()
    {
        // Shellsnail from Snipjaw (700 HP, 135 contact, 2.52 m/s, 5 XP): HP x3, speed 0.6x, contact 1.5x
        var s = MonsterStats.From(700, 135, 2.52f, 5, 3f, 1.5f, 0.6f, 2.5f);
        Assert.Equal(2100, s.MaxHealth);
        Assert.Equal(202.5f, s.ContactDamage);
        Assert.Equal(1.512f, s.Speed, 3);
        Assert.Equal(13, s.Experience); // 12.5 rounds up
    }

    [Fact]
    public void LeaplingStatsAndXpFloor()
    {
        var l = MonsterStats.From(154, 135, 2.52f, 1, 0.6f, 1f, 1.4f, 1f);
        Assert.Equal(92.4f, l.MaxHealth, 3);
        Assert.Equal(3.528f, l.Speed, 3);
        Assert.Equal(1, l.Experience);
        Assert.Equal(1, MonsterStats.From(154, 135, 2.52f, 1, 1, 1, 1, 0.1f).Experience);
    }

    [Fact]
    public void HitboxIsLikeVanilla()
    {
        // a Crabling-sized body gets about the Crabling's 0.30 m sphere
        var (r, cy) = HitboxFit.Fit(0.67f, 0.86f, 0.8f, 1f);
        Assert.InRange(r, 0.25f, 0.33f);
        Assert.True(cy >= r * 0.99f);
        var (r2, _) = HitboxFit.Fit(0.67f, 0.86f, 0.8f, 2f);
        Assert.Equal(r * 2, r2, 3);
    }
}

public class WaveMixTests
{
    [Theory]
    [InlineData("wave_7", 7)]
    [InlineData("wave_20", 20)]
    [InlineData("wave_endless_3", 3)]
    [InlineData("WaveBoss", null)]
    [InlineData(null, null)]
    public void WaveNumbers(string? name, int? expected) => Assert.Equal(expected, WaveMix.WaveNumber(name));

    [Fact]
    public void WeightIsAShareOfThePick()
    {
        var w = WaveMix.Weight(80f, 0.05f, 1, 5);
        Assert.Equal(0.05f, w / (80f + w), 4);
    }

    [Fact]
    public void NoWeightBeforeFromWaveOrWhenOff()
    {
        Assert.Equal(0f, WaveMix.Weight(80f, 0.05f, 4, 3));
        Assert.True(WaveMix.Weight(80f, 0.05f, 4, 4) > 0);
        Assert.True(WaveMix.Weight(80f, 0.05f, 4, null) > 0);
        Assert.Equal(0f, WaveMix.Weight(80f, 0f, 1, 9));
        Assert.Equal(0f, WaveMix.Weight(0f, 0.05f, 1, 9));
    }

    [Fact]
    public void PackOffsetsAreSpreadOut()
    {
        var o = WaveMix.PackOffsets(7, 0.9f, 42);
        Assert.Equal(7, o.Count);
        for (int i = 0; i < o.Count; i++)
        {
            Assert.True(MathF.Sqrt(o[i].x * o[i].x + o[i].z * o[i].z) > 0.7f);
            for (int j = i + 1; j < o.Count; j++)
            {
                var dx = o[i].x - o[j].x;
                var dz = o[i].z - o[j].z;
                Assert.True(MathF.Sqrt(dx * dx + dz * dz) > 0.35f, $"{i} and {j} overlap");
            }
        }

        Assert.Equal(o, WaveMix.PackOffsets(7, 0.9f, 42));
    }
}

public class HopMotionTests
{
    [Fact]
    public void AveragesOneSoTheConfiguredSpeedStaysTheAverage()
    {
        double sum = 0;
        const int n = 1000;
        for (int i = 0; i < n; i++) sum += HopMotion.SpeedFactor((i + 0.5f) / n);
        Assert.InRange(sum / n, 0.99, 1.01);
    }

    [Theory]
    [InlineData(0.0f)]
    [InlineData(0.1f)]
    [InlineData(0.9f)]
    public void StandsStillWhileSitting(float u) => Assert.Equal(0f, HopMotion.SpeedFactor(u));

    [Fact]
    public void FastestInTheAir() => Assert.True(HopMotion.SpeedFactor(0.5f) > 1.5f);

    [Fact]
    public void PhaseFollowsShaderTime()
    {
        Assert.Equal(0.5f, HopMotion.Phase(0.35, 40f, 28), 3);   // 14 of 28 frames
        Assert.Equal(0.25f, HopMotion.Phase(0.7 + 0.175, 40f, 28), 3); // wraps
    }
}

public class LeapTests
{
    [Fact]
    public void ProgressRunsFromZeroToOneAndOnlyMovesWhenAirborne()
    {
        var c = HopMotion.Hop;
        Assert.Equal(0f, c.Progress(0f));
        Assert.Equal(0f, c.Progress(0.19f));
        Assert.Equal(1f, c.Progress(0.83f), 4);
        Assert.Equal(1f, c.Progress(1f));
        float last = 0f;
        for (int i = 0; i <= 100; i++)
        {
            float p = c.Progress(i / 100f);
            Assert.True(p >= last - 1e-6f);
            last = p;
        }
    }

    [Fact]
    public void LeapMovesOnlyBetweenTakeOffAndLanding()
    {
        Assert.Equal(0f, HopMotion.Leap.Progress(0.39f));
        Assert.True(HopMotion.Leap.Progress(0.82f) > 0.95f);
        Assert.Equal(1f, HopMotion.Leap.Progress(0.88f), 4);
        Assert.Equal(1.4f, HopMotion.LeapSeconds, 4);
    }

    [Fact]
    public void LeapClipIsTwoHopLoopsSoBothStartTogether()
    {
        Assert.Equal(2 * HopMotion.HopFrames, HopMotion.LeapFrames);
        double t = HopMotion.NextClipStart(10.03, HopMotion.LeapSeconds);
        Assert.True(t >= 10.03 && t < 10.03 + 1.4);
        AtLoopStart(HopMotion.Phase(t, 40f, 56));
        AtLoopStart(HopMotion.Phase(t, 40f, 28));
        AtLoopStart(HopMotion.Phase(t + 1.4, 40f, 28));
        Assert.Equal(8.4, HopMotion.NextClipStart(8.4, 1.4), 6);
        Assert.Equal(8.4, HopMotion.LastClipStart(9.0, 1.4), 6);
    }

    private static void AtLoopStart(float phase) => Assert.True(Math.Min(phase, 1f - phase) < 1e-3f, $"phase {phase}");

    [Fact]
    public void OrderRoundTrips()
    {
        var o = new LeapOrder(123456789012UL, -12.25f, 0.5f, 1e-3f);
        Assert.True(LeapOrder.TryDecode(o.Encode(), out var back));
        Assert.Equal(o.NetworkObjectId, back.NetworkObjectId);
        Assert.Equal(o.X, back.X);
        Assert.Equal(o.Y, back.Y);
        Assert.Equal(o.Z, back.Z);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SBM-Leap1;1;2;3")]
    [InlineData("SBM-Leap2;1;2;3;4")]
    [InlineData("SBM-Leap1;x;2;3;4")]
    [InlineData("SBM-Leap1;1;NaN;3;4")]
    public void BadOrdersAreRefused(string? s) => Assert.False(LeapOrder.TryDecode(s, out _));

    [Theory]
    [InlineData(3f, 0f)]      // too close
    [InlineData(5f, 4.2f)]    // lands 0.8 m short of the player
    [InlineData(9.5f, 7f)]    // capped
    [InlineData(11f, 0f)]     // too far
    public void LeapLength(float d, float want) => Assert.Equal(want, LeapPlan.Length(d, 3.5f, 10f), 3);
}
