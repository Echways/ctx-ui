using System.IO.Compression;
using CtxUi.Core;

namespace CtxUi.Server.Extensions;

public sealed class ExtensionInstaller(string extensionsDir, string dataDir)
{
    public ExtensionManifest Install(string archive)
    {
        if (!File.Exists(archive))
            throw new DomainException(string.Format(ServerText.ExtensionArchiveMissing, archive));

        ValidateRoot();
        ServiceRegistration.CreatePrivateDirectory(extensionsDir);
        var unpacked = Path.Combine(extensionsDir, $".install-{Guid.NewGuid():N}");
        try
        {
            Unpack(archive, unpacked);
            var status = ExtensionCatalog.Inspect(unpacked);
            if (status is not { State: ExtensionState.Ok, Manifest: { } manifest })
                throw new DomainException(status.Problem ?? status.State.ToString());

            Replace(Path.Combine(extensionsDir, manifest.Id), unpacked);
            return manifest;
        }
        finally
        {
            if (Directory.Exists(unpacked))
                Directory.Delete(unpacked, true);
        }
    }

    public void Remove(string id, bool purge)
    {
        var folder = Path.Combine(extensionsDir, id);
        if (!ExtensionRules.IsValidId(id) || !Directory.Exists(folder))
            throw new DomainException(string.Format(ServerText.ExtensionUnknown, id));

        ValidateRoot();
        VerifyInstallation(folder, id);
        var dataRoot = Path.Combine(dataDir, ExtensionCatalog.DataFolder);
        var data = Path.Combine(dataRoot, id);
        if (purge && (new DirectoryInfo(dataRoot).LinkTarget != null || new DirectoryInfo(data).LinkTarget != null))
            throw new DomainException(string.Format(ServerText.ExtensionUnsafeFolder, data));

        Directory.Delete(folder, true);
        if (purge && Directory.Exists(data))
            Directory.Delete(data, true);
    }

    private void ValidateRoot()
    {
        static bool ContainsPath(string parent, string child)
        {
            var relative = Path.GetRelativePath(parent, child);
            return !Path.IsPathRooted(relative) && relative != ".." &&
                   !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }

        if (ContainsPath(extensionsDir, dataDir) ||
            ContainsPath(Path.Combine(dataDir, ServiceRegistration.KeysDirectory), extensionsDir) ||
            ContainsPath(Path.Combine(dataDir, ExtensionCatalog.DataFolder), extensionsDir))
            throw new DomainException(string.Format(ServerText.ExtensionUnsafeFolder, extensionsDir));

        for (var directory = new DirectoryInfo(extensionsDir); directory != null; directory = directory.Parent)
            if (directory.LinkTarget != null)
                throw new DomainException(string.Format(ServerText.ExtensionUnsafeFolder, directory.FullName));
    }

    private static void VerifyInstallation(string folder, string id)
    {
        if (new DirectoryInfo(folder).LinkTarget != null ||
            new FileInfo(Path.Combine(folder, ExtensionManifest.FileName)).LinkTarget != null)
            throw new DomainException(string.Format(ServerText.ExtensionUnsafeFolder, folder));

        try
        {
            var manifest = ExtensionManifest.Read(folder);
            if (manifest.Id != id)
                throw new DomainException(string.Format(ServerText.ExtensionFolderMismatch, id, manifest.Id));
        }
        catch (Exception failure) when (failure is InvalidDataException or UnauthorizedAccessException)
        {
            throw new DomainException(string.Format(ServerText.ExtensionUnsafeFolder, folder));
        }
    }

    private static void Unpack(string archive, string unpacked)
    {
        ServiceRegistration.CreatePrivateDirectory(unpacked);
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            const int maxEntries = 10000;
            const long maxFile = 128L * 1024 * 1024;
            const long maxTotal = 512L * 1024 * 1024;
            if (zip.Entries.Count > maxEntries || zip.Entries.Any(entry => entry.Length > maxFile) ||
                zip.Entries.Sum(entry => entry.Length) > maxTotal)
                throw new InvalidDataException(ServerText.ExtensionArchiveLimit);

            var root = Path.GetFullPath(unpacked) + Path.DirectorySeparatorChar;
            var buffer = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                var path = Path.GetFullPath(entry.FullName, root);
                if (!path.StartsWith(root, StringComparison.Ordinal))
                    throw new InvalidDataException(ServerText.ExtensionArchivePath);

                if (entry.Name.Length == 0)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = entry.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                var remaining = entry.Length;
                int read;
                while ((read = input.Read(buffer)) != 0)
                {
                    remaining -= read;
                    if (remaining < 0)
                        throw new InvalidDataException(ServerText.ExtensionArchiveLimit);
                    output.Write(buffer, 0, read);
                }

                if (remaining != 0)
                    throw new InvalidDataException(ServerText.ExtensionArchiveLimit);
            }
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new DomainException(string.Format(ServerText.ExtensionArchiveBroken, archive, failure.Message));
        }
    }

    private void Replace(string target, string unpacked)
    {
        if (!Directory.Exists(target))
        {
            Directory.Move(unpacked, target);
            return;
        }

        VerifyInstallation(target, Path.GetFileName(target));
        var previous = Path.Combine(extensionsDir, $".old-{Guid.NewGuid():N}");
        Directory.Move(target, previous);
        try
        {
            Directory.Move(unpacked, target);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Directory.Move(previous, target);
            throw;
        }

        Directory.Delete(previous, true);
    }
}
