namespace SpellBrigadeMonsters.Game;

using HarmonyLib;
using Unity.Netcode;

/// <summary>
/// The monsters must be in Netcode's prefab list, with the same hashes, on every peer before a lobby starts
/// (the game runs with ForceSamePrefabs: players without the mod can't join a host that has it, and the other way round).
/// </summary>
[HarmonyPatch]
internal static class NetworkPatches
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.StartHost))]
    private static void BeforeHost() => MonsterFactory.Tick("before StartHost");

    [HarmonyPrefix]
    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.StartClient))]
    private static void BeforeClient() => MonsterFactory.Tick("before StartClient");

    [HarmonyPrefix]
    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.StartServer))]
    private static void BeforeServer() => MonsterFactory.Tick("before StartServer");
}
