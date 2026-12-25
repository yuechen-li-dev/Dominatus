using Dominatus.Core;
using Dominatus.Core.Decision;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Nodes.Steps;
using Dominatus.Core.Runtime;
using Dominatus.Core.Trace;

namespace Dominatus.OptFlow;

/// <summary>
/// A single utility decision with typed inputs and enum goals. Declare the options once
/// in a parameterless DominatusState root. Score delegates read Observation on each tick.
/// </summary>
public abstract class DominatusAgent<TObservation, TGoal> where TGoal : struct, Enum
{
    private readonly object gate = new();
    private readonly Dictionary<StateId, TGoal> goals = new();
    private readonly Dictionary<TGoal, float> scores = new();
    private HfsmGraph? graph;
    private AiWorld? world;
    private AiAgent? agent;
    private bool running;
    private bool scoring;
    private TObservation observation = default!;

    // OptFlow supplies these bindings without reflection or virtual calls in the constructor.
    protected abstract string DecisionId { get; }
    protected abstract IEnumerator<AiStep> DefineDecision();

    /// <summary>Available to scorers during Think. Capture the scorer, not an observation.</summary>
    protected TObservation Observation => scoring
        ? observation
        : throw new InvalidOperationException("Read Observation inside an option scorer.");

    /// <summary>Last committed goal, or default before the first decision.</summary>
    public TGoal Goal { get; private set; }

    /// <summary>Optional ordinary kernel trace, including DecisionReport and transitions.</summary>
    public IAiTraceSink? Trace { get; set; }

    /// <summary>Most recently evaluated utility, before hysteresis and commitment.</summary>
    public float Score(TGoal goal)
    {
        lock (gate)
        {
            return scores[goal];
        }
    }

    protected UtilityOption Option(TGoal goal, Func<TObservation, float> score)
    {
        ArgumentNullException.ThrowIfNull(score);
        return Option(goal, () => score(Observation));
    }

    protected UtilityOption Option(TGoal goal, Func<float> score)
    {
        ArgumentNullException.ThrowIfNull(score);
        string name = Enum.GetName(goal) ?? throw new ArgumentException("Unknown goal.", nameof(goal));
        return Ai.Option(name, new Consideration((_, _) =>
        {
            float value = score();
            if (!float.IsFinite(value))
            {
                throw new InvalidOperationException($"Non-finite score for {DecisionId}/{name}.");
            }
            float utility = Math.Clamp(value, 0f, 1f);
            scores[goal] = utility;
            return utility;
        }), StateId.Of(name));
    }

    protected Decide Decide(params UtilityOption[] options) => Decide(default(DecisionPolicy), options);

    protected Decide Decide(DecisionPolicy policy, params UtilityOption[] options) =>
        new(new DecisionSlot(DecisionId), options, policy);

    /// <summary>Advance one persistent agent by the supplied simulation time in seconds.</summary>
    public TGoal Think(TObservation input, float deltaSeconds = 0) => Evaluate(input, deltaSeconds, false);

    /// <summary>
    /// Make an independent choice using a fresh kernel, even on ties. Useful for a shared
    /// policy when each observation contains all durable memory. Discards prior history.
    /// </summary>
    public TGoal ThinkOnce(TObservation input) => Evaluate(input, 0, true);

    private TGoal Evaluate(TObservation input, float deltaSeconds, bool independent)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        }
        lock (gate)
        {
            if (running)
            {
                throw new InvalidOperationException("Cannot re-enter a running decision.");
            }
            running = true;
            try
            {
                graph ??= BuildGraph();
                if (independent || agent is null)
                {
                    Goal = default;
                    agent = new AiAgent(new HfsmInstance(graph));
                    world = new AiWorld();
                    world.Add(agent);
                }

                agent.Brain.Trace = Trace;
                observation = input;
                scoring = true;
                world!.Tick(deltaSeconds);
                // A transition commits this tick. The target iterator starts next tick.
                Goal = goals[agent.Brain.GetActivePath()[^1]];
                return Goal;
            }
            catch
            {
                // An interrupted tick must not leave a partially advanced policy.
                scores.Clear();
                independent = true;
                throw;
            }
            finally
            {
                observation = default!;
                scoring = false;
                running = false;
                if (independent)
                {
                    agent = null;
                    world = null;
                }
            }
        }
    }

    private HfsmGraph BuildGraph()
    {
        using var steps = DefineDecision();
        if (!steps.MoveNext() || steps.Current is not Decide decision || steps.MoveNext()
            || decision.Options.Count == 0)
        {
            throw new InvalidOperationException($"{DecisionId} must yield exactly one non-empty Decide.");
        }
        var policy = decision.Policy;
        if (!Valid(policy.Hysteresis) || !Valid(policy.MinCommitSeconds) || !Valid(policy.TieEpsilon))
        {
            throw new InvalidOperationException($"{DecisionId} requires finite, non-negative policy values.");
        }
        var result = new HfsmGraph { Root = StateId.Of(DecisionId) };
        result.Add(result.Root, Run);
        goals.Clear();
        foreach (var option in decision.Options)
        {
            if (!Enum.TryParse<TGoal>(option.Target.Value, out var goal) || !Enum.IsDefined(goal)
                || option.Target == result.Root || !goals.TryAdd(option.Target, goal))
            {
                throw new InvalidOperationException($"Invalid or duplicate goal {option.Target} in {DecisionId}.");
            }
            result.Add(option.Target, Run);
        }
        return result;

        static bool Valid(float value) => float.IsFinite(value) && value >= 0;

        IEnumerator<AiStep> Run(AiCtx context)
        {
            while (true)
            {
                yield return decision;
            }
        }
    }
}
