# A creature with a career

[中文技术说明](creature-crew.zh-CN.md) · [Hook map, ladder case and upstream sources](engineering.md) · [Related work and roadmap](prior-art.md) · [Client observations](observations.md)

**Orders change priorities inside the original animal AI.** Giving a raptor a guard order leaves the native `EnemyAIController` in charge. The order identifies a leader, affects which targets are eligible and how they rank, and constrains movement. Taking control from the roster pauses the autonomous update and hands input to the player. The crew record supplies long-term identity and services without starting a human controller.

```mermaid
flowchart TD
    R[Recruit or restore] --> I[CharacterInfo and persistent member ID]
    I --> S[Choose species for settled growth stage]
    S --> B[Creature rig and native animal AI]
    I --> C[Roster, XP, talents, medical and cargo state]
    B --> H{Player in control?}
    H -->|Yes| P[Direct inputs and native limb actions]
    H -->|No| A[EnemyAIController]
    O[Orders, stance and assigned target] --> F[Eligibility, priority and range]
    F --> A
    O --> D[Leader or destination]
    D --> G
    A --> G[Movement and crossing checks]
    G --> M[Animal movement and actions]
    P --> T[Campaign transition]
    M --> T
    C --> T
    T --> I
```

## A diver under guard

1. [Commands.cs](../src/Actions/Commands.cs) records the leader and order. `BeginCommand` clears old intent and routing. `ResetAnimal` preserves genuine survival responses such as fleeing from danger.
2. [Animal.cs](../src/Actions/Animal.cs) adjusts the candidates considered for this raptor. In a defensive stance the leader gets a follow weight of **22**. A nearby, eligible enemy threatening the diver can receive an attack weight of **100**. The native controller still weighs perception, memory, distance and the current target. The numbers are relative weights, never probabilities or instructions to perform an action immediately.
3. Eligibility comes first. `LegalPrey` can exclude a friendly creature, a target beyond the permitted area or a corpse of unknown origin. A high weight cannot make those targets legal. The animal can still respond to danger.
4. [Navigation.cs](../src/Actions/Navigation.cs) supplies formation points or destinations during idle, patrol and follow states. The [boundary checks](../src/Actions/Boundary.cs) require an observed human crossing to follow through an exterior opening. A specific breach request has its own [bounded action](../src/Actions/Obstacle.cs) inside the movement hook. These behaviors need more than a priority change.
5. Switching to the raptor skips the native autonomous update. Releasing control clears held inputs before reevaluating the order. No second decision loop runs in parallel.

## 1. Give the animal a crew identity

[Lifecycle](../src/Lifecycle.cs) associates the custom `ptc_raptor` job with a creature species during creation. [Roster](../src/Roster.cs) makes the character selectable. A stable member identifier links the job, service record, orders and equipment across entity recreation. Several hooks run inside general game methods, so scope checks matter. The face-crop fix below uses a species and job check that also works before the live partner dictionary has been populated.

## 2. Give each input a single owner

[Animal.cs](../src/Actions/Animal.cs) hooks the native `EnemyAIController`. It changes which candidates the animal sees, how strongly it prefers one candidate and when its original movement may run. The job does not start a second human controller. `TakeControl` releases selections and clears temporary attacks and routing. `AnimalStep` checks manual control before allowing the autonomous update. When control returns, it clears held input and stale steering before applying the current order again. Persistent attack recovery is tracked separately, so switching input sources cannot reset it.

A useful test is to start following a diver, select the raptor during pursuit, release the attack key and switch back. Watch for residual movement toward the previous target, an extra attack or a stale selection.

## 3. Prove which targets are eligible

`LegalPrey` combines hostility with the current order, the leader's location, the animal's stance and the local area. A valid target can still lose priority to a closer threat. A corpse requires additional evidence. [Combat state](../src/Combat/State.cs) records hostility around the death event and keeps evidence with the body through its health data. Revival clears that evidence. `HostileCorpse` rejects unknown provenance, allies, crew, pets and machines. The [feeding path](../src/Combat/Hits.cs) checks again when the action takes effect. Direct player feeding has its own control check.

## 4. Treat crossing as an observed event

[Boundary.cs](../src/Actions/Boundary.cs) samples the human leader's position and containing room. When a nearby leader crosses an open exterior gap, the follower gets a short opportunity to travel through that opening in the same direction. The current window lasts at most eight seconds of unpaused simulation time. A closed opening, incapacitated leader, wrong side, excess distance or lost leader makes the passage invalid. A guard assignment can use the same observed human crossing. Issuing the guard order by itself supplies no passage.

Path filtering and final movement checks both matter. A path may become invalid while the animal is moving. The movement check limits active steering and leaves collision, currents and tether forces to the simulation. A raptor washed through a breach needs a different diagnosis from an animal deliberately steering out.

## 5. Separate growth from the active rig

| Level | Body | Native basis |
| --- | --- | --- |
| 0–1 | Juvenile | Unarmored pet |
| 2–3 | Subadult | Adult rig with anterior plates |
| 4–7 | Adult | Adult |
| 8–11 | Prime | Adult |
| 12+ | Veteran | Veteran appearance on the mature rig |

[Biology](../src/Biology.cs) calculates a pending stage after a level change. A qualifying voyage settlement commits growth once. The next body is chosen during creation. This keeps limb references, injuries and joint indices stable during play. [MemberSchema](../src/MemberSchema.cs) validates a detached campaign record before migrating it. The equipment and tether modules reconnect their own identities. A missing controller must not manufacture duplicate equipment during restoration.

## 6. Diagnose a missing upper jaw

A hatchling appeared to have only half a head. The texture was intact. The head, lower jaw and armor are separate sprites. Giving a creature a `CharacterInfo` had activated a human face-sheet calculation in `Limb.Draw`. Each frame the human face index overwrote the source rectangle of the active head sprite. A separate shell hid part of the error on older animals. The roster portrait used that same active sprite.

A fixture with human face index `(2, 1)` made the old code select `(368, 96, 184, 96)` on every stage. The correct rig frame is `(196, 384, 184, 96)`. `UseHumanHeadTile` in [Lifecycle](../src/Lifecycle.cs) skips only the human sheet selection for a matching creature and job. It preserves the frame chosen by the rig. The [portrait code](../src/Equip/WildSkin.cs) then draws the lower jaw and head, adding the head plate only while attached.

[Head regression](../tools/head-test.ps1) repeats the engine calculation and checks three unrelated character fixtures. [Portrait regression](../tests/PortraitProbe.cs) records the final sprite draw calls in both orientations before the GPU. The [verification notes](verification.md) distinguish those checks from live rendering.

## Applying this design to a new species

Start with its native behavior, body parts, feeding rules and passage geometry. Define a job binding and a persistent identifier. Audit all human assumptions in inventory, portraits, recovery, treatment and spawning. Exercise manual handoff and reload before exposing the species on the roster. The implementation here includes raptor-specific joints, diet, attack selection and equipment anchors. It is a worked example for mod authors.
