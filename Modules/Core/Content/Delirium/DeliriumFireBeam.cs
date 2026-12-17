using static Game;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Banishing Flame (Mods <c>MonsterAfflictionMagicRewardFireSnap</c>): the apparition (<see cref="DeliriumApparitions"/>)
/// rises beside the player and casts a beam of fire at the player's place (GrantedEffects <c>AfflictionFireDemonBeam</c>).
/// <para>The client's data: the spot is 20 to 25 cells from the target in any direction (GeometryTrigger 160; the two
/// recorded beams of this form lie in their rings, off the line to the target). The cast's clip has its contact at 1.829 of
/// 3 s. The beam's effect hits eight times from there, each time in a rectangle 60 cells long and 15 wide. The aim is that
/// of the cast's start: whoever walks out of the beam is not hit.</para>
/// <para>Own choices: no recording shows this apparition, so its times after the beam are those of Spatial Distortion; the
/// rectangle begins at the place of the contact, 7 cells before the apparition; the cast speed moves the contact and not
/// the time between the hits, and the apparition stays for the last of them.</para>
/// </summary>
static class DeliriumFireBeam
{
    const int SpotMin = 20, SpotMax = 25, SpotTries = 16;
    const double Contact = 1.8292 / 3, Ahead = 7, Length = 60, Width = 15;
    static readonly double[] Hits = [.1, .25, .4, .5, .6, .7, .8, .9];   // seconds after the contact

    public static readonly DeliriumApparitions.Kind Kind = new("Banishing Flame", "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonFireSnap",
        ["AfflictionBeamMonsterGTFire", "AfflictionBeamMonsterTBFire", "AfflictionBeamMonsterSSM2", "EmptyActionSpellAfflictionSkillDaemonFire"], 3,
        new(2, .95f, 0x9b8d, 0, 0, 0), "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonMonsterFireSnap_", "AfflictionFireDemonBeam", Spot, Burn);

    static (int X, int Y) Spot(Player player, (int X, int Y) from, (int X, int Y) aim)
    {
        var random = AreaRng(player);
        var spot = aim;
        // RingSpot moves a blocked place to the nearest free cell, which can lie far out of the ring: then another one is drawn.
        for (int i = 0; i < SpotTries; i++)
        {
            spot = CampaignBossHelpers.RingSpot(player, aim, random.NextDouble() * Math.Tau, SpotMin + random.NextDouble() * (SpotMax - SpotMin));
            double dx = spot.X - aim.X, dy = spot.Y - aim.Y;
            if (Math.Sqrt(dx * dx + dy * dy) is >= SpotMin - 1 and <= SpotMax + 1) break;
        }
        return spot;
    }

    static async Task Burn(Player player, DeliriumDeathDaemon apparition, Player target, SpawnedMonster carrier, DeliriumApparitions.Run run)
    {
        if (await DeliriumApparitions.Cast(Kind, player, apparition, target) is not var (cast, _, start, aim)) return;
        // Without a radius the defences against area damage would not count.
        var attack = cast with { AreaRadius = Length };
        var (x, y) = GroundSlamWave.Direction(apparition.At, aim);
        double contact = start + attack.Seconds * Contact;
        foreach (double hit in Hits)
        {
            if (!await apparition.Until(player, contact + hit, run.Stopping)) return;
            await StagedAttack.HitPlayers(apparition.Instance, apparition.Id, apparition.Monster, attack, InBeam,
                () => run.Current() && apparition.Viewer(player) is not null);
        }
        await DeliriumApparitions.End(Kind, player, apparition, Math.Max(start + attack.Seconds, contact + Hits[^1]), run);

        bool InBeam((int X, int Y) cell)
        {
            double dx = cell.X - apparition.At.X, dy = cell.Y - apparition.At.Y, along = dx * x + dy * y - Ahead;
            return along >= 0 && along <= Length && Math.Abs(dx * y - dy * x) <= Width / 2;
        }
    }
}
