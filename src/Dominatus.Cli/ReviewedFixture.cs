using System.Reflection;
using System.Text.Json;
using Dominatus.Actuators.Standard;
using Dominatus.Core.Runtime;
using Dominatus.Llm.OptFlow;

namespace Dominatus.Cli;

// Credential-free qualification only. Fixed text changes and a precompiled verifier
// that reads them as data. No compiler, interpreter, shell text or model-supplied argv.
internal static class ReviewedFixture
{
    public const string Source = "Fixture.txt", Note = "Fixture.note.txt";
    public const string Original = "initial fixture\n", Replacement = "reviewed fixture\n", NoteText = "fixed verification note\n";

    public static int Verify()
    {
        try
        {
            bool correct = File.ReadAllText(Source) == Replacement && File.ReadAllText(Note) == NoteText;
            Console.WriteLine(correct ? "Fixed text verification passed." : "Fixed text verification failed.");
            return correct ? 0 : 1;
        }
        catch (IOException) { return 1; }
    }

    public static RunProcessCommand RegisterVerifier(ActuatorHost host, string workspace)
    {
        var executable = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new CliError("fixture-coding requires the absolute trusted DOTNET_HOST_PATH, as in M2.");
        var operation = new RunProcessCommand("verify", [Assembly.GetExecutingAssembly().Location, "--fixture-verify"], "workspace");
        host.RegisterStandardProcessActuators(new()
        {
            Processes = [new("verify", executable)], WorkingDirectoryRoots = [new("workspace", workspace)],
            InheritEnvironment = false, DefaultTimeout = TimeSpan.FromSeconds(5), MaxTimeout = TimeSpan.FromSeconds(5),
            MaxStdoutBytes = 4096, MaxStderrBytes = 4096
        });
        return operation;
    }

    public static bool Allowed(IActuationCommand command, RunProcessCommand operation) => command switch
    {
        ReadTextFileRangeCommand { Root: "workspace", Path: Source } => true,
        EditTextFileCommand { Root: "workspace", Path: Source, Original: Original, Replacement: Replacement, ExpectedRevision: not null } => true,
        WriteTextFileCommand { Root: "workspace", Path: Note, Text: NoteText, Overwrite: false } => true,
        RunProcessCommand p => p.Process == operation.Process && p.Arguments.SequenceEqual(operation.Arguments) &&
            p.WorkingDirectoryRoot == operation.WorkingDirectoryRoot && p.WorkingDirectory == "" && p.Environment is null,
        _ => false
    };

    private static string? Revision(JsonElement item)
    {
        using var output = JsonDocument.Parse(item.GetProperty("output").GetString()!);
        return output.RootElement.GetProperty("result").GetProperty("revision").GetString();
    }

    public static (string Name, object Args)? Next(JsonElement[] results) => results.Length switch
    {
        0 => ("read", new { path = Source, max_lines = 8 }),
        1 => ("edit", new { path = Source, original = Original, replacement = Replacement, expected_revision = Revision(results[0]) }),
        2 => ("write", new { path = Note, text = NoteText, overwrite = false }),
        3 => ("shell", new { operation = "verify" }),
        _ => null
    };
}
