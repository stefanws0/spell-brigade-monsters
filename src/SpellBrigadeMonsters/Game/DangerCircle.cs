namespace SpellBrigadeMonsters.Game;

using System;
using SpellBrigadeMonsters.Core;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The game's own ground warning (CircleDangerIndicator: the circle a diving enemy's attack or an arcing projectile
/// shows where it will land), so the Leapling's landing warning looks like the rest of the game (Stefan 30 Nov: our
/// ring "looks weird, not in the style of the game"). Found once on a vanilla enemy prefab; spawned locally on every
/// peer (it is a plain effect, not networked) and destroys itself when its build-up is over.
/// </summary>
internal static class DangerCircle
{
    private static CircleDangerIndicator? _prefab;
    private static bool _searched, _listed, _gaveUp;
    public static int Shown { get; private set; }
    public static string Source { get; private set; } = "not searched";

    private static CircleDangerIndicator? Prefab()
    {
        if (_prefab != null && !_prefab.WasCollected) return _prefab;
        if (_gaveUp) return null;
        if (_searched && Time.frameCount % 600 != 0) return null; // retry now and then until the prefab lists exist
        _searched = true;
        try
        {
            // Stefan 1 Dec: use the red circle of the enemy whose projectile lands with a warning (EnemyShootProjectileOnDeath's
            // ArcingProjectile). The Toad's dive circle stays as the fallback.
            var nm = NetworkManager.Singleton;
            var lists = nm != null ? nm.NetworkConfig?.Prefabs?.NetworkPrefabsLists : null;
            CircleDangerIndicator? dive = null;
            string diveSource = "";
            // the level-wide asset searches below walk every loaded object (~4 ms): only once, after the network
            // prefab lists are there; if the circle is still not found then, the mod keeps its own ring
            if (lists == null) return null;
            _gaveUp = true;
            if (lists != null)
                foreach (var list in lists)
                {
                    if (list?.List == null) continue;
                    foreach (var p in list.List)
                    {
                        if (p?.Prefab == null) continue;
                        var shooter = p.Prefab.GetComponentInChildren<EnemyShootProjectileOnDeath>(true);
                        var arc = shooter != null && shooter.projectilePrefab != null ? shooter.projectilePrefab.GetComponent<ArcingProjectile>() : null;
                        if (arc != null && arc.dangerIndicatorPrefab != null && _prefab == null)
                        {
                            _prefab = arc.dangerIndicatorPrefab;
                            Source = $"{p.Prefab.name}'s death projectile ({_prefab.name})";
                        }

                        var d = p.Prefab.GetComponentInChildren<DiveBehaviour>(true);
                        var go = d != null ? d.circleDangerIndicatorPrefab : null;
                        var ind = go != null ? go.GetComponent<CircleDangerIndicator>() : null;
                        if (ind != null && dive == null)
                        {
                            dive = ind;
                            diveSource = $"{p.Prefab.name}'s dive attack ({go!.name})";
                        }
                    }
                }

            if (_prefab == null)
                foreach (var a in Resources.FindObjectsOfTypeAll<ArcingProjectile>())
                    if (a != null && a.dangerIndicatorPrefab != null && !a.gameObject.scene.IsValid())
                    {
                        _prefab = a.dangerIndicatorPrefab;
                        Source = $"arcing projectile {a.name} ({_prefab.name})";
                        break;
                    }

            if (_prefab == null && dive != null)
            {
                _prefab = dive;
                Source = diveSource;
            }

            if (!_listed)
            {
                _listed = true;
                var sb = new System.Text.StringBuilder();
                foreach (var o in Resources.FindObjectsOfTypeAll<CircleDangerIndicator>())
                {
                    if (o == null || o.gameObject.scene.IsValid()) continue;
                    sb.Append(o.name).Append(" [");
                    foreach (var r in o.GetComponentsInChildren<Renderer>(true))
                    {
                        var m = r.sharedMaterial;
                        sb.Append(m != null ? m.name : "-");
                        if (m != null && m.HasProperty("_Color")) sb.Append(' ').Append(m.color);
                        if (m != null && m.HasProperty("_BaseColor")) sb.Append(' ').Append(m.GetColor("_BaseColor"));
                        sb.Append("; ");
                    }

                    sb.Append("] ");
                }

                ModLog.Info($"Danger circles in the game: {sb}");
            }

            if (_prefab == null)
            {
                foreach (var o in Resources.FindObjectsOfTypeAll<CircleDangerIndicator>())
                {
                    if (o == null || o.gameObject.scene.IsValid()) continue; // a prefab asset, not a live one
                    _prefab = o;
                    Source = $"loaded asset {o.name}";
                    break;
                }
            }

            if (_prefab != null)
            {
                bool networked = _prefab.GetComponent<NetworkObject>() != null;
                var rs = _prefab.GetComponentsInChildren<Renderer>(true);
                ModLog.Info($"Leapling landing warning: the game's CircleDangerIndicator from {Source}; {rs.Length} renderer(s), " +
                            $"build-up {CircleDangerIndicator.BuildUpAnimationDuration:0.00} s, prefab scale {_prefab.transform.localScale}{(networked ? ", NETWORKED (not used)" : "")}.");
                if (networked) _prefab = null;
            }
            else ModLog.WarnOnce("danger-circle", "Leapling landing warning: the game's CircleDangerIndicator was not found; using our own ring.");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("danger-circle", ex, Time.realtimeSinceStartup);
        }

        return _prefab;
    }

    private static int _logged;

    /// <summary>Show the game's warning circle at `at` (radius in metres) for `seconds`. Null if not available.</summary>
    public static GameObject? Show(Vector3 at, float radius, float seconds, string name = "Leapling_LandingWarning")
    {
        var prefab = Prefab();
        if (prefab == null) return null;
        try
        {
            var ind = UnityEngine.Object.Instantiate(prefab, at + Vector3.up * 0.02f, prefab.transform.rotation);
            ind.gameObject.name = name;
            ind.Trigger(seconds, radius);
            Shown++;
            if (_logged++ < 2)
            {
                var b = new Bounds(at, Vector3.zero);
                foreach (var r in ind.GetComponentsInChildren<Renderer>(true)) b.Encapsulate(r.bounds);
                ModLog.Info($"Leapling landing warning shown: radius {radius:0.00} m for {seconds:0.00} s; scale after Trigger {ind.transform.localScale}, drawn bounds {b.size}.");
            }

            return ind.gameObject;
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("danger-circle-show", ex, Time.realtimeSinceStartup);
            return null;
        }
    }

    /// <summary>Self-test: live warning circles drawn by a camera right now.</summary>
    public static int Visible() => Visible("Leapling_LandingWarning");

    public static int Visible(string name)
    {
        int n = 0;
        foreach (var ind in UnityEngine.Object.FindObjectsOfType<CircleDangerIndicator>())
        {
            if (ind == null || ind.gameObject.name != name) continue;
            foreach (var r in ind.GetComponentsInChildren<Renderer>())
                if (r.isVisible) { n++; break; }
        }

        return n;
    }
}
