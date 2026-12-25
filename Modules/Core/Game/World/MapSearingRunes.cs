using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

public static partial class MapAmbushes
{
    // UberMapExarchDaemon (10308) has no attack. Its rune uses the boss's ground art, radius and recovery penalties.
    sealed class SearingRunes : IAmbush
    {
        readonly List<CampaignBossHelpers.TimedEffect> runes = [];
        readonly Dictionary<Player, ArenaHazards.Exposure> exposures = [];
        DamagePacket? fire;
        double nextTick;

        public async Task Spawn(Field field, Variation variation, Player runner, (int X, int Y) at, double now)
        {
            if (Monsters.Find(AtlasBosses.SearingExarch) is not { } boss) return;
            if (fire is null)
            {
                int level = MapRunOf(runner)?.Area.Level ?? ServerLevels.AreaLevel(runner.Layout.Id);
                double dps = AtlasBosses.Attack(runner, boss, level, AtlasBosses.ExarchFireWallEffect).Damage.MaxTotal
                    * SearingExarchFight.ExarchRuneDpsScaleOfFireWall;
                fire = DamagePacket.Of(DamageType.Fire, dps, dps);
            }
            await CampaignBossHelpers.SpawnTimedEffect(runner, runes, at, SearingExarchFight.SnakeRuneArt,
                now + SearingExarchFight.ExarchRuneAmbushSeconds, SearingExarchFight.RuneScale, still: () => field.Current,
                animationId: SearingExarchFight.RuneIdleClip);
        }

        bool Inside((int X, int Y) at) => runes.Any(r => SearingExarchFight.OnRuneTile(at, r.At));

        public async Task Step(Field field, Player runner, IReadOnlyList<Player> present, double now)
        {
            await CampaignBossHelpers.ExpireEffects(runner, runes, now);
            if (!field.Current || fire is not { } damage) return;
            bool tick = now >= nextTick;
            if (tick) nextTick = now + .5;
            foreach (var peer in present)
            {
                if (!field.Current || !peer.Connection.PlayerSent || peer.LeavingArea || peer.Closed) continue;
                bool inside = peer.PlayerLife > 0 && !InGracePeriod(peer) && Inside(peer.Walk.Position(now));
                await SearingExarchFight.UpdateRune(peer, peer.Id, inside, now, tick);
                if (!inside) { exposures.Remove(peer); continue; }
                if (!exposures.TryGetValue(peer, out var exposure)) exposures[peer] = exposure = new();
                await ArenaHazards.Ground(peer, exposure, now, (at, _) => Inside(at) ? damage : DamagePacket.Empty,
                    () => field.Current && ReferenceEquals(peer.Instance, field.Instance), affectsMinions: false);
            }
        }

        public void Leave(Player player)
        {
            exposures.Remove(player);
            var state = AtlasBosses.EffectsOf(player);
            state.OnSearingRune = false;
            state.SearingRuneUntil = 0;
            player.Area.Buffs.Clear(player.Id, AtlasBosses.ExarchSearingRuneRow, player.Id);
            player.Area.Buffs.Clear(player.Id, AtlasBosses.ExarchCauterisedRow, player.Id);
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        public void Retire(Field field, GameArea world)
        {
            foreach (var peer in field.Present) Leave(peer);
            foreach (var rune in runes)
                world.Delta.RemoveSharedObject(rune.Id, InstanceProtocol.RemoveObject(rune.Id));
            runes.Clear();
        }
    }
}
