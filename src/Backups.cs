namespace SilverLauncher;

public sealed record Backup(string Name, long Bytes, string Created);

/// <summary>Copies of the save, one folder for each.</summary>
public sealed class Backups(string save, string folder)
{
    private static readonly string[] SqliteFiles = ["-wal", "-shm"];
    private readonly Lock _gate = new();
    private readonly string _file = Path.GetFileName(save);

    /// <summary>Newest first.</summary>
    public List<Backup> List() => !Directory.Exists(folder) ? [] :
        [.. new DirectoryInfo(folder).GetDirectories()
            .Where(backup => backup.Extension != ".tmp" && File.Exists(Path.Combine(backup.FullName, _file)))
            .Select(backup => new Backup(backup.Name, backup.GetFiles().Sum(file => file.Length), $"{backup.CreationTime:s}"))
            .OrderByDescending(backup => backup.Created, StringComparer.Ordinal).ThenByDescending(backup => backup.Name, StringComparer.Ordinal)];

    /// <param name="copyLive">Lets the running server write the copy to the given path. Without it the server must be stopped.</param>
    public Backup Create(Action<string>? copyLive = null)
    {
        lock (_gate)
        {
            var name = $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
            for (var number = 2; Directory.Exists(Path.Combine(folder, name)); number++) name = $"{name[..19]}_{number}";
            var target = Path.Combine(folder, name);
            var work = Directory.CreateDirectory(target + ".tmp").FullName;
            try
            {
                if (copyLive is not null) copyLive(Path.Combine(work, _file));
                else CopyStopped(work);
                Directory.Move(work, target);
            }
            catch
            {
                Directory.Delete(work, recursive: true);
                throw;
            }
            return List().Single(backup => backup.Name == name);
        }
    }

    /// <summary>Puts a backup in place of the save, after a backup of the save itself. The server must be stopped.</summary>
    public void Restore(string name)
    {
        lock (_gate)
        {
            // Only a listed name is used, so a path can not get in here.
            var backup = List().FirstOrDefault(backup => backup.Name == name) ?? throw new RequestError(404, "There is no backup with this name.");
            var source = Path.Combine(folder, backup.Name, _file);
            if (File.Exists(save)) Create();

            var restored = save + ".restoring";
            var hasWal = File.Exists(source + "-wal");
            File.Copy(source, restored, overwrite: true);
            if (hasWal) File.Copy(source + "-wal", restored + "-wal", overwrite: true);
            foreach (var suffix in SqliteFiles) File.Delete(save + suffix); // of the old save, they would damage the restored one
            File.Move(restored, save, overwrite: true);
            if (hasWal) File.Move(restored + "-wal", save + "-wal");
        }
    }

    private void CopyStopped(string target)
    {
        if (!File.Exists(save)) throw new UserError("There is no save yet. Start the game once first.");
        FileStream open;
        try { open = new FileStream(save, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (IOException) { throw new UserError("The save is in use. Close the game server first."); }
        using (open)
        {
            File.Copy(save, Path.Combine(target, _file));
            foreach (var suffix in SqliteFiles)
                if (File.Exists(save + suffix)) File.Copy(save + suffix, Path.Combine(target, _file + suffix));
        }
    }
}
