using Ariadne.OptFlow;
using Dominatus.Core;
using Dominatus.Core.Blackboard;
using Dominatus.Core.Hfsm;
using Dominatus.Core.Nodes;
using Dominatus.Core.Runtime;
using Dominatus.OptFlow;

namespace Dominatus.Robotics.Quadcopter;

public sealed record SupervisoryEvidence(float Roll, float Rate, int CommandsWhileWaiting,
    bool Approved, bool Disarmed, int Commands, string Status);

/// <summary>Simulation-only review of an existing deterministic roll controller.
/// The human can end the simulated run after a stable observation; no model or raw motor access.</summary>
public static class SupervisoryDemo
{
    public static SupervisoryEvidence Run(bool approve)
    {
        var world = QuadcopterAttitudeController.CreateSimulation(18f, out var vehicle, out var plant);
        using var host = (ActuatorHost)world.Actuator;
        var human = new HumanInteraction();
        human.RegisterDialogueHandlers(host);
        var choice = new BbKey<string>("review.choice");
        float roll = float.NaN, rate = float.NaN;
        string status = "stabilizing";
        bool Stable() => MathF.Abs(vehicle.Bb.GetOrDefault(QuadcopterAttitudeController.Memory.RollDegrees, float.NaN)) < QuadcopterAttitudeController.LevelToleranceDegrees &&
            MathF.Abs(vehicle.Bb.GetOrDefault(QuadcopterAttitudeController.Memory.RollRateDegreesPerSecond, float.NaN)) < QuadcopterAttitudeController.RateToleranceDegreesPerSecond;
        IEnumerator<AiStep> Supervisor(AiCtx ctx)
        {
            yield return Ai.Until(_ => Stable());
            roll = vehicle.Bb.GetOrDefault(QuadcopterAttitudeController.Memory.RollDegrees, float.NaN);
            rate = vehicle.Bb.GetOrDefault(QuadcopterAttitudeController.Memory.RollRateDegreesPerSecond, float.NaN);
            status = "awaiting review";
            yield return Diag.Choose("sim.review", $"Simulated stable observation: roll={roll:F2}, rate={rate:F2}. End simulated run?",
                [Diag.Option("finish", "End simulation"), Diag.Option("continue", "Continue observing")], choice);
            // Trusted conventional supervisor, not model commands. Recheck the boundary
            // after human latency; only the existing controller interprets the disarm flag.
            if (ctx.Bb.GetOrDefault(choice, "") == "finish" && Stable())
            {
                vehicle.Bb.Set(QuadcopterAttitudeController.Memory.DisarmRequested, true);
                status = "end requested";
            }
            else status = "observation continues";
            yield return Ai.Steady();
        }
        var graph = new HfsmGraph { Root = StateId.Of("review") }; graph.Add(graph.Root, Supervisor);
        world.Add(new AiAgent(new HfsmInstance(graph)));
        int pendingTicks = 0, before = 0, during = 0;
        bool answered = false;
        for (int i = 0; i < 1500; i++)
        {
            world.Tick(QuadcopterAttitudeController.ControlPeriodSeconds);
            if (!answered && human.Pending.SingleOrDefault() is { } request)
            {
                if (pendingTicks++ == 0) before = plant.Commands.Count;
                if (pendingTicks == 12)
                {
                    during = plant.Commands.Count - before;
                    if (!human.Respond(request.Id, approve ? "finish" : "continue")) throw new InvalidOperationException("Invalid review response.");
                    answered = true;
                }
            }
            if (answered) Thread.Sleep(1); // allow async dialogue completion to reach the existing owner tick
            human.DrainChanges();
            if (status == "observation continues" || status == "end requested" &&
                vehicle.Bb.GetOrDefault(QuadcopterAttitudeController.Memory.LastControlMode, "") == QuadcopterAttitudeController.States.Disarmed.Value
                && plant.Commands.LastOrDefault() is { Collective: 0f, RollTorque: 0f }) break;
        }
        bool disarmed = plant.Commands.LastOrDefault() is { Collective: 0f, RollTorque: 0f };
        if (!answered || during <= 0 || (approve ? !disarmed || status != "end requested" : disarmed || status != "observation continues"))
            throw new InvalidOperationException("Simulated review did not converge.");
        return new(roll, rate, during, approve, disarmed, plant.Commands.Count, status);
    }
}
