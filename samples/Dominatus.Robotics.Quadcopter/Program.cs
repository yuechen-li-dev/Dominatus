using Dominatus.Robotics.Quadcopter;

if (args is not (["--review"] or ["--decline"])) throw new ArgumentException("Use --review or --decline.");
var result = SupervisoryDemo.Run(args[0] == "--review");
Console.WriteLine($"Simulation-only roll observation: {result.Roll:F2} degrees, rate {result.Rate:F2}; {result.Status}");
Console.WriteLine($"Existing controller commands during pending human review={result.CommandsWhileWaiting}; total={result.Commands}; approved={result.Approved}; simulated motors disarmed={result.Disarmed}");
