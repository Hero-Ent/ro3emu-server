using Romsg;

namespace Ro3Emu.Server.Game;

/// <summary>
/// What the GM's guild-war simulation (GvgSimService, "!gvg", a test aid, not original) reads of the guilds and the war
/// warehouse it fills. Reads are made on the game loop; the stock change is an ordinary guild operation.
/// </summary>
public sealed partial class GuildService
{
    /// <summary>The guild a role belongs to, or 0.</summary>
    internal long GuildOf(long role) => store.ForRole(role)?.Id ?? 0;

    /// <summary>A guild's name, member count, member cap and auto-accept; null when there is no such guild.</summary>
    internal (string Name, int Members, long Max, bool AutoAccept)? GuildFacts(long guildId) =>
        store.Get(guildId) is { } g ? (g.Name, g.Members.Count, MaxMembers(g), g.AutoAccept) : null;

    /// <summary>The roles waiting in a guild's application list.</summary>
    internal long[] Applicants(long guildId) => store.Get(guildId) is { } g ? [.. g.Applications.Keys] : [];

    internal Task TopUpWartimeStockAsync(long guildId, IReadOnlyDictionary<int, int> stock) => Wartime.TopUpWartimeStockAsync(guildId, stock);
    internal Task<int> GiveWarSlotAsync(long guildId, long role, WartimeToolType type, int bag = 0) => Wartime.GiveWarSlotAsync(guildId, role, type, bag);
}
