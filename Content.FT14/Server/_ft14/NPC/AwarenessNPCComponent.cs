// #Astra Added - what an AI mob remembers about being attacked, see AwarenessNPCSystem
namespace Content.Server._ft14.NPC;

/// <summary>
/// Put on every mob with HTN and ProximityNPC when it is map initialised. Not meant for prototypes.
/// The post it goes back to and the spot it was last hit from are on its HTN blackboard
/// (<see cref="AwarenessNPCSystem.HomeKey"/>, <see cref="AwarenessNPCSystem.AttackerKey"/>).
/// </summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class AwarenessNPCComponent : Component
{
    /// <summary>
    /// Who hit us last.
    /// </summary>
    [ViewVariables]
    public EntityUid? LastAttacker;

    /// <summary>
    /// When we stop caring where the last hit came from.
    /// </summary>
    [ViewVariables]
    public TimeSpan AttackerMemoryEnd;

    /// <summary>
    /// The proximity sleep leaves us awake until this time, so a shot from far away still gets a reaction.
    /// </summary>
    [ViewVariables]
    public TimeSpan AwakeUntil;

    /// <summary>
    /// Set while a player has us as a follower. When they let us go, where we stand becomes our post.
    /// </summary>
    [ViewVariables]
    public bool WasRecruited;

    /// <summary>
    /// When the walk back to the post last got closer, and how far away it was then.
    /// Used to notice a walk that is going nowhere. See <see cref="AwarenessNPCSystem.CheckReturn"/>.
    /// </summary>
    [ViewVariables]
    public TimeSpan ReturnProgressTime;

    [ViewVariables]
    public float ReturnProgressDistance;

    /// <summary>
    /// When the mob last thought about walking back. A gap means it was busy with something else in between.
    /// </summary>
    [ViewVariables]
    public TimeSpan? ReturnCheckedTime;

    /// <summary>
    /// Walks back to the post that failed one after the other (no path). Back to zero at the post.
    /// </summary>
    [ViewVariables]
    public int ReturnFailures;

    /// <summary>
    /// The HTN failure time of the last failed walk that was counted, so one failure is counted once.
    /// </summary>
    [ViewVariables]
    public TimeSpan ReturnFailureCounted;
}

/// <summary>
/// For prototypes: this mob has no post. It gets no HomeCoordinates, so with nothing to do it stands where it is
/// and never walks back to where it was spawned. For pets and companions, which are led around by players, and
/// wave attackers, which are spawned away from what they attack. Everything else in
/// <see cref="AwarenessNPCSystem"/> still works for it.
/// </summary>
[RegisterComponent]
public sealed partial class NPCNoPostComponent : Component;
