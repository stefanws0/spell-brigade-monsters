namespace SpellBrigadeMonsters.Game;

using System;
using Il2CppInterop.Runtime;
using SpellBrigadeMonsters.Core;
using Unity.Collections;
using Unity.Netcode;

/// <summary>
/// The mod's Netcode named message: the host tells every client "this Leapling leaps now, to here", so each player
/// shows the same charge-up and arc. Every player has this mod (the game refuses joins with different prefab lists).
/// </summary>
internal static class LeapNet
{
    public const string MessageName = "SpellBrigadeMonsters.Leap";

    private static CustomMessagingManager.HandleNamedMessageDelegate? _handler; // kept alive for IL2CPP
    private static IntPtr _registeredOn;

    private static bool Connected(NetworkManager? nm) => nm != null && nm.IsListening && nm.CustomMessagingManager != null;

    /// <summary>Every frame: registers on the current session's messaging manager (a new one each session).</summary>
    public static void EnsureHandler()
    {
        var nm = NetworkManager.Singleton;
        if (!Connected(nm))
        {
            _registeredOn = IntPtr.Zero;
            return;
        }

        var cmm = nm!.CustomMessagingManager;
        if (_registeredOn == cmm.Pointer) return;
        _handler ??= DelegateSupport.ConvertDelegate<CustomMessagingManager.HandleNamedMessageDelegate>(new Action<ulong, FastBufferReader>(OnReceived));
        cmm.RegisterNamedMessageHandler(MessageName, _handler);
        _registeredOn = cmm.Pointer;
        ModLog.Info($"Leap messages: listening ({(nm.IsServer ? "host" : "client")}).");
    }

    /// <summary>Host: tell the other players. The host shows its own leap directly.</summary>
    public static void Broadcast(LeapOrder order) => Broadcast(order.Encode());

    /// <summary>Host: send any of the mod's messages (leap orders, Sporecap bursts) to the other players.</summary>
    public static void Broadcast(string payload)
    {
        var nm = NetworkManager.Singleton;
        if (!Connected(nm) || !nm!.IsServer) return;
        var writer = new FastBufferWriter(payload.Length * 2 + 64, Allocator.Temp, -1);
        try
        {
            writer.WriteValueSafe(payload, false);
            nm.CustomMessagingManager.SendNamedMessageToAll(MessageName, writer, NetworkDelivery.ReliableSequenced);
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("leap-send", ex, UnityEngine.Time.realtimeSinceStartup);
        }
        finally
        {
            writer.Dispose();
        }
    }

    private static void OnReceived(ulong sender, FastBufferReader reader)
    {
        try
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || nm.IsServer || sender != 0UL) return; // only the host decides
            reader.ReadValueSafe(out string payload, false);
            if (SporecapBurst.TryHandle(payload)) return;
            if (LeapOrder.TryDecode(payload, out var order)) FrogMotion.Order(order, local: false);
            else ModLog.WarnOnce("leap-bad", $"Ignored a leap message this version doesn't understand: '{payload}'.");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("leap-receive", ex, UnityEngine.Time.realtimeSinceStartup);
        }
    }
}
