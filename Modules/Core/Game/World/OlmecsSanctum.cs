using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

internal static class OlmecsSanctum
{
    internal const string Area = "MapWorldsBoneCryptUnique";
    const string Root = "Metadata/Monsters/Totems/olmec_totem/";
    const string WingBossPrefix = Root + "MapTotemBossLegends";

    static string Defeated(int wing) => Quests.InstanceFlag("olmec:wing-defeated:" + wing);

    internal static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Layout.Id != Area || !transition.LayoutDisabled || transition.TeleportTo is null
            || transition.TeleportNumber is not int wing || wing is < 1 or > 4) return null;
        return player.Instance.HasState(Defeated(wing));
    }

    internal static async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        string variety = kill.Monster.VarietyId;
        if (player.Layout.Id != Area || variety.Length != WingBossPrefix.Length + 1
            || !variety.StartsWith(WingBossPrefix, StringComparison.Ordinal) || variety[^1] is < '1' or > '4'
            || !player.Instance.SetState(Defeated(variety[^1] - '0'))) return;
        foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
            await Game.UpdateShownTransitions(peer, "Olmec's Sanctum wing defeated");
    }
}
