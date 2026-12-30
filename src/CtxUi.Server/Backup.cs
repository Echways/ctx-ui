using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CtxUi.Connect;
using CtxUi.Core;
using CtxUi.Core.Data;
using CtxUi.Server.Extensions;

namespace CtxUi.Server;

public static class Backup
{
    public static async Task WriteAsync(CtxUiDbContext db, string dataDir, string extensionsDir, string target,
        CancellationToken ct)
    {
        var extensionData = Path.Combine(dataDir, ExtensionCatalog.DataFolder);
        var sourceKeys = Path.Combine(dataDir, ServiceRegistration.KeysDirectory);
        foreach (var source in new[] { extensionsDir, extensionData, sourceKeys })
        {
            var relative = Path.GetRelativePath(source, target);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new DomainException(string.Format(ServerText.BackupNested, target, source));
            if (Directory.Exists(source))
                RejectLink(source);
        }

        for (var parent = new DirectoryInfo(target); parent != null; parent = parent.Parent)
            if (parent.LinkTarget != null)
                throw new DomainException(string.Format(ServerText.BackupLink, parent.FullName));

        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
            throw new DomainException(string.Format(ServerText.BackupTargetNotEmpty, target));

        ServiceRegistration.CreatePrivateDirectory(target);
        var database = Path.Combine(target, CoreServices.DatabaseFile);
        await db.Database.ExecuteSqlAsync($"VACUUM INTO {database}", ct);

        var keys = Path.Combine(target, ServiceRegistration.KeysDirectory);
        ServiceRegistration.CreatePrivateDirectory(keys);
        foreach (var key in Directory.EnumerateFiles(sourceKeys))
        {
            var name = Path.GetFileName(key);
            if (name is TokenKeys.SigningFile or TokenKeys.EncryptionFile ||
                name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                RejectLink(key);
                File.Copy(key, Path.Combine(keys, name));
            }
        }

        if (Directory.Exists(extensionsDir))
            CopyExtensions(extensionsDir, Path.Combine(target, ExtensionCatalog.DefaultFolder));
        if (Directory.Exists(extensionData))
            await CopyDataAsync(extensionData, Path.Combine(target, ExtensionCatalog.DataFolder), ct);
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new DomainException(string.Format(ServerText.BackupLink, path));
    }

    private static void CopyExtensions(string from, string to)
    {
        RejectLink(from);
        ServiceRegistration.CreatePrivateDirectory(to);
        foreach (var extension in Directory.EnumerateDirectories(from)
                     .Where(directory => !Path.GetFileName(directory).StartsWith('.')))
            CopyTree(extension, Path.Combine(to, Path.GetFileName(extension)));
    }

    private static void CopyTree(string from, string to)
    {
        RejectLink(from);
        ServiceRegistration.CreatePrivateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            RejectLink(file);
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
        foreach (var directory in Directory.EnumerateDirectories(from))
            CopyTree(directory, Path.Combine(to, Path.GetFileName(directory)));
    }

    private static async Task CopyDataAsync(string from, string to, CancellationToken ct)
    {
        RejectLink(from);
        ServiceRegistration.CreatePrivateDirectory(to);
        var files = Directory.GetFiles(from);
        foreach (var file in files)
            RejectLink(file);

        var handled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files.Where(IsDatabase))
        {
            await CopyDatabaseAsync(file, Path.Combine(to, Path.GetFileName(file)), ct);
            handled.Add(file + "-wal");
            handled.Add(file + "-shm");
            handled.Add(file + "-journal");
            handled.Add(file);
        }

        foreach (var file in files)
            if (!handled.Contains(file))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));

        foreach (var directory in Directory.EnumerateDirectories(from))
            await CopyDataAsync(directory, Path.Combine(to, Path.GetFileName(directory)), ct);
    }

    private static bool IsDatabase(string file)
    {
        ReadOnlySpan<byte> signature = "SQLite format 3\0"u8;
        Span<byte> header = stackalloc byte[signature.Length];
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length &&
               header.SequenceEqual(signature);
    }

    private static async Task CopyDatabaseAsync(string from, string to, CancellationToken ct)
    {
        await using var connection =
            new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = from, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(ct);
        await using var vacuum = connection.CreateCommand();
        vacuum.CommandText = "VACUUM INTO @copy";
        vacuum.Parameters.AddWithValue("@copy", to);
        await vacuum.ExecuteNonQueryAsync(ct);
    }
}
