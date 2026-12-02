using Romsg;
using Ro3Emu.Bot;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Tests;

/// <summary>
/// Issue #121: a normal attack waits for the swing before it, so a burst of clicks does not hit at click speed. A press
/// during the swing is held and cast when the running skill allows it (CombatService.QueueCast, after its
/// _iInterruptedType), within CombatService.SwingJitterMs of the swing's end at the earliest.
/// </summary>
public sealed partial class SkillCombatTests
{
    private const int NoviceAttack = 1000001;
    private const int ArcherAttack = 1300001;

    [ClientDataFact]
    public async Task ANormalAttackWaitsForTheSwingBeforeIt()
    {
        await using var alice = await InWorld("Alice");
        var target = await Target("alice", stationary: true);
        await Loop.InvokeAsync(() => { target.Hp = 1_000_000; return Task.CompletedTask; });

        long end = await SwingAsync(alice, Session("alice"), NoviceAttack, target.Uid);
        await PressIsHeldUntilTheSwingEndsAsync(alice, NoviceAttack, target.Uid, end);

        // Turning to another target is held the same way: the client plays the swing out.
        var other = await Target("alice", stationary: true);
        await Loop.InvokeAsync(() => { other.Hp = 1_000_000; return Task.CompletedTask; });
        await alice.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = NoviceAttack, TargetId = other.Uid });
        Assert.Equal(0, (await Next(alice, CombatService.UseSkill, CastSkillRsp.Parser)).Result);
    }

    [ClientDataFact]
    public async Task ASwingTakenInTheSlackStartsWhenTheOneBeforeEnds()
    {
        // Holding the key sends a request every 200 ms; started at once, the slack came off every swing.
        await using var alice = await InWorld("Alice");
        var target = await Target("alice", stationary: true);
        await Loop.InvokeAsync(() => { target.Hp = 1_000_000; return Task.CompletedTask; });
        var session = Session("alice");
        await alice.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = NoviceAttack, TargetId = target.Uid });
        Assert.Equal(0, (await Next(alice, CombatService.UseSkill, CastSkillRsp.Parser)).Result);
        long end = await Loop.InvokeAsync(() => Task.FromResult(
            session.SkillCast!.StartMs + session.SkillCast.ChantMs + session.SkillCast.ActionMs));
        long wait = end - CombatService.SwingJitterMs + 40 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait));
        Assert.True(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < end, "the test ran past the swing; nothing left to check");
        await alice.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = NoviceAttack, TargetId = target.Uid });
        Assert.Equal(0, (await Next(alice, CombatService.UseSkill, CastSkillRsp.Parser)).Result);
        long next = await Loop.InvokeAsync(() => Task.FromResult(session.SkillCast!.StartMs));
        Assert.True(next >= end, $"the next swing started {end - next} ms before the one before it ended");
    }

    [ClientDataFact]
    public async Task ClicksAlternatingBetweenTwoTargetsDoNotSwingFaster()
    {
        // A modified client restarted the swing with every click by alternating its target: hits at click speed. A turn
        // to another target is taken, but its swing starts when the one in flight ends (CombatService.SwingTurnLeft).
        await using var alice = await InWorld("Alice");
        var a = await Target("alice", stationary: true);
        var b = await Target("alice", stationary: true);
        await Loop.InvokeAsync(() => { a.Hp = b.Hp = 1_000_000_000; return Task.CompletedTask; });
        long self = await Loop.InvokeAsync(() => Task.FromResult(Session("alice").Role!.Id));
        await alice.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = NoviceAttack, TargetId = a.Uid });
        Assert.Equal(0, (await Next(alice, CombatService.UseSkill, CastSkillRsp.Parser)).Result);
        int action = await Loop.InvokeAsync(() => Task.FromResult(Session("alice").SkillCast!.ActionMs));
        var started = DateTime.UtcNow;
        for (int click = 1; DateTime.UtcNow - started < TimeSpan.FromSeconds(3); click++)
        {
            await Task.Delay(100);
            await alice.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = NoviceAttack, TargetId = click % 2 == 0 ? a.Uid : b.Uid });
        }
        await Task.Delay(action + 500);
        int hits = alice.Inbox.Snapshot().Count(e => e.IsGame(CombatService.SkillHit) && SkillHitInfo.Parser.ParseFrom(e.Body).SrcID == self);
        // At most one swing per action time over the 3 s and the wait after them, the first one included.
        Assert.InRange(hits, 0, (int)Math.Ceiling((3000.0 + action + 500) / action) + 1);
    }

    [ClientDataFact]
    public async Task AnArcherNormalAttackWaitsForTheSwingBeforeIt()
    {
        await using var archer = await InWorld("Archer");
        await Gm("archer", "!job 3100");
        await HoldInMainHand("archer", Bow);
        var target = await Target("archer", stationary: true);
        await Loop.InvokeAsync(() => { target.Hp = 1_000_000; return Task.CompletedTask; });

        // HunterAttack has _iIsNormalAtk == 0, yet a press during its swing waits all the same.
        long end = await SwingAsync(archer, Session("archer"), ArcherAttack, target.Uid);
        await PressIsHeldUntilTheSwingEndsAsync(archer, ArcherAttack, target.Uid, end);
    }

    /// <summary>Casts <paramref name="skillId"/> and returns when its swing ends.</summary>
    private async Task<long> SwingAsync(BotClient bot, GameSession session, int skillId, long targetId)
    {
        await bot.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = skillId, TargetId = targetId });
        Assert.Equal(0, (await Next(bot, CombatService.UseSkill, CastSkillRsp.Parser)).Result);
        return await Loop.InvokeAsync(() => Task.FromResult(
            session.SkillCast!.StartMs + session.SkillCast.ChantMs + session.SkillCast.ActionMs));
    }

    /// <summary>A second press in the middle of the swing is not refused: it is answered once the swing ends.</summary>
    private static async Task PressIsHeldUntilTheSwingEndsAsync(BotClient bot, int skillId, long targetId, long end)
    {
        Assert.True(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < end - CombatService.SwingJitterMs, "the test ran past the swing; nothing left to check");
        await bot.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = skillId, TargetId = targetId });
        Assert.Equal(0, (await Next(bot, CombatService.UseSkill, CastSkillRsp.Parser)).Result);
        Assert.True(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= end - CombatService.SwingJitterMs,
            $"the held press was cast {end - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} ms before the swing ended");
    }

    /// <summary>LC_Skill_RunTimeContext.SkillCanInterrupted: the running skill decides, not _bCancelCast of the next one.</summary>
    [ClientDataFact]
    public async Task ARunningCastGivesWayByItsOwnInterruptRule()
    {
        const int SwordAttack = 1001001; // _iInterruptedType 1
        const int Bash = 1100101; // _iInterruptedType 2, _bCancelCast 0, its show can be interrupted 400 ms into its 1000 ms
        await using var alice = await InWorld("Alice");
        await Gm("alice", "!lvl 14");
        await Gm("alice", "!job 1100"); await Teach("alice", 11001);
        var target = await Target("alice", stationary: true);
        await Loop.InvokeAsync(() => { target.Hp = 1_000_000; return Task.CompletedTask; });
        var session = Session("alice");
        async Task<int> Cast(int skill)
        {
            await alice.SendGameAsync(CombatService.UseSkill, new CastSkillReq { SkillId = skill, TargetId = target.Uid });
            return (await Next(alice, CombatService.UseSkill, CastSkillRsp.Parser)).Result;
        }

        // A skill cuts a swing at once, whatever its own _bCancelCast.
        Assert.Equal(0, await Cast(SwordAttack));
        Assert.Equal(0, await Cast(Bash));
        long start = await Loop.InvokeAsync(() => Task.FromResult(session.SkillCast!.StartMs));

        // Before Bash's interrupt time a swing does not get in: the press is held (CombatService.QueueCast, as the client
        // holds one for PublicParamConfig MaxCacheSkillTime) and cast once Bash gives way.
        Assert.True(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < start + 400 - CombatService.SwingJitterMs, "the test ran past the interrupt time; nothing left to check");
        Assert.Equal(0, await Cast(SwordAttack));
        long swing = await Loop.InvokeAsync(() => Task.FromResult(session.SkillCast!.StartMs));
        Assert.True(swing >= start + 400 - CombatService.SwingJitterMs, $"the swing cut Bash {start + 400 - swing} ms before its interrupt time");
    }
}
