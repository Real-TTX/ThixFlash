using ThixFlash.Core.Infrastructure.Disks;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Business;

/// <summary>
/// The permission checks on drives. Every service of the business layer – and the elevated worker again, right before it starts – calls them,
/// whatever the UI shows, hides or disables:
///   - the system drive and every internal disk are never written (only sticks, cards and – when allowed – external disks);
///   - a write-protected medium is not written;
///   - the policies DisableWriting, DisableBackups and DisableExternalDisks;
///   - the drive of a job must still be the one that was checked (same device, same size).
/// </summary>
public static class AccessGuard
{
    /// <summary>Whether drives may be written at all (for the UI: it disables what would be refused anyway).</summary>
    public static bool CanWrite => !AccessPolicy.IsWritingDisabled;

    public static bool CanBackUp => !AccessPolicy.AreBackupsDisabled;

    /// <summary>Whether ThixFlash may write this drive (the reason when not).</summary>
    public static string? WhyNotWritable(TargetDrive drive)
    {
        if (AccessPolicy.IsWritingDisabled)
        {
            return T("Das Beschreiben von Laufwerken wurde von einem Administrator gesperrt (Richtlinie DisableWriting).",
                "Writing to drives has been blocked by an administrator (policy DisableWriting).");
        }

        if (drive.IsFile)
        {
            return null;
        }

        if (drive.IsSystem)
        {
            return F("„{0}“ enthält das laufende System – ThixFlash beschreibt es nie.", "“{0}” holds the running system – ThixFlash never writes to it.", drive.Name);
        }

        if (!IsPortable(drive))
        {
            return F("„{0}“ ist eine interne Festplatte – ThixFlash beschreibt nur USB-Sticks, Speicherkarten und externe Laufwerke.",
                "“{0}” is an internal disk – ThixFlash only writes to USB sticks, memory cards and external drives.", drive.Name);
        }

        if (drive.IsExternalDisk && AccessPolicy.AreExternalDisksDisabled)
        {
            return T("Externe Festplatten wurden von einem Administrator gesperrt (Richtlinie DisableExternalDisks).",
                "External disks have been blocked by an administrator (policy DisableExternalDisks).");
        }

        if (drive.IsReadOnly)
        {
            return F("„{0}“ ist schreibgeschützt (Schalter an der SD-Karte?).", "“{0}” is write-protected (the switch on the SD card?).", drive.Name);
        }

        return null;
    }

    public static void EnsureWritable(TargetDrive drive)
    {
        if (WhyNotWritable(drive) is { } reason)
        {
            throw new BusinessException(reason, "Drive");
        }
    }

    /// <summary>Whether ThixFlash may read this drive into an image file (the reason when not).</summary>
    public static string? WhyNotReadable(TargetDrive drive)
    {
        if (AccessPolicy.AreBackupsDisabled)
        {
            return T("Sicherungen von Laufwerken wurden von einem Administrator gesperrt (Richtlinie DisableBackups).",
                "Backups of drives have been blocked by an administrator (policy DisableBackups).");
        }

        if (drive.IsFile)
        {
            return null;
        }

        if (drive.IsSystem || !IsPortable(drive))
        {
            return F("„{0}“ ist eine interne Festplatte – ThixFlash sichert nur USB-Sticks, Speicherkarten und externe Laufwerke.",
                "“{0}” is an internal disk – ThixFlash only backs up USB sticks, memory cards and external drives.", drive.Name);
        }

        if (drive.IsExternalDisk && AccessPolicy.AreExternalDisksDisabled)
        {
            return T("Externe Festplatten wurden von einem Administrator gesperrt (Richtlinie DisableExternalDisks).",
                "External disks have been blocked by an administrator (policy DisableExternalDisks).");
        }

        return null;
    }

    public static void EnsureReadable(TargetDrive drive)
    {
        if (WhyNotReadable(drive) is { } reason)
        {
            throw new BusinessException(reason, "Drive");
        }
    }

    /// <summary>
    /// The last check before a job runs (in the app and again in the elevated worker): the drive must be there, be the same (size) and be
    /// allowed for what the job does.
    /// </summary>
    public static void EnsureJobAllowed(FlashJob job, IReadOnlyList<TargetDrive> drives)
    {
        if (!DiskTarget.IsDeviceId(job.DriveId))
        {
            if (AccessPolicy.IsWritingDisabled && job.Kind != JobKind.Backup)
            {
                throw new BusinessException(T("Das Beschreiben von Laufwerken wurde von einem Administrator gesperrt (Richtlinie DisableWriting).",
                    "Writing to drives has been blocked by an administrator (policy DisableWriting)."));
            }

            return; // an image file as the target (tests, "into a file")
        }

        var drive = drives.FirstOrDefault(candidate => string.Equals(candidate.Id, job.DriveId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new BusinessException(T("Das Laufwerk ist nicht mehr da – wurde es abgezogen?", "The drive is no longer there – was it unplugged?"), "Drive");
        if (job.DriveSize > 0 && drive.Size != job.DriveSize)
        {
            throw new BusinessException(T("Das Laufwerk hat sich geändert (ein anderes eingesteckt?). Bitte noch einmal auswählen.",
                "The drive has changed (a different one plugged in?). Please select it again."), "Drive");
        }

        if (job.Kind == JobKind.Backup)
        {
            EnsureReadable(drive);
        }
        else
        {
            EnsureWritable(drive);
        }
    }

    /// <summary>A stick, a card or a disk on an external bus – never an internal disk.</summary>
    public static bool IsPortable(TargetDrive drive) =>
        drive.IsFile || (!drive.IsSystem && (drive.IsRemovable || drive.IsExternalDisk || drive.Bus == DriveBus.SdCard));
}
