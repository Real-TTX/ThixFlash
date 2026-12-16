using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The history of this computer: every job that ran (written, backed up, formatted) with its result. The backups in it can be restored. It
/// stays on this computer (paths of this device) and keeps the last <see cref="MaxEntries"/> jobs.
/// </summary>
public static class HistoryService
{
    public const int MaxEntries = 500;

    public static IReadOnlyList<HistoryEntry> List() => FlashStore.Load<HistoryEntry>().OrderByDescending(entry => entry.UpdateDate).ToList();

    public static HistoryEntry? Get(Guid id) => FlashStore.Find<HistoryEntry>(id);

    /// <summary>The backups whose files are still there, newest first.</summary>
    public static IReadOnlyList<HistoryEntry> Backups() => List().Where(entry => entry.Kind == JobKind.Backup && entry.Success).ToList();

    internal static HistoryEntry Add(FlashJob job, JobResult result)
    {
        var now = AppClock.Stamp();
        var entry = new HistoryEntry
        {
            CreateDate = now,
            UpdateDate = now,
            Kind = job.Kind,
            Mode = job.Mode,
            DriveName = job.DriveName,
            DriveSize = job.DriveSize,
            ImagePath = job.ImagePath,
            ProfileName = job.ProfileName,
            Success = result.Success,
            Cancelled = result.Cancelled,
            Message = result.Message,
            Sha256 = result.Sha256,
            Bytes = result.Bytes,
            Seconds = result.Duration.TotalSeconds,
            BackupFormat = job.BackupFormat,
            FileSystem = job.FileSystem,
        };
        FlashStore.Save(entry, SyncState.LocalOnly);
        foreach (var old in List().Skip(MaxEntries))
        {
            FlashStore.Delete(EntityKind.History, old.Id, now, keepTombstone: false);
        }

        DataEvents.Raise(EntityKind.History, entry.Id);
        return entry;
    }

    /// <summary>Removes an entry; <paramref name="deleteFile"/> also deletes the file of a backup.</summary>
    public static void Delete(Guid id, bool deleteFile = false)
    {
        var entry = Get(id) ?? throw new BusinessException(T("Diesen Eintrag gibt es nicht mehr.", "This entry no longer exists."));
        if (deleteFile && entry.Kind == JobKind.Backup && File.Exists(entry.ImagePath))
        {
            try
            {
                File.Delete(entry.ImagePath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new BusinessException(F("Die Datei ließ sich nicht löschen: {0}", "The file could not be deleted: {0}", exception.Message));
            }
        }

        FlashStore.Delete(EntityKind.History, id, AppClock.Stamp(), keepTombstone: false);
        DataEvents.Raise(EntityKind.History, id);
    }

    /// <summary>Adds a backup made elsewhere (an image file) to the list of backups, so it can be restored from there.</summary>
    public static HistoryEntry AddExistingBackup(string path)
    {
        if (!File.Exists(path))
        {
            throw new BusinessException(T("Die Datei gibt es nicht.", "The file does not exist."), "File");
        }

        var info = ImageService.Inspect(path);
        var now = AppClock.Stamp();
        var entry = new HistoryEntry
        {
            CreateDate = now,
            UpdateDate = now,
            Kind = JobKind.Backup,
            DriveName = info.Title,
            DriveSize = info.ContentSize ?? info.FileSize,
            ImagePath = Path.GetFullPath(path),
            Success = true,
            Message = T("Von Hand hinzugefügt.", "Added by hand."),
            Bytes = info.ContentSize ?? info.FileSize,
            BackupFormat = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? BackupFormat.ImgGz
                : path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? BackupFormat.Zip : BackupFormat.Img,
        };
        FlashStore.Save(entry, SyncState.LocalOnly);
        DataEvents.Raise(EntityKind.History, entry.Id);
        return entry;
    }

    /// <summary>The German name of a job ("Geschrieben", "Gesichert", "Formatiert").</summary>
    public static string KindName(JobKind kind) => kind switch
    {
        JobKind.Backup => T("Sicherung", "Backup"),
        JobKind.Format => T("Formatiert", "Formatted"),
        _ => T("Geschrieben", "Written"),
    };
}
