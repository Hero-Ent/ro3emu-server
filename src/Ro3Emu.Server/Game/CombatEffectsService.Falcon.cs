using System.Text.Json;
using Romsg;
using Ro3Emu.Server.Maps;

namespace Ro3Emu.Server.Game;

/// <summary>
/// Blitz Beat's falcon flight. The skill's projectile EffectData (13102200 for _iScriptShow 13102, used by Blitz Beat
/// 13102 and its auto-cast row 13110) is a m_kBulletData with m_eBulletType 3 (enum_BulletTrackType.Falcon; 7 is
/// FalconArc) and an empty m_kBulletName: it is the owner's Falcon pendant flying to the target and back, not a
/// projectile. The client plays it only from a SkillEffectDisplayNotify of type 5 (enum_DisplayEffectType.PendantShow):
/// LC_PerformEffect_Mgr.PlayPendantShow -> LC_Pendant_Manager.PendantPerform (picks the pendant of type Falcon when
/// m_kDamage.m_kBulletData.m_eBulletType is Falcon or FalconArc) -> LC_Pendant_Falcon.ChangeState(Perform), which flies
/// to the target unit's m_kTargetSocket in m_kBulletFalcon.m_iToTargetTime ms and returns in m_iFalconReturnTime ms.
/// Sent as a SkillFixTimeBulletNotify it drew nothing: LC_BulletEmit_Mgr has no Falcon track, so the monster only
/// took damage.
/// </summary>
public sealed partial class CombatEffectsService
{
    private const int FalconTrack = 3, FalconArcTrack = 7, WolfTrack = 8, PendantShowEffect = 5;

    private static readonly long[] PendantScales = [100, 1000];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> _pendantEffects = new();

    /// <summary>
    /// The pendant charge of a skill show: the first EffectData row whose m_kBulletData is on the Falcon, FalconArc or Wolf
    /// track, 0 when there is none. BulletEffect cannot find these, as it only takes bullets with a prefab and their
    /// m_kBulletName is empty, so Blitz Beat and Warg Strike drew no falcon or wolf going to the target. The rows are the
    /// show's own (show*100.., Warg Strike 13316 -> 1331602, Warg Bite 13321 -> 1332103, the auto-cast 1310200 ->
    /// 131020002) or one digit further (Blitz Beat 13102 -> 13102200).
    /// </summary>
    private int PendantEffect(long scriptShow) => _pendantEffects.GetOrAdd(scriptShow, show =>
    {
        foreach (long scale in PendantScales)
            for (long id = show * scale; id < (show + 1) * scale && id <= int.MaxValue; id++)
                if (FalconFlightMs((int)id, 0) != null || WolfRunMs((int)id, 0) != null) return (int)id;
        return 0;
    });

    /// <summary>A Falcon/FalconArc-track effect's flight time to the target in ms, null when it is not a falcon flight
    /// (CombatService.PendantRunMs; the speed's unit is (inferred) metres per second, as for the wolf).</summary>
    private int? FalconFlightMs(int effectId, float distance) => PendantRunMs(effectId, distance, FalconTrack, FalconArcTrack);

    /// <summary>Sends the falcon to the cast's target and waits for it to arrive before the hit is applied. Returns
    /// false when the caster can no longer apply the cast's effects after the wait.</summary>
    private async Task<bool> FalconFlightAsync(GameSession s, ActiveSkillCast action, int skillId, bool highLevel, int effectId,
        IReadOnlyList<MonsterUnit> targets, GameSession[] players, Func<bool> canApplyMoreEffects)
    {
        if (s.Role == null) return false;
        // One falcon: a second PendantShow restarts its flight (LC_Pendant_Falcon.ChangeState -> _resetPerformAll), so
        // it dives on the locked target and the others are the splash around it (inferred: the first one otherwise).
        if (FalconTarget(action.Request.TargetId, targets, players) is not { } target) return true;
        var (targetId, targetPos) = target;
        await SendSkillEffectAsync(s, new SkillEffectDisplayNotify
        {
            SourceId = s.Role.Id, MasterId = s.Role.Id, TargetId = targetId, TargetPos = targetPos.Clone(),
            EffectId = effectId, EffectType = PendantShowEffect, SkillId = skillId,
        }, highLevel);
        // The damage lands when the falcon reaches the target (inferred from m_kBulletFalcon.m_iToTargetTime).
        int flight = FalconFlightMs(effectId, Distance(s.Position, targetPos)) ?? 0;
        if (flight <= 50) return true;
        await Task.Delay(Math.Min(flight, 1000));
        return canApplyMoreEffects();
    }

    private static (long Id, Vec3 Pos)? FalconTarget(long requested, IReadOnlyList<MonsterUnit> targets,
        GameSession[] players)
    {
        var monster = targets.FirstOrDefault(m => m.Uid == requested) ?? (targets.Count > 0 ? targets[0] : null);
        if (monster != null) return (monster.Uid, monster.Pos);
        var player = players.FirstOrDefault(p => p.Role?.Id == requested)
            ?? players.FirstOrDefault(p => p.Role != null);
        return player?.Role is { } role ? (role.Id, player.Position) : null;
    }

    /// <summary>LC_Pendant_Wolf._effectData: a Wolf-track (m_eBulletType 8) effect's run time to the target, from
    /// m_kBulletWolf.m_iToTargetSpeed (control type 1) or m_iToTargetTime (ms). Null when it is not a Wolf pendant charge.
    /// The speed's unit is (inferred) metres per second.</summary>
    private int? WolfRunMs(int effectId, float distance) => PendantRunMs(effectId, distance, WolfTrack);
    /// <summary>
    /// A pendant-track effect's run to its target in ms, null when the effect's m_kBulletData is on neither
    /// <paramref name="track"/> nor <paramref name="otherTrack"/> (enum_BulletTrackType: 8 Wolf reads m_kBulletWolf; 3 Falcon reads m_kBulletFalcon;
    /// 7 FalconArc the bullet's life time, inferred). m_iBulletControlType 1 (Speed) is distance / m_iToTargetSpeed,
    /// otherwise m_iToTargetTime (LC_Pendant_Wolf / LC_Pendant_Falcon.ChangeState).
    /// </summary>
    private int? PendantRunMs(int effectId, float distance, int track, int otherTrack = -1)
    {
        var effects = _data.SkillTemplateTable("Lua_Config_EffectData");
        if (!effects.TryGetValue(effectId.ToString(), out var e) || !e.TryGetProperty("m_kDamage", out var dmg)
            || !dmg.TryGetProperty("m_kBulletData", out var b) || !b.TryGetProperty("m_eBulletType", out var type)
            || !type.TryGetInt32(out int kind) || (kind != track && kind != otherTrack)) return null;
        if (kind == FalconArcTrack)
            return b.TryGetProperty("m_fBulletLifeTime", out var life) && life.ValueKind == JsonValueKind.Number
                ? (int)life.GetDouble() : 0;
        bool wolf = kind == WolfTrack;
        if (!b.TryGetProperty(wolf ? "m_kBulletWolf" : "m_kBulletFalcon", out var run)) return wolf ? null : 0;
        if (b.TryGetProperty("m_iBulletControlType", out var c) && c.TryGetInt32(out int control) && control == 1
            && run.TryGetProperty("m_iToTargetSpeed", out var speed) && speed.ValueKind == JsonValueKind.Number
            && speed.GetDouble() > 0)
            return (int)Math.Round(distance / speed.GetDouble() * 1000);
        return run.TryGetProperty("m_iToTargetTime", out var t) && t.TryGetInt32(out int ms) ? ms : 0;
    }
}
