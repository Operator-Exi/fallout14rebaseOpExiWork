// #Astra Added - AI mobs remember their post and where they were last hit from, and a hit wakes a sleeping mob
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators;
using Content.Shared._ft14.PowerArmor.Frame;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Components;
using Content.Shared.NPC;
using Content.Shared.NPC.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._ft14.NPC;

/// <summary>
/// Three small jobs for mobs with HTN and <see cref="Content.Shared._ft14.NPC.ProximityNPCComponent"/>:
/// <list type="bullet">
/// <item>writes the spot the mob was map initialised at to its blackboard, the post NPCReturnToPostCompound walks back to</item>
/// <item>a hit from a player wakes it and keeps it awake for a while, even with no player in wake range</item>
/// <item>writes where that hit came from to its blackboard, the spot NPCGoToAttackerCompound walks to</item>
/// </list>
/// The mob does not need NPCRetaliation for any of this.
/// </summary>
public sealed partial class AwarenessNPCSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private DownedGraceSystem _grace = default!;
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private PowerArmorTargetSystem _powerArmor = default!;
    [Dependency] private ProximityNPCSystem _proximity = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <summary>
    /// Blackboard key for the post, an <see cref="EntityCoordinates"/>.
    /// </summary>
    public const string HomeKey = "HomeCoordinates";

    /// <summary>
    /// Blackboard key for where the last hit came from, an <see cref="EntityCoordinates"/>.
    /// </summary>
    public const string AttackerKey = "AttackerCoordinates";

    /// <summary>
    /// A walk back to the post that gets no closer for this long is given up, and the mob's post becomes where it stands.
    /// Without this a mob whose post can't be reached would ask for a new path about twice a second for as long as it is awake.
    /// </summary>
    private static readonly TimeSpan ReturnStallTime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Getting this many tiles closer counts as progress.
    /// </summary>
    private const float ReturnProgressStep = 2f;

    /// <summary>
    /// A mob plans about twice a second. Longer than this without a check means the walk was interrupted, so the stall clock starts over.
    /// </summary>
    private static readonly TimeSpan ReturnCheckGap = TimeSpan.FromSeconds(3);

    /// <summary>
    /// This many walks back that fail one after the other (no path) and the post is given up at once, without
    /// waiting out <see cref="ReturnStallTime"/>. Each failed walk is a path request.
    /// </summary>
    private const int ReturnMaxFailures = 3;

    private TimeSpan _memory;

    // Mobs whose post moved while they were walking to the old one. Their walk is dropped in Update, never where
    // the post is set: that can be inside the mob's own planning (CheckReturn).
    private readonly List<EntityUid> _rehomed = new();

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_config, AwarenessCVars.AttackerMemory, v => _memory = TimeSpan.FromSeconds(Math.Max(v, 0f)), true);

        SubscribeLocalEvent<AwarenessNPCComponent, DamageDealtEvent>(OnDamageDealt);
        SubscribeLocalEvent<AwarenessNPCComponent, DisarmedEvent>(OnDisarmed);
    }

    /// <summary>
    /// Called by <see cref="ProximityNPCSystem"/> when a proximity mob is map initialised.
    /// </summary>
    public void SetUp(EntityUid uid)
    {
        if (!TryComp<HTNComponent>(uid, out var htn))
            return;

        EnsureComp<AwarenessNPCComponent>(uid);
        SetHome(uid, htn);
    }

    /// <summary>
    /// Makes where the mob stands now the post it returns to.
    /// The key is only ever overwritten, never removed: a plan that walks to it may start at any later time.
    /// </summary>
    public void SetHome(EntityUid uid, HTNComponent htn)
    {
        // Pets, companions, wave attackers: no post, they stand where they are left
        if (HasComp<NPCNoPostComponent>(uid))
            return;

        var xform = Transform(uid);

        if (xform.MapID == MapId.Nullspace)
            return;

        htn.Blackboard.SetValue(HomeKey, _transform.GetMoverCoordinates(uid, xform));

        // Already walking to the old post: steering has the old spot, so that walk has to be dropped
        if (htn.Plan?.CurrentOperator is MoveToOperator { TargetKey: HomeKey })
            _rehomed.Add(uid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_rehomed.Count == 0)
            return;

        foreach (var uid in _rehomed)
        {
            // Does nothing for a mob that is gone or has no HTN any more
            _htn.ForceReplan(uid);
        }

        _rehomed.Clear();
    }

    /// <summary>
    /// Called by AwayFromPostPrecondition each time a mob that is away from its post plans.
    /// True if it should walk back. False once the walk has stalled or failed too often, and then where it stands is its post.
    /// </summary>
    public bool CheckReturn(EntityUid uid, float distance)
    {
        if (!TryComp<AwarenessNPCComponent>(uid, out var comp))
            return true;

        var now = _timing.CurTime;

        // A post that can't be reached fails the walk straight away, every time. Three of those in a row and it
        // is given up, without asking for paths until the stall rule below notices.
        if (TryComp<HTNComponent>(uid, out var failedHtn) &&
            failedHtn.LastFailureKind == HTNFailureKind.OperatorFailed &&
            failedHtn.LastFailureTime > comp.ReturnFailureCounted &&
            failedHtn.LastFailedTask?.Operator is MoveToOperator { TargetKey: HomeKey })
        {
            comp.ReturnFailureCounted = failedHtn.LastFailureTime;
            comp.ReturnFailures++;

            if (comp.ReturnFailures >= ReturnMaxFailures)
            {
                comp.ReturnFailures = 0;
                SetHome(uid, failedHtn);
                return false;
            }
        }

        var fresh = comp.ReturnCheckedTime is not { } last || now - last > ReturnCheckGap;
        comp.ReturnCheckedTime = now;

        if (fresh || distance <= comp.ReturnProgressDistance - ReturnProgressStep)
        {
            comp.ReturnProgressTime = now;
            comp.ReturnProgressDistance = distance;
            return true;
        }

        if (now - comp.ReturnProgressTime < ReturnStallTime)
            return true;

        if (TryComp<HTNComponent>(uid, out var htn))
            SetHome(uid, htn);

        return false;
    }

    /// <summary>
    /// Called by AwayFromPostPrecondition when a mob plans while standing at its post: failed walks back count from zero again.
    /// </summary>
    public void AtPost(EntityUid uid)
    {
        if (TryComp<AwarenessNPCComponent>(uid, out var comp))
            comp.ReturnFailures = 0;
    }

    /// <summary>
    /// Called by the proximity sleep sweep for every mob it looks at.
    /// Returns true while the mob should be left awake because it was attacked a moment ago.
    /// </summary>
    public bool SweepCheck(EntityUid uid, bool recruited)
    {
        if (!TryComp<AwarenessNPCComponent>(uid, out var comp))
            return false;

        if (recruited)
        {
            comp.WasRecruited = true;
        }
        else if (comp.WasRecruited)
        {
            // Let go by its commander: stay here, as before, and don't walk back to where it was found.
            comp.WasRecruited = false;

            if (TryComp<HTNComponent>(uid, out var htn))
                SetHome(uid, htn);
        }

        return _timing.CurTime < comp.AwakeUntil;
    }

    /// <summary>
    /// True while the mob still remembers where it was hit from.
    /// </summary>
    public bool RemembersAttacker(EntityUid uid)
    {
        return TryComp<AwarenessNPCComponent>(uid, out var comp) && _timing.CurTime < comp.AttackerMemoryEnd;
    }

    /// <summary>
    /// Tells the mob it was attacked by this entity from where the entity stands now.
    /// A player's attack also wakes it and keeps it awake for a while. Another AI mob's attack is only noted by a mob
    /// that is awake already, so two packs with no player near cannot keep each other awake.
    /// Does nothing for mobs without the component.
    /// </summary>
    public void NoteAttacker(Entity<AwarenessNPCComponent?> ent, EntityUid attacker)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !TryComp<HTNComponent>(ent.Owner, out var htn))
            return;

        var xform = Transform(attacker);

        if (xform.MapID == MapId.Nullspace)
            return;

        var byPlayer = IsPlayer(attacker);

        if (!byPlayer && !HasComp<ActiveNPCComponent>(ent.Owner))
            return;

        var now = _timing.CurTime;
        var remembered = now < ent.Comp.AttackerMemoryEnd;

        ent.Comp.LastAttacker = attacker;
        ent.Comp.AttackerMemoryEnd = now + _memory;
        // Only ever overwritten, never removed, see EndAttackerMemory
        htn.Blackboard.SetValue(AttackerKey, _transform.GetMoverCoordinates(attacker, xform));

        if (byPlayer)
        {
            ent.Comp.AwakeUntil = now + _memory;
            _proximity.WakeForThreat(ent.Owner);
        }

        // Under steady fire one replan is enough, the plan it makes keeps running.
        if (!remembered)
            _htn.Replan(htn);
    }

    /// <summary>
    /// True for a mob a player is in control of, also when the player sits in power armour.
    /// </summary>
    private bool IsPlayer(EntityUid uid)
    {
        uid = _powerArmor.Occupant(uid);
        return HasComp<ActorComponent>(uid) || HasComp<ActorComponent>(_powerArmor.Exposed(uid));
    }

    /// <summary>
    /// Drops the memory of this attacker, if it is the one remembered.
    /// </summary>
    public void ForgetAttacker(Entity<AwarenessNPCComponent?> ent, EntityUid attacker)
    {
        if (!Resolve(ent, ref ent.Comp, false) || ent.Comp.LastAttacker != attacker)
            return;

        EndAttackerMemory(ent);
    }

    /// <summary>
    /// Ends the memory of where the last hit came from. Called by EndAttackerMemoryOperator when the walk there is over.
    /// The spot stays on the blackboard on purpose. A plan worked out a moment ago may still start its walk to it,
    /// and MoveToOperator throws if its key is gone. Whether the spot still means anything is decided here only.
    /// </summary>
    public void EndAttackerMemory(Entity<AwarenessNPCComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        ent.Comp.LastAttacker = null;
        ent.Comp.AttackerMemoryEnd = TimeSpan.Zero;
    }

    /// <summary>
    /// A shove ends a downed-target grace like a hit does, also for packmates that give no grace themselves.
    /// </summary>
    private void OnDisarmed(Entity<AwarenessNPCComponent> ent, ref DisarmedEvent args)
    {
        if (args.Source == ent.Owner || TerminatingOrDeleted(args.Source))
            return;

        _grace.OnDamagedBy(ent.Owner, _powerArmor.Occupant(args.Source));
    }

    private void OnDamageDealt(Entity<AwarenessNPCComponent> ent, ref DamageDealtEvent args)
    {
        // Only hits somebody dealt. Fire, radiation and the like have no origin and must not keep a mob awake.
        if (!args.AnyPositive || args.Origin is not { } origin || TerminatingOrDeleted(origin))
            return;

        var attacker = _powerArmor.Occupant(origin);

        if (attacker == ent.Owner || !HasComp<MobStateComponent>(attacker))
            return;

        _grace.OnDamagedBy(ent.Owner, attacker);

        if (_faction.IsEntityFriendly(ent.Owner, attacker))
            return;

        NoteAttacker((ent.Owner, ent.Comp), attacker);
    }
}
