using Dominatus.Core.Decision;
using Dominatus.Core.Nodes;
using Dominatus.Core.Trace;
using Dominatus.OptFlow;

namespace Dominatus.Core.Tests;

internal enum Activity { Rest, Walk }

internal sealed partial class Walker(DecisionPolicy policy = default) : DominatusAgent<float, Activity>
{
    public int Declarations { get; private set; }
    public int Reads { get; private set; }

    [DominatusState("walker", Root = true)]
    private IEnumerator<AiStep> Choose()
    {
        Declarations++;
        yield return Decide(policy,
            Option(Activity.Rest, RestValue),
            Option(Activity.Walk, distance => distance));
    }

    private float RestValue()
    {
        Reads++;
        return 1 - Observation;
    }
}

internal sealed partial class BadWalker(int count) : DominatusAgent<int, Activity>
{
    [DominatusState("bad", Root = true)]
    private IEnumerator<AiStep> Choose()
    {
        if (count == 0)
        {
            yield return Decide();
        }
        else if (count == 1)
        {
            yield return Decide(Option(Activity.Rest, () => 1), Option(Activity.Rest, () => 0));
        }
        else
        {
            yield return Decide(Option(Activity.Rest, () => 1));
            yield return Decide(Option(Activity.Walk, () => 1));
        }
    }
}

public sealed class DominatusAgentTests
{
    [Fact]
    public void OneDeclarationScoresLiveObservationsAndReturnsTheCommittedGoalThisTick()
    {
        var trace = new Reports();
        var walker = new Walker(new DecisionPolicy(.1f, 0)) { Trace = trace };
        Assert.Equal(Activity.Walk, walker.Think(1.1f));
        Assert.Equal(1f, walker.Score(Activity.Walk));
        Assert.Equal(0f, walker.Score(Activity.Rest));
        Assert.Equal(Activity.Walk, walker.Think(.48f));
        Assert.Equal("HysteresisBlock", trace.Last!.Reason);
        Assert.Equal(.48f, walker.Score(Activity.Walk));
        Assert.Equal(Activity.Rest, walker.Think(.1f));
        Assert.Equal("Rest", trace.Last!.BestId);
        Assert.Equal(3, trace.Count);
        Assert.Equal(3, walker.Reads);
        Assert.Equal(1, walker.Declarations);
    }

    [Fact]
    public void CommitmentUsesSimulationSecondsAndHistoryBelongsToOneAgent()
    {
        var first = new Walker(new DecisionPolicy(0, .25f));
        var second = new Walker(new DecisionPolicy(0, .25f));
        Assert.Equal(Activity.Walk, first.Think(1f, .125f));
        Assert.Equal(Activity.Rest, second.Think(0f, .125f));
        Assert.Equal(Activity.Walk, first.Think(0f, .125f));
        Assert.Equal(Activity.Rest, first.Think(0f, .125f));
    }

    [Fact]
    public void IndependentChoicesUseAuthoredTieOrderEvenAcrossConcurrentCallers()
    {
        var walker = new Walker();
        Assert.Equal(Activity.Walk, walker.Think(1));
        Assert.Equal(Activity.Walk, walker.Think(.5f));
        Assert.Equal(Activity.Rest, walker.ThinkOnce(.5f));
        Parallel.For(0, 200, i =>
        {
            bool walk = i % 2 == 0;
            Assert.Equal(walk ? Activity.Walk : Activity.Rest, walker.ThinkOnce(walk ? 1 : .5f));
        });
        Assert.Equal(1, walker.Declarations);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MalformedDeclarationsFailBeforeScoring(int count)
    {
        var walker = new BadWalker(count);
        Assert.Throws<InvalidOperationException>(() => walker.Think(1));
    }

    [Fact]
    public void InvalidTimeOrUtilityCannotSilentlyChooseTheFirstGoal()
    {
        var walker = new Walker();
        Assert.Throws<ArgumentOutOfRangeException>(() => walker.Think(1, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => walker.Think(1, float.NaN));
        Assert.Throws<InvalidOperationException>(() => walker.Think(float.NaN));
        Assert.Equal(Activity.Walk, walker.Think(1));
    }

    private sealed class Reports : IAiTraceSink
    {
        public DecisionReport? Last { get; private set; }
        public int Count { get; private set; }
        public void OnEnter(StateId state, float time, string reason) { }
        public void OnExit(StateId state, float time, string reason) { }
        public void OnTransition(StateId from, StateId to, float time, string reason) { }
        public void OnYield(StateId state, float time, object yielded)
        {
            if (yielded is DecisionReport report)
            {
                Count++;
                Last = report;
            }
        }
    }
}
