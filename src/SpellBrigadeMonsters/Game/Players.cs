namespace SpellBrigadeMonsters.Game;

using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Where the living players are, read from the game once per frame and shared by every monster that looks for the
/// nearest player (walking the game's player list makes interop objects on every read).
/// </summary>
internal static class Players
{
    private static readonly List<Vector3> Spots = new();
    private static int _frame = -1;

    public static List<Vector3> Positions
    {
        get
        {
            if (_frame == Time.frameCount) return Spots;
            _frame = Time.frameCount;
            Spots.Clear();
            var players = GameplayPlayerManager.Instance != null ? GameplayPlayerManager.Instance.AlivePlayers : null;
            if (players != null)
                foreach (var p in players)
                    if (p != null) Spots.Add(p.transform.position);
            return Spots;
        }
    }
}
