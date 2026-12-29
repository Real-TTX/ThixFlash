using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace ThixFlash.Core.Infrastructure.Disks;

/// <summary>
/// A drive as the engine uses it: take it from the system (unmount, lock), open it as one stream, give it back (the system reads the new
/// partitions; eject). A path that is no device is an image file standing in for a drive (tests, "into a file").
/// </summary>
internal abstract class DiskTarget : IDisposable
{
    public abstract string Id { get; }

    public abstract long Length { get; }

    public abstract int SectorSize { get; }

    /// <summary>Takes the drive from the system before it is written: every volume unmounted (and on Windows locked until <see cref="Release"/>).</summary>
    public virtual void TakeOver(Action<string> log)
    {
    }

    /// <summary>The whole drive as a stream (aligned: whole sectors only, except for files).</summary>
    public abstract Stream Open(bool write);

    /// <summary>Gives the drive back: the system reads its partitions again; <paramref name="eject"/>: it can be pulled out.</summary>
    public virtual void Release(bool eject, Action<string> log)
    {
    }

    public virtual void Dispose()
    {
    }

    /// <summary>A device of the system (\\.\PhysicalDriveN, /dev/diskN, /dev/sdX) – anything else is an image file.</summary>
    public static bool IsDeviceId(string id) =>
        id.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(id, @"^/dev/disk\d+$") || LinuxDisks.IsDevice(id);

    public static DiskTarget For(string id, long fileSize = 0)
    {
        if (OperatingSystem.IsWindows() && WindowsDisks.IsDevice(id))
        {
            return new WindowsDiskTarget(id);
        }

        if (OperatingSystem.IsMacOS() && MacDisks.IsDevice(id))
        {
            return new MacDiskTarget(id);
        }

        if (OperatingSystem.IsLinux() && LinuxDisks.IsDevice(id))
        {
            return new LinuxDiskTarget(id);
        }

        return new FileDiskTarget(id, fileSize);
    }
}

/// <summary>An image file as a drive: created at the given size when it is not there.</summary>
internal sealed class FileDiskTarget(string path, long size) : DiskTarget
{
    public override string Id => path;

    public override long Length => File.Exists(path) ? Math.Max(new FileInfo(path).Length, size) : size;

    public override int SectorSize => 512;

    public override Stream Open(bool write)
    {
        if (!write)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        }

        var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        if (stream.Length < size)
        {
            stream.SetLength(size);
        }

        return stream;
    }
}

