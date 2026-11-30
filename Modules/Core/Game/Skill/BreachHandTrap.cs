using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string BreachHandTrapEffect = "BreachHandTrap";

    static void ApplyBreachHandSocketDamage(Item gloves, Dictionary<uint, int> own)
    {
        foreach (var socket in gloves.Sockets)
        {
            var (gain, perSocket) = socket.Colour switch
            {
                SocketColour.Red => (Stat.PhysicalDamagePctToAddAsFire, Stat.GainPctOfPhysAsExtraFirePerRedSocketOnGloves),
                SocketColour.Green => (Stat.PhysicalDamagePctToAddAsCold, Stat.GainPctOfPhysAsExtraColdPerGreenSocketOnGloves),
                SocketColour.Blue => (Stat.PhysicalDamagePctToAddAsLightning, Stat.GainPctOfPhysAsExtraLightningPerBlueSocketOnGloves),
                SocketColour.White => (Stat.PhysicalDamagePctToAddAsChaos, Stat.GainPctOfPhysAsExtraChaosPerWhiteSocketOnGloves),
                _ => (0u, 0u),
            };
            if (perSocket != 0 && own.TryGetValue(perSocket, out int amount) && amount != 0)
                own[gain] = ActorScale.Saturate((long)own.GetValueOrDefault(gain) + amount);
        }
    }
}
