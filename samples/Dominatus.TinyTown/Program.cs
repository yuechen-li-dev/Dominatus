using Dominatus.TinyTown;

var mode = args.SingleOrDefault();
if (mode is not (null or "--conventional" or "--npc" or "--cooperation")) throw new ArgumentException("Unknown demo mode.");
var result = mode is null ? TinyTownDemo.Run(100, Console.Out) : TinyTownDemo.RunScenario(100, new()
{ DisableModelDialogue = true, EnableReporter = mode != "--conventional", ConfirmReporter = mode == "--cooperation" }, Console.Out);

Console.WriteLine();
Console.WriteLine($"Ticks run: {result.TicksRun}");
Console.WriteLine("Final townies:");
foreach (var t in result.FinalTownies)
{
    Console.WriteLine($"- {t.Name} at {t.Location}: {t.CurrentAction} hunger={t.Hunger:0.00} energy={t.Energy:0.00} social={t.Social:0.00} fun={t.Fun:0.00} hygiene={t.Hygiene:0.00} bladder={t.Bladder:0.00}");
}

Console.WriteLine("Event highlights:");
foreach (var line in result.EventLog.Take(20)) Console.WriteLine($"- {line}");
Console.WriteLine("Dialogue lines:");
foreach (var line in result.DialogueLines) Console.WriteLine($"- {line}");
Console.WriteLine($"LLM call count: {result.LlmCallCount}");
Console.WriteLine("Note: normal utility actions do not call LLMs; optional dialogue and reporting are separate.");

if (result.Report is { } report)
{
    Console.WriteLine($"Observation: {report.Observation}; assistant: {report.Assistant}");
    Console.WriteLine($"Clerk received: {report.Notice}");
    Console.WriteLine($"Town actions while model pending={report.TownActionsWhileModelPending}, human pending={report.TownActionsWhileHumanPending}; published={report.Published}, declined={report.Rejected}, approved={report.Approved}, core denied={report.CoreDenied}; correlated={report.Correlated}");
    if (!report.Completed || !report.Correlated || report.Published != 1 || report.CoreDenied != 1
        || report.TownActionsWhileModelPending == 0 || (mode == "--cooperation" && (report.TownActionsWhileHumanPending == 0 || report.Rejected != 1 || report.Approved != 2)))
        throw new InvalidOperationException("Town reporter fixture failed.");
}
