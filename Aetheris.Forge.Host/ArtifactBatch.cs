namespace Aetheris.Forge.Host;

// Stage on the destination volume. If a later write fails, restore the last good
// export, including the absence of files that did not previously exist.
internal sealed class ArtifactBatch(string root) : IDisposable
{
    private readonly string staging = Directory.CreateDirectory(Path.Combine(root, $".forge-{Guid.NewGuid():N}")).FullName;
    private readonly List<string> names = [];
    private bool retainBackups;

    internal void Stage(string name, byte[] bytes)
    {
        if (name != Path.GetFileName(name) || name is "" or "." or "..")
            throw new InvalidOperationException("Expected a local artifact name.");
        File.WriteAllBytes(Path.Combine(staging, name), bytes);
        names.Add(name);
    }

    internal void Publish()
    {
        var installed = new Stack<(string Target, string? Backup)>();
        try
        {
            foreach (var name in names)
            {
                var staged = Path.Combine(staging, name);
                var target = Path.Combine(root, name);
                var backup = File.Exists(target) ? staged + ".previous" : null;
                if (backup is null) File.Move(staged, target);
                else File.Replace(staged, target, backup);
                installed.Push((target, backup));
            }
        }
        catch (Exception write) when (write is IOException or UnauthorizedAccessException)
        {
            var errors = new List<string>();
            foreach (var (target, backup) in installed)
            {
                try
                {
                    if (backup is null) File.Delete(target);
                    else File.Move(backup, target, overwrite: true);
                }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                {
                    errors.Add(restore.Message);
                }
            }
            if (errors.Count == 0) throw;
            retainBackups = true;
            throw new IOException($"{write.Message} Restoration failed. Check {staging}. {string.Join(" ", errors)}", write);
        }
    }

    public void Dispose()
    {
        if (retainBackups) return;
        // A cleanup failure must not report a successfully published batch as refused.
        try { Directory.Delete(staging, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not remove Forge staging folder {staging}. {e.Message}");
        }
    }
}
