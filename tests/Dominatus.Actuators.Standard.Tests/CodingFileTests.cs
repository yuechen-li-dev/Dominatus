using System.Text;
using Dominatus.Core.Runtime;

namespace Dominatus.Actuators.Standard.Tests;

public sealed class CodingFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dominatus-m2", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_root, "file.txt");
    public CodingFileTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);
    private SandboxedFileActuationHandler Handler(int maxChars = 100, long maxRead = 10000, long maxWrite = 10000) =>
        new(new SandboxedFileActuatorOptions { Roots = [new("workspace", _root)], MaxReadBytes = maxRead,
            MaxWriteBytes = maxWrite, MaxReadResultChars = maxChars });
    private static string Failure(ActuatorHost.HandlerResult result)
    {
        Assert.False(result.Ok);
        return Assert.IsType<FileOperationFailure>(result.Payload).Code;
    }
    private FileReadRangeResult Read(SandboxedFileActuationHandler handler, int start = 1, int? max = null) =>
        Assert.IsType<FileReadRangeResult>(handler.Handle(null!, default, default,
            new ReadTextFileRangeCommand("workspace", "file.txt", start, max)).Payload);
    private ActuatorHost.HandlerResult Edit(SandboxedFileActuationHandler handler, string original, string replacement, string? rev = null) =>
        handler.Handle(null!, default, default, new EditTextFileCommand("workspace", "file.txt", original, replacement, rev));

    [Fact]
    public void Bounded_read_ranges_keep_original_line_terminators_and_positions()
    {
        File.WriteAllText(FilePath, "one\r\ntwo\nthree\rfour");
        var r = Read(Handler(), 2, 2);
        Assert.Equal("two\nthree\r", r.Text);
        Assert.Equal(2, r.StartLine);
        Assert.Equal(3, r.EndLine);
        Assert.Equal(4, r.TotalLines);
        Assert.True(r.Truncated);
        Assert.Equal("four", Read(Handler(), 4).Text);
        Assert.False(Read(Handler(), 4).Truncated);
    }

    [Fact]
    public void Empty_file_and_character_cap_are_explicit()
    {
        File.WriteAllText(FilePath, "");
        var empty = Read(Handler());
        Assert.Equal("", empty.Text);
        Assert.Equal(0, empty.TotalLines);
        Assert.False(empty.Truncated);
        File.WriteAllText(FilePath, "abcdef\nnext");
        var capped = Read(Handler(maxChars: 3));
        Assert.Equal("abc", capped.Text);
        Assert.True(capped.Truncated);
        Assert.Equal(1, capped.EndLine);
    }

    [Fact]
    public void Missing_invalid_encoding_byte_limit_and_invalid_ranges_fail_structurally()
    {
        var h = Handler(maxRead: 10);
        Assert.Equal("missing_resource", Failure(h.Handle(null!, default, default, new ReadTextFileRangeCommand("workspace", "missing.txt"))));
        File.WriteAllBytes(FilePath, [0xff, 0x80]);
        Assert.Equal("unsupported_content", Failure(h.Handle(null!, default, default, new ReadTextFileRangeCommand("workspace", "file.txt"))));
        File.WriteAllText(FilePath, new string('x', 11));
        Assert.Equal("read_limit", Failure(h.Handle(null!, default, default, new ReadTextFileRangeCommand("workspace", "file.txt"))));
        Assert.Equal("invalid_arguments", Failure(h.Handle(null!, default, default, new ReadTextFileRangeCommand("workspace", "file.txt", 0))));
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8bom")]
    [InlineData("utf16")]
    [InlineData("utf16be")]
    public void Exact_multiline_replacement_preserves_encoding_unrelated_content_and_line_endings(string encodingName)
    {
        Encoding enc = encodingName switch
        {
            "utf8" => new UTF8Encoding(false),
            "utf8bom" => new UTF8Encoding(true),
            "utf16" => new UnicodeEncoding(false, true),
            _ => new UnicodeEncoding(true, true)
        };
        var text = "pré\r\nold\r\nnext\r\n尾\r\n";
        File.WriteAllText(FilePath, text, enc);
        var h = Handler();
        var read = Read(h);
        Assert.Equal(text, read.Text);
        var r = Edit(h, "old\r\nnext", "new\r\nline", read.Revision);
        Assert.True(r.Ok);
        var expected = "pré\r\nnew\r\nline\r\n尾\r\n";
        Assert.Equal(enc.GetPreamble().Concat(enc.GetBytes(expected)), File.ReadAllBytes(FilePath));
        Assert.NotEqual(read.Revision, Assert.IsType<FileEditResult>(r.Payload).Revision);
    }

    [Theory]
    [InlineData("", "invalid_arguments")]
    [InlineData("absent", "missing_match")]
    [InlineData("aa", "ambiguous_match")]
    public void Rejected_edits_leave_bytes_unchanged(string original, string code)
    {
        File.WriteAllText(FilePath, "aaa");
        var h = Handler();
        Assert.Equal(code, Failure(Edit(h, original, "X")));
        Assert.Equal("aaa", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Stale_revision_and_write_limit_preserve_original_file()
    {
        var h = Handler(maxWrite: 12);
        File.WriteAllText(FilePath, "original");
        var read = Read(h);
        File.WriteAllText(FilePath, "changed original");
        Assert.Equal("conflict", Failure(Edit(h, "original", "new", read.Revision)));
        Assert.Equal("changed original", File.ReadAllText(FilePath));
        Assert.Equal("write_limit", Failure(Edit(h, "original", new string('x', 20))));
        Assert.Equal("changed original", File.ReadAllText(FilePath));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("C:\\outside.txt")]
    public void Paths_outside_the_workspace_are_rejected(string path)
    {
        var h = Handler();
        Assert.Equal("invalid_path", Failure(h.Handle(null!, default, default,
            new WriteTextFileCommand("workspace", path, "no", true))));
        Assert.Equal("invalid_path", Failure(h.Handle(null!, default, default,
            new ReadTextFileRangeCommand("workspace", path))));
        Assert.Empty(Directory.GetFiles(_root));
    }

    [UnixLinkFact]
    public void Link_to_another_directory_and_file_are_rejected_where_supported()
    {
        var sibling = _root + "-outside";
        Directory.CreateDirectory(sibling);
        try
        {
            var outside = Path.Combine(sibling, "file.txt");
            File.WriteAllText(outside, "untouched");
            Directory.CreateSymbolicLink(Path.Combine(_root, "linked"), sibling);
            File.CreateSymbolicLink(Path.Combine(_root, "link.txt"), outside);
            var h = Handler();
            foreach (var path in new[] { "linked/file.txt", "link.txt" })
            {
                Assert.Equal("permission_denied", Failure(h.Handle(null!, default, default,
                    new ReadTextFileRangeCommand("workspace", path))));
                Assert.Equal("permission_denied", Failure(h.Handle(null!, default, default,
                    new WriteTextFileCommand("workspace", path, "new", true))));
                Assert.Equal("permission_denied", Failure(h.Handle(null!, default, default,
                    new EditTextFileCommand("workspace", path, "untouched", "new"))));
            }
            Assert.Equal("untouched", File.ReadAllText(outside));
        }
        finally { Directory.Delete(sibling, recursive: true); }
    }

    [Fact]
    public void Write_has_explicit_overwrite_and_size_bounds()
    {
        var h = Handler(maxWrite: 12);
        Assert.True(h.Handle(null!, default, default, new WriteTextFileCommand("workspace", "file.txt", "hé\r\n")).Ok);
        Assert.Equal("hé\r\n", File.ReadAllText(FilePath));
        Assert.Equal("already_exists", Failure(h.Handle(null!, default, default,
            new WriteTextFileCommand("workspace", "file.txt", "new"))));
        Assert.Equal("write_limit", Failure(h.Handle(null!, default, default,
            new WriteTextFileCommand("workspace", "file.txt", new string('x', 13), true))));
        Assert.Equal("hé\r\n", File.ReadAllText(FilePath));
        Assert.True(h.Handle(null!, default, default, new WriteTextFileCommand("workspace", "file.txt", "new", true)).Ok);
        Assert.Equal("new", File.ReadAllText(FilePath));
    }
}

public sealed class UnixLinkFactAttribute : FactAttribute
{
    public UnixLinkFactAttribute()
    {
        if (OperatingSystem.IsWindows()) Skip = "Windows link creation requires a local privilege/developer-mode qualification.";
    }
}