/// <summary>\\.\PhysicalDriveN: its volumes locked and dismounted while it is written, opened without the cache of Windows.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsDiskTarget : DiskTarget
{
    private readonly string _id;
    private readonly int _number;
    private readonly List<SafeFileHandle> _lockedVolumes = [];
    private long _length = -1;
    private int _sectorSize = 512;

    public WindowsDiskTarget(string id)
    {
        _id = id;
        _number = WindowsDisks.NumberOf(id);
        Measure();
    }

    public override string Id => _id;

    public override long Length => _length;

    public override int SectorSize => _sectorSize;

    public override void TakeOver(Action<string> log)
    {
        foreach (var volume in WindowsDisks.VolumesOn(_number))
        {
            var handle = WindowsNative.CreateFileW(volume, WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite,
                IntPtr.Zero, WindowsNative.OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                log($"Volume {volume} could not be opened ({System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
                continue;
            }

            var locked = false;
            for (var attempt = 0; attempt < 20 && !locked; attempt++)
            {
                locked = WindowsNative.Control(handle, WindowsNative.FsctlLockVolume);
                if (!locked)
                {
                    Thread.Sleep(250);
                }
            }

            // a volume somebody keeps open is dismounted anyway: its handles become invalid, nothing writes into it any more
            WindowsNative.Control(handle, WindowsNative.FsctlDismountVolume);
            log(locked ? $"Volume {volume} locked and dismounted" : $"Volume {volume} dismounted without a lock (in use)");
            _lockedVolumes.Add(handle);
        }
    }

    public override Stream Open(bool write)
    {
        var access = write ? WindowsNative.GenericRead | WindowsNative.GenericWrite : WindowsNative.GenericRead;
        var handle = WindowsNative.CreateFileW(_id, access, WindowsNative.FileShareRead | WindowsNative.FileShareWrite, IntPtr.Zero, WindowsNative.OpenExisting,
            WindowsNative.FileFlagNoBuffering | WindowsNative.FileFlagWriteThrough, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            throw new IOException(error == 5
                ? T("Kein Zugriff auf das Laufwerk – ThixFlash braucht dafür Administratorrechte.", "No access to the drive – ThixFlash needs administrator rights for this.")
                : F("Das Laufwerk lässt sich nicht öffnen (Fehler {0}).", "The drive cannot be opened (error {0}).", error));
        }

        if (WindowsNative.Query(handle, WindowsNative.IoctlDiskGetLengthInfo, 8) is { Length: 8 } length)
        {
            _length = BitConverter.ToInt64(length, 0);
        }

        return new DeviceStream(handle, _length, _sectorSize, write);
    }

    public override void Release(bool eject, Action<string> log)
    {
        foreach (var handle in _lockedVolumes)
        {
            WindowsNative.Control(handle, WindowsNative.FsctlUnlockVolume);
            handle.Dispose();
        }

        _lockedVolumes.Clear();
        using var disk = WindowsNative.CreateFileW(_id, WindowsNative.GenericRead | WindowsNative.GenericWrite, WindowsNative.FileShareRead | WindowsNative.FileShareWrite,
            IntPtr.Zero, WindowsNative.OpenExisting, 0, IntPtr.Zero);
        if (!disk.IsInvalid)
        {
            // Windows reads the new partition table and mounts what it finds
            WindowsNative.Control(disk, WindowsNative.IoctlDiskUpdateProperties);
        }

        log("Partitions read again");
    }

    public override void Dispose()
    {
        foreach (var handle in _lockedVolumes)
        {
            handle.Dispose();
        }

        _lockedVolumes.Clear();
    }

    private void Measure()
    {
        using var handle = WindowsNative.OpenForQuery(_id);
        if (handle.IsInvalid)
        {
            throw new IOException(T("Das Laufwerk ist nicht mehr da.", "The drive is no longer there."));
        }

        if (WindowsNative.Query(handle, WindowsNative.IoctlDiskGetDriveGeometryEx, 256) is { Length: >= 32 } geometry)
        {
            var sector = BitConverter.ToInt32(geometry, 20);
            _sectorSize = sector is 512 or 4096 ? sector : 512;
            _length = BitConverter.ToInt64(geometry, 24);
        }
    }
}

/// <summary>/dev/diskN: unmounted through diskutil, written through the raw device /dev/rdiskN.</summary>
internal sealed class MacDiskTarget : DiskTarget
{
    private readonly string _id;
    private long _length;
    private readonly int _sectorSize;

    public MacDiskTarget(string id)
    {
        _id = id;
        var drive = MacDisks.List().FirstOrDefault(candidate => candidate.Id == id) ?? throw new IOException(T("Das Laufwerk ist nicht mehr da.", "The drive is no longer there."));
        _length = drive.Size;
        _sectorSize = drive.SectorSize;
    }

    public override string Id => _id;

    public override long Length => _length;

    public override int SectorSize => _sectorSize;

    public override void TakeOver(Action<string> log)
    {
        MacDisks.UnmountDisk(_id);
        log($"{_id} unmounted");
    }

    public override Stream Open(bool write)
    {
        var handle = File.OpenHandle(MacDisks.RawDeviceOf(_id), FileMode.Open, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
        return new DeviceStream(handle, _length, _sectorSize, write);
    }

    public override void Release(bool eject, Action<string> log)
    {
        try
        {
            if (eject)
            {
                MacDisks.Eject(_id);
                log($"{_id} ejected");
            }
            else
            {
                MacDisks.MountDisk(_id);
                log($"{_id} mounted again");
            }
        }
        catch (IOException exception)
        {
            log($"{_id}: {exception.Message}");
        }
    }
}
