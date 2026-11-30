namespace SpellBrigadeMonsters.Core;

using System;
using System.Collections.Generic;

/// <summary>How our monsters join a wave's random enemy pick.</summary>
public static class WaveMix
{
    /// <summary>
    /// The wave number from a WaveConfiguration asset name ("wave_7" -> 7, "wave_endless_3" -> 3), or null when the
    /// name has no number (then the monster is allowed).
    /// </summary>
    public static int? WaveNumber(string? assetName)
    {
        if (string.IsNullOrEmpty(assetName)) return null;
        int end = assetName!.Length - 1;
        while (end >= 0 && !char.IsDigit(assetName[end])) end--;
        if (end < 0) return null;
        int start = end;
        while (start > 0 && char.IsDigit(assetName[start - 1])) start--;
        return int.TryParse(assetName.Substring(start, end - start + 1), out var n) ? n : null;
    }

    /// <summary>
    /// The game picks with raw (not normalised) weights. Our weight is a share of the whole pick:
    /// share 0.05 means one in twenty picks, whatever the wave's own weights add up to.
    /// Returns 0 when the monster should not appear in this wave.
    /// </summary>
    public static float Weight(float vanillaTotal, float share, int fromWave, int? wave)
    {
        if (!(share > 0f) || !(vanillaTotal > 0f)) return 0f;
        if (wave.HasValue && wave.Value < fromWave) return 0f;
        share = Math.Min(share, 0.9f);
        // w / (total + w) = share  ->  w = share * total / (1 - share)
        return share * vanillaTotal / (1f - share);
    }

    /// <summary>
    /// Ring positions (x, z offsets) for the rest of a Leapling pack around the first one. Deterministic for a seed so
    /// it is testable; spacing keeps the hoppers from spawning inside each other.
    /// </summary>
    public static List<(float x, float z)> PackOffsets(int extra, float spacing, int seed)
    {
        var rng = new Random(seed);
        var list = new List<(float, float)>();
        double start = rng.NextDouble() * Math.PI * 2;
        for (int i = 0; i < extra; i++)
        {
            int ring = 1 + i / 6;
            int slots = 6 * ring;
            double a = start + (i % 6) * (Math.PI * 2 / Math.Min(6, slots)) + ring * 0.5 + (rng.NextDouble() - 0.5) * 0.5;
            double r = spacing * ring * (0.9 + rng.NextDouble() * 0.25);
            list.Add(((float)(Math.Cos(a) * r), (float)(Math.Sin(a) * r)));
        }

        return list;
    }
}
