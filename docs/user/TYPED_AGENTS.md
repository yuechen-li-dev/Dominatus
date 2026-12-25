# Typed utility agents

Use `DominatusAgent<TObservation, TGoal>` in Dominatus.OptFlow when one
simulation update needs one choice from a fixed set of enum goals. The
caller supplies a snapshot and owns the effects of the chosen action.

```csharp
using System.Collections.Generic;
using Dominatus.Core.Nodes;
using Dominatus.OptFlow;

public enum BarnGoal { Shelter, Graze }
public readonly record struct BarnObservation(bool Wet, int Hour);

public sealed partial class CowBrain : DominatusAgent<BarnObservation, BarnGoal>
{
    [DominatusState("barn.routine", Root = true)]
    private IEnumerator<AiStep> Choose()
    {
        yield return Decide(
            Option(BarnGoal.Shelter, ShelterValue),
            Option(BarnGoal.Graze, obs => obs.Hour < 18 ? .8f : .1f));
    }

    private float ShelterValue() => Observation.Wet ? .96f : .2f;
}
```

```csharp
var cow = new CowBrain();
BarnGoal activity = cow.Think(new BarnObservation(Wet: true, Hour: 10));
// activity == BarnGoal.Shelter
```

The OptFlow generator binds the annotated method on a top-level partial
class that directly derives from the agent. The NuGet package bundles the
analyzer. For project references, include both projects, with the generator
referenced as an analyzer.

```xml
<ProjectReference Include="../Dominatus.OptFlow/Dominatus.OptFlow.csproj" />
<ProjectReference Include="../Dominatus.OptFlow.Generators/Dominatus.OptFlow.Generators.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" PrivateAssets="all" />
```

## Declaration and scoring

- Declare one parameterless instance root yielding exactly one nonempty
  `Decide`. Its ID names the decision slot and initial state. Give each
  option a distinct named enum value. Goal names identify the target states
  and must differ from the root ID.
- The declaration runs **once per instance** at first use. Put conditions
  inside the score functions. A scorer may take the current observation
  as a parameter or read the protected `Observation` property. During
  scoring, `Goal` is the previous committed choice, initially
  `default(TGoal)`. Make the initial enum value intentional.
- Scores must be finite. Dominatus limits them to the range 0 to 1.
  Read `Score(goal)` after a successful decision to inspect the evaluated
  utility without calling the scorer again. Assign an `IAiTraceSink` to
  `Trace` for the usual kernel transitions and decision reports.

## Choose the lifetime

**Continuous control.** Keep one instance per driver. Call
`brain.Think(snapshot, deltaSeconds)` for every simulation decision.
The default policy has zero thresholds. For pedal smoothing, pass
`new DecisionPolicy(Hysteresis: .035f, MinCommitSeconds: 0)` as the first
argument to `Decide` with `using Dominatus.Core.Decision;`. A positive
minimum commitment requires advancing simulation time. Omitting the
delta advances the clock by zero seconds.

**Independent decisions.** Use `brain.ThinkOnce(snapshot)` when each
snapshot holds the full history, as in a herd advancing through two-hour
shifts. This drops any existing kernel history and starts fresh on each
call. A tie picks the first declared option. Calls on one instance are
serialized. Keep scorers pure since the instance's own fields are shared.

Both paths use one ordinary Dominatus HFSM tick. The result is the
committed state in that tick, even when commitment or hysteresis kept a
lower-scoring option. This helper owns a local world and agent. Use
[explicit OptFlow flows](OPTFLOW_SOURCE_GENERATED_FLOWS.md) for
multi-step orchestration, externally managed worlds or checkpointed
coroutines.
