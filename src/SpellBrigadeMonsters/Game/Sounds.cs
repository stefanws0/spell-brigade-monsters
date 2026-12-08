namespace SpellBrigadeMonsters.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

/// <summary>
/// The new monsters' attack sounds, borrowed from the game (it plays everything through FMOD): each sound is one of the game's
/// own events, picked by the words in its [Sound] setting (or a full "event:/..." path; empty = silent). Every kind
/// is rate-limited, so a pack of five leaping at once is one sound and not five. If anything about FMOD is missing or
/// fails, the mod stays silent.
/// </summary>
internal static class Sounds
{
    public enum Kind { Charge, Leap, Land, SporeWindup, SporeBurst, UrchinSplit }

    private const int Kinds = 6;
    private static readonly float[] Last = Enumerable.Repeat(-10f, Kinds).ToArray();
    private static readonly float[] Gap = { 0.12f, 0.10f, 0.10f, 0.15f, 0.10f, 0.12f };
    // how loud each kind is next to the others (a hop is a small sound, a burst a big one)
    private static readonly float[] Level = { 0.7f, 0.6f, 0.7f, 0.8f, 1f, 0.6f };
    private static readonly string?[] Paths = new string?[Kinds];
    private static readonly int[] PlayedCount = new int[Kinds];
    private static List<string>? _events;
    private static bool _resolved;
    private static bool _broken;
    private static int _tries;
    private static float _nextTry = 20f;
    private static float _summaryAt = -1f;

    /// <summary>Self-test: how many sounds of a kind were played this session.</summary>
    public static int Played(Kind k) => PlayedCount[(int)k];

    /// <summary>Self-test: the event a kind resolved to (null = silent).</summary>
    public static string? PathOf(Kind k) => Paths[(int)k];

    public static bool Ready => _resolved;

    /// <summary>Once a frame: looks the events up ahead of time (listing them takes ~0.1 s, so never on the first hit).</summary>
    public static void Tick(float unscaledNow)
    {
        if (_broken || !ModConfig.Sounds.Value) return;
        if (!_resolved && unscaledNow >= _nextTry && _tries < 4)
        {
            _tries++;
            _nextTry = unscaledNow + 20f;
            try
            {
                ResolveAll();
            }
            catch (Exception ex)
            {
                _broken = true;
                ModLog.Warn($"Sounds: the game's sound events could not be read ({ex.Message}); the new monsters' attacks stay silent.");
            }
        }

        if (_summaryAt < 0f) _summaryAt = unscaledNow + 30f;
        else if (unscaledNow >= _summaryAt)
        {
            _summaryAt = unscaledNow + 30f;
            if (PlayedCount.Sum() > 0)
                ModLog.Info("Sounds played so far: " + string.Join(", ", Enumerable.Range(0, Kinds).Select(i => $"{(Kind)i} {PlayedCount[i]}")) + ".");
        }
    }

    public static void Play(Kind kind, Vector3 pos, float volumeScale = 1f)
    {
        if (_broken || !_resolved || !ModConfig.Sounds.Value) return;
        var i = (int)kind;
        var path = Paths[i];
        if (path == null) return;
        var now = Time.unscaledTime;
        if (now - Last[i] < Gap[i] && now >= Last[i]) return;
        if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z) || Mathf.Abs(pos.x) > 1e6f || Mathf.Abs(pos.y) > 1e6f || Mathf.Abs(pos.z) > 1e6f) return;
        var volume = Mathf.Clamp01(ModConfig.SoundVolume.Value * Level[i] * volumeScale);
        if (volume <= 0f) return;
        Last[i] = now;
        try
        {
            Start(path, pos, volume);
            PlayedCount[i]++;
        }
        catch (Exception ex)
        {
            _broken = true;
            ModLog.Warn($"Sounds: playing '{path}' failed ({ex.Message}); the new monsters' attacks stay silent for this session.");
        }
    }

    // separate methods: a missing FMOD interop type surfaces as an exception inside the callers' try
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Start(string path, Vector3 pos, float volume)
    {
        if (!FMODUnity.RuntimeManager.IsInitialized) return;
        var inst = FMODUnity.RuntimeManager.CreateInstance(path);
        inst.set3DAttributes(FMODUnity.RuntimeUtils.To3DAttributes(pos));
        inst.setVolume(volume);
        inst.setPitch(UnityEngine.Random.Range(0.94f, 1.06f)); // the same sound many times in a row never sounds stamped
        inst.start();
        inst.release();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ResolveAll()
    {
        if (!FMODUnity.RuntimeManager.IsInitialized) return;
        var events = new List<string>();
        var system = FMODUnity.RuntimeManager.StudioSystem;
        system.getBankList(out var banks);
        if (banks != null)
        {
            foreach (var bank in banks)
            {
                bank.getEventList(out var descriptions);
                if (descriptions == null) continue;
                foreach (var d in descriptions)
                {
                    d.getPath(out var p);
                    if (!string.IsNullOrEmpty(p)) events.Add(p);
                    if (events.Count >= 8000) break;
                }
            }
        }

        if (events.Count < 200 && _tries < 4) return; // the banks are still loading: try again later
        events.Sort(StringComparer.Ordinal);
        _events = events;
        if (false)
        {
            try
            {
                var dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "SpellBrigadeMonsters-debug");
                Directory.CreateDirectory(dir);
                File.WriteAllLines(Path.Combine(dir, "fmod-events.txt"), events);
                ModLog.Info($"Sounds: wrote the game's {events.Count} sound events to SpellBrigadeMonsters-debug/fmod-events.txt.");
            }
            catch (Exception ex)
            {
                ModLog.Warn($"Sounds: could not write the event list ({ex.Message}).");
            }
        }

        Resolve(Kind.Charge, ModConfig.SoundCharge.Value);
        Resolve(Kind.Leap, ModConfig.SoundLeap.Value);
        Resolve(Kind.Land, ModConfig.SoundLand.Value);
        Resolve(Kind.SporeWindup, ModConfig.SoundSporeWindup.Value);
        Resolve(Kind.SporeBurst, ModConfig.SoundSporeBurst.Value);
        Resolve(Kind.UrchinSplit, ModConfig.SoundUrchinSplit.Value);
        _resolved = true;
    }

    /// <summary>Only sounds that end by themselves: a looping event started as a one-off would never stop.</summary>
    private static bool OneShot(string path)
    {
        try
        {
            FMODUnity.RuntimeManager.StudioSystem.getEvent(path, out var d);
            d.isOneshot(out var one);
            if (!one) ModLog.Info($"Sounds: '{path}' is a looping sound; skipped.");
            return one;
        }
        catch
        {
            return false;
        }
    }

    private static void Resolve(Kind kind, string setting)
    {
        string? path = null;
        var s = (setting ?? "").Trim();
        if (s.StartsWith("event:/", StringComparison.OrdinalIgnoreCase))
            path = _events!.FirstOrDefault(e => string.Equals(e, s, StringComparison.OrdinalIgnoreCase) && OneShot(e));
        else if (s.Length > 0)
        {
            var words = s.ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            path = _events!.FirstOrDefault(e =>
            {
                var l = e.ToLowerInvariant();
                return l.StartsWith("event:") && words.All(w => l.Contains(w)) && OneShot(e);
            });
        }

        Paths[(int)kind] = path;
        if (s.Length == 0) ModLog.Info($"Sound '{kind}': off (empty setting).");
        else if (path != null) ModLog.Info($"Sound '{kind}': {path} (from '{s}').");
        else ModLog.Info($"Sound '{kind}': nothing in the game's {_events!.Count} events matches '{s}'; silent.");
    }
}
