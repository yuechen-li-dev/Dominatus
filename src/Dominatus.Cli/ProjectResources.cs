using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;
using Dominatus.Llm.Context;

namespace Dominatus.Cli;

internal static class ResourceFiles
{
    public static bool Exists(string path)
    {
        // GetAttributes observes dangling links as well; never follow a linked resource.
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new CliError("Linked resource rejected.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static void CheckAncestors(string path)
    {
        for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            Exists(parent);
    }

    public static string Read(string path, int limit = 8192)
    {
        CheckAncestors(path);
        if (!Exists(path)) throw new CliError("Resource not found.");
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw new CliError("Resource must be a regular file.");
            using var stream = Open(path);
            if (!stream.CanSeek || stream.Length > limit) throw new CliError("Resource must be a bounded seekable file.");
            var bytes = new byte[limit + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > limit) throw new CliError("Resource exceeds byte limit.");
            try { return new UTF8Encoding(false, true).GetString(bytes, 0, length).TrimStart('﻿'); }
            catch (DecoderFallbackException) { throw new CliError("Resource must be valid UTF-8."); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new CliError("Resource is unreadable."); }
    }

    // Linux preview: nonblocking open avoids hanging on FIFOs; NOFOLLOW protects the
    // final component even if swapped after inspection. Ancestor checks are still
    // advisory, not a kernel-level sandbox against concurrent topology changes.
    private static FileStream Open(string path)
    {
        if (!OperatingSystem.IsLinux()) return File.OpenRead(path);
        const int NoFollow = 0x20000, NonBlock = 0x800, CloseOnExec = 0x80000;
        int fd = OpenLinux(path, NoFollow | NonBlock | CloseOnExec);
        if (fd < 0) throw new CliError("Resource is unreadable or linked.");
        var handle = new SafeFileHandle((nint)fd, ownsHandle: true);
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenLinux([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
}

internal sealed record ResourceDocument(string Id, string Source, string Scope, string Description, string Content);

internal sealed class ProjectResources
{
    public IReadOnlyList<ResourceDocument> Instructions { get; }
    public IReadOnlyList<ResourceDocument> Skills { get; }
    public ProjectResources(Options o)
    {
        var instructions = new List<ResourceDocument>();
        if (o.Agents)
        {
            string current = o.Workspace;
            void Add(string scope)
            {
                var path = Path.Combine(current, "AGENTS.md");
                if (ResourceFiles.Exists(path))
                    instructions.Add(new("agents:" + Path.GetRelativePath(o.Workspace, path), Path.GetRelativePath(o.Workspace, path),
                        scope, "Project guidance", ResourceFiles.Read(path)));
            }
            Add(".");
            var parts = o.File?.Split('/', '\\') ?? [];
            if (parts.Length > 17) throw new CliError("Instruction scope exceeds directory-depth limit.");
            foreach (var part in parts.SkipLast(1))
            {
                current = Path.Combine(current, part);
                if (!ResourceFiles.Exists(current)) break;
                Add(Path.GetRelativePath(o.Workspace, current));
            }
        }
        Instructions = instructions;
        var skills = new List<ResourceDocument>();
        if (o.SkillRoot is { } root)
        {
            ResourceFiles.CheckAncestors(root);
            if (!ResourceFiles.Exists(root) || !Directory.Exists(root)) throw new CliError("Configured skill root is missing.");
            var directories = Directory.EnumerateDirectories(root).Take(65).Order(StringComparer.Ordinal).ToArray();
            if (directories.Length > 64) throw new CliError("Skill directory count exceeds limit.");
            foreach (var dir in new[] { root }.Concat(directories))
            {
                ResourceFiles.Exists(dir);
                var path = Path.Combine(dir, "SKILL.md");
                if (!ResourceFiles.Exists(path)) continue;
                var content = ResourceFiles.Read(path).Replace("\r\n", "\n", StringComparison.Ordinal);
                var lines = content.Split('\n');
                int end = Array.IndexOf(lines, "---", 1);
                if (lines[0] != "---" || end != 3 || !lines[1].StartsWith("name: ", StringComparison.Ordinal) ||
                    !lines[2].StartsWith("description: ", StringComparison.Ordinal)) throw new CliError("Malformed skill metadata.");
                string name = lines[1][6..].Trim(), description = lines[2][13..].Trim();
                if (!Regex.IsMatch(name, "^[a-z][a-z0-9-]{0,63}$") || description.Length is 0 or > 240 ||
                    skills.Any(s => s.Id == name)) throw new CliError("Invalid or duplicate skill identity.");
                string body = string.Join("\n", lines.Skip(end + 1));
                if (string.IsNullOrWhiteSpace(body)) throw new CliError("Skill body must be nonblank.");
                skills.Add(new(name, Path.GetRelativePath(root, path), "skill-root", description, body));
            }
        }
        Skills = skills.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();
    }

    public LlmContextPacket? Packet(string? selected)
    {
        var documents = Instructions.ToList();
        if (selected is not null)
        {
            var skill = Skills.SingleOrDefault(s => s.Id == selected) ?? throw new CliError("Unknown skill.");
            documents.Add(skill with { Id = "skill:" + skill.Id });
        }
        if (documents.Count == 0) return null;
        var store = new LlmContextStore("project-resources", "Untrusted contextual resources", DateTimeOffset.UnixEpoch);
        for (int i = 0; i < documents.Count; i++)
        {
            var d = documents[i];
            if (string.IsNullOrWhiteSpace(d.Content)) throw new CliError("Context resource must be nonblank.");
            store.Upsert(new LlmContextChunk { Id = d.Id, Kind = d.Id.StartsWith("agents:", StringComparison.Ordinal) ? "project" : "skill",
                Title = d.Id, Content = d.Content, Source = d.Source, Tags = [d.Scope], Priority = documents.Count - i,
                CreatedUtc = DateTimeOffset.UnixEpoch, UpdatedUtc = DateTimeOffset.UnixEpoch });
        }
        store.UpsertLoadout(new LlmContextLoadout { Id = "project", Title = "Project guidance; narrower scope later", MaxChars = 12000 });
        var packet = store.BuildPacket("project", DateTimeOffset.UnixEpoch);
        if (selected is not null && !packet.IncludedChunkIds.Contains("skill:" + selected)) throw new CliError("Selected skill exceeds resource packet budget.");
        return packet;
    }
}
