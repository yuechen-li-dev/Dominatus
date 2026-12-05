using System.Security.Cryptography;
using System.Text;
using Dominatus.Core.Runtime;

namespace Dominatus.Actuators.Standard;

public sealed partial class SandboxedFileActuationHandler
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, ReadTextFileRangeCommand cmd)
    {
        if (cmd.StartLine < 1 || cmd.MaxLines is <= 0) return FileFailure("invalid_arguments");
        try
        {
            var file = _resolver.Resolve(cmd.Root, cmd.Path);
            var bytes = ReadBounded(file.FullPath);
            var text = Decode(bytes).Text;
            var starts = new List<int>();
            if (text.Length > 0) starts.Add(0);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (text[i] is '\r' or '\n' && i + 1 < text.Length) starts.Add(i + 1);
            }
            int first = Math.Min(cmd.StartLine - 1, starts.Count);
            int end = first + Math.Min(starts.Count - first, cmd.MaxLines ?? int.MaxValue);
            int position = first == starts.Count ? text.Length : starts[first];
            int requestedEnd = end == starts.Count ? text.Length : starts[end];
            int length = Math.Min(requestedEnd - position, _maxReadResultChars);
            if (length > 0 && position + length < text.Length && char.IsHighSurrogate(text[position + length - 1])) length--;
            var slice = text.Substring(position, length);
            int lastLine = length == 0 ? 0 : first + 1;
            while (lastLine > 0 && lastLine < starts.Count && starts[lastLine] < position + length) lastLine++;
            return Ok(new FileReadRangeResult(file.RelativePath, slice, cmd.StartLine, lastLine,
                starts.Count, end < starts.Count || position + length < requestedEnd, Revision(bytes)));
        }
        catch (Exception ex) when (IsFileError(ex)) { return FileFailure(MapFileError(ex)); }
    }

    public ActuatorHost.HandlerResult Handle(ActuatorHost host, AiCtx ctx, ActuationId id, EditTextFileCommand cmd)
    {
        if (string.IsNullOrEmpty(cmd.Original) || cmd.Replacement is null
            || cmd.Original.Contains('\0') || cmd.Replacement.Contains('\0'))
            return FileFailure("invalid_arguments");
        try
        {
            var file = _resolver.Resolve(cmd.Root, cmd.Path);
            var original = ReadBounded(file.FullPath);
            if (cmd.ExpectedRevision is not null && cmd.ExpectedRevision != Revision(original))
                return FileFailure("conflict");
            var (text, encoding, bom) = Decode(original);
            int match = text.IndexOf(cmd.Original, StringComparison.Ordinal);
            if (match < 0) return FileFailure("missing_match");
            if (text.IndexOf(cmd.Original, match + 1, StringComparison.Ordinal) >= 0)
                return FileFailure("ambiguous_match");
            var before = text.AsSpan(0, match);
            var after = text.AsSpan(match + cmd.Original.Length);
            long byteCount = (long)bom + encoding.GetByteCount(before) + encoding.GetByteCount(cmd.Replacement) + encoding.GetByteCount(after);
            if (byteCount > _maxWriteBytes || byteCount > int.MaxValue) return FileFailure("write_limit");
            var updated = string.Concat(before, cmd.Replacement, after);
            var content = encoding.GetBytes(updated);
            var bytes = new byte[bom + content.Length];
            original.AsSpan(0, bom).CopyTo(bytes);
            content.CopyTo(bytes, bom);
            CommitFile(file, bytes, overwrite: true, expected: original);
            return Ok(new FileEditResult(file.RelativePath, bytes.LongLength, Revision(bytes)));
        }
        catch (Exception ex) when (IsFileError(ex)) { return FileFailure(MapFileError(ex)); }
    }

    private byte[] ReadBounded(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > _maxReadBytes) throw new FileLimitException();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static (string Text, Encoding Encoding, int Bom) Decode(byte[] bytes)
    {
        var span = bytes.AsSpan();
        Encoding encoding = StrictUtf8;
        int bom = 0;
        if (span.StartsWith(new byte[] { 0xff, 0xfe, 0, 0 }) || span.StartsWith(new byte[] { 0, 0, 0xfe, 0xff }))
            throw new DecoderFallbackException("UTF-32 is unsupported.");
        if (span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bom = 3;
        else if (span.StartsWith(new byte[] { 0xff, 0xfe })) { encoding = new UnicodeEncoding(false, false, true); bom = 2; }
        else if (span.StartsWith(new byte[] { 0xfe, 0xff })) { encoding = new UnicodeEncoding(true, false, true); bom = 2; }
        var text = encoding.GetString(bytes, bom, bytes.Length - bom);
        if (text.Contains('\0')) throw new DecoderFallbackException("NUL-containing content is unsupported.");
        return (text, encoding, bom);
    }

    // Same-directory atomic rename where the filesystem supports it. The last
    // byte comparison and rename are not a cross-process compare-and-swap.
    private void CommitFile(ResolvedSandboxPath file, byte[] bytes, bool overwrite, byte[]? expected)
    {
        _resolver.Resolve(file.RootName, file.RelativePath);
        if (File.Exists(file.FullPath) && (File.GetAttributes(file.FullPath) & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException("Read-only file.");
        var temp = Path.Combine(Path.GetDirectoryName(file.FullPath)!, $".dom-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
            }
            _resolver.Resolve(file.RootName, file.RelativePath);
            if (expected is not null)
            {
                if (!File.Exists(file.FullPath) || !ReadBounded(file.FullPath).AsSpan().SequenceEqual(expected))
                    throw new FileConflictException();
            }
            if (!OperatingSystem.IsWindows() && File.Exists(file.FullPath))
                File.SetUnixFileMode(temp, File.GetUnixFileMode(file.FullPath));
            File.Move(temp, file.FullPath, overwrite);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

    private static string Revision(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private sealed class FileLimitException : IOException;
    private sealed class FileConflictException : IOException;
    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or InvalidOperationException or NotSupportedException;
    private static string MapFileError(Exception ex) => ex switch
    {
        FileLimitException => "read_limit",
        FileConflictException => "conflict",
        FileNotFoundException or DirectoryNotFoundException => "missing_resource",
        UnauthorizedAccessException => "permission_denied",
        DecoderFallbackException or EncoderFallbackException => "unsupported_content",
        ArgumentException or InvalidOperationException or NotSupportedException => "invalid_path",
        _ => "file_io_failed"
    };
    private static ActuatorHost.HandlerResult FileFailure(string code)
        => ActuatorHost.HandlerResult.CompletedWithPayload(new FileOperationFailure(code), false, code);
}
