using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using DiscUtils;
using DiscUtils.Fat;
using DiscUtils.Partitions;
using DiscUtils.Streams;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Infrastructure.Disks;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// Does a job on a drive: writes an image byte for byte (and reads it back), builds a bootable stick from the files of an ISO (FAT32 with
/// DiscUtils – no mounting, the same on Windows and macOS; an install.wim over 4 GB split), Windows To Go, a backup into an image file,
/// formatting. Runs in the elevated worker (or in the app when it has the rights). The business layer checked the job before; the engine
/// checks again what only it can see (the real size of the drive).
/// </summary>
internal static partial class FlashEngine
{
    private const int CopyBuffer = 4 * 1024 * 1024;
    private const long MiB = 1024 * 1024;

    /// <summary>FAT32 takes files up to 4 GiB − 1 byte.</summary>
    public const long FatMaxFileSize = 4L * 1024 * 1024 * 1024 - 1;

    public static Task<JobResult> RunAsync(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken) =>
        Task.Run(() => Run(job, progress, log, cancellationToken), CancellationToken.None);

    public static JobResult Run(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        log($"Job {job.Id}: {job.Kind} {job.Mode} on {job.DriveId}");
        try
        {
            var result = job.Kind switch
            {
                JobKind.Backup => Backup(job, progress, log, cancellationToken),
                JobKind.Format => Format(job, progress, log, cancellationToken),
                _ => job.Mode switch
                {
                    WriteMode.Files when IsArchive(job.ImagePath) => WriteArchive(job, progress, log, cancellationToken),
                    WriteMode.Files => WriteFiles(job, progress, log, cancellationToken),
                    WriteMode.WindowsToGo => WindowsToGo.Run(job, progress, log, cancellationToken),
                    _ => WriteRaw(job, progress, log, cancellationToken),
                },
            };
            log($"Job {job.Id}: {(result.Success ? "done" : "failed")} after {watch.Elapsed.TotalSeconds:0} s");
            return result with { Duration = watch.Elapsed };
        }
        catch (OperationCanceledException)
        {
            log($"Job {job.Id}: cancelled");
            return new JobResult { Cancelled = true, Message = "Abgebrochen.", Duration = watch.Elapsed };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidFileSystemException
                                              or NotSupportedException or ArgumentException or InvalidOperationException or CryptographicException)
        {
            log($"Job {job.Id}: {exception.GetType().Name}: {exception.Message}");
            return new JobResult { Message = Explain(exception), Duration = watch.Elapsed };
        }
    }

    // ---- Raw (DD) -----------------------------------------------------------------------------------------------------

    private static JobResult WriteRaw(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, "Bereite vor …"));
        using var target = DiskTarget.For(job.DriveId, job.DriveSize);
        using var source = ImageSource.Open(job.ImagePath);
        if (source.ContentLength is { } known && known > target.Length)
        {
            return JobResult.Failed($"Das Image ({Bytes(known)}) ist größer als das Laufwerk ({Bytes(target.Length)}).");
        }

        progress.Report(new JobProgress(JobPhase.Unmounting, 0, 0, 0, "Laufwerk wird ausgehängt …"));
        target.TakeOver(log);
        long written;
        string hash;
        using (var device = target.Open(write: true))
        {
            var sector = target.SectorSize;
            ClearEnd(device, target.Length, sector);
            var meter = new ProgressMeter(progress, JobPhase.Writing, source.ContentLength ?? source.FileLength, "Image wird geschrieben …");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = GC.AllocateUninitializedArray<byte>(CopyBuffer);
            written = 0;
            device.Position = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var filled = Fill(source.Content, buffer);
                if (filled == 0)
                {
                    break;
                }

                if (written + filled > target.Length)
                {
                    return JobResult.Failed($"Das Image ist größer als das Laufwerk ({Bytes(target.Length)}).");
                }

                sha.AppendData(buffer, 0, filled);
                var padded = Align(filled, sector);
                Array.Clear(buffer, filled, padded - filled);
                device.Write(buffer, 0, padded);
                written += filled;
                meter.Report(source.ContentLength is null ? source.FileRead : written);
            }

            meter.Report(source.ContentLength is null ? source.FileLength : written, force: true);
            progress.Report(new JobProgress(JobPhase.Finishing, 0, 0, 0, "Daten werden auf das Laufwerk geschrieben …"));
            device.Flush();
            hash = Convert.ToHexStringLower(sha.GetHashAndReset());
        }

        log($"Written {written} bytes, SHA-256 {hash}");
        if (job.ExpectedSha256.Length > 0 && job.ExpectedSha256 != hash)
        {
            target.Release(eject: false, log);
            return JobResult.Failed("Das Image ist beschädigt: seine Prüfsumme stimmt nicht mit der des Katalogs überein. Bitte neu herunterladen.");
        }

        if (job.Verify)
        {
            using var device = target.Open(write: false);
            var read = HashOf(device, written, target.SectorSize, new ProgressMeter(progress, JobPhase.Verifying, written, "Geschriebenes wird geprüft …"), cancellationToken);
            if (read != hash)
            {
                target.Release(eject: false, log);
                return JobResult.Failed("Die Prüfung ist fehlgeschlagen: was auf dem Laufwerk steht, ist nicht das Image. Das Laufwerk ist vermutlich defekt oder eine Fälschung (kleiner als angegeben).");
            }
        }

        var extra = "";
        if (job.RaspberryPi is not null || job.Files.Count > 0)
        {
            extra = CustomizeRawImage(job, target, progress, log, cancellationToken);
        }

        progress.Report(new JobProgress(JobPhase.Finishing, 0, 0, 0, "Laufwerk wird freigegeben …"));
        target.Release(job.Eject, log);
        return new JobResult
        {
            Success = true,
            Bytes = written,
            Sha256 = hash,
            Message = (job.Verify ? "Geschrieben und geprüft." : "Geschrieben.") + (extra.Length > 0 ? " " + extra : ""),
        };
    }

    /// <summary>After a raw image: the own files and the Raspberry Pi setup into its first FAT partition.</summary>
    private static string CustomizeRawImage(FlashJob job, DiskTarget target, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgress(JobPhase.Customizing, 0, 0, 0, "Einrichtung und eigene Dateien werden geschrieben …"));
        using var device = target.Open(write: true);
        using var cache = new BlockCacheStream(device, target.Length, isBlank: false);
        var boot = PartitionReader.Read(cache, target.SectorSize).FirstOrDefault(partition => partition.IsFatLike && PartitionReader.HasFatAt(cache, partition.Start))
                   ?? throw new InvalidDataException("Das Image hat keine FAT-Partition – eigene Dateien und die Einrichtung haben keinen Platz.");
        var messages = new List<string>();
        using (var fat = new FatFileSystem(new SubStream(cache, boot.Start, boot.Length), Ownership.None))
        {
            if (job.Files.Count > 0)
            {
                Customizer.CopyFiles(fat, job.Files, null, cancellationToken);
                messages.Add($"{job.Files.Count} eigene Datei(en) kopiert.");
            }

            if (job.RaspberryPi is { } setup)
            {
                messages.Add(Customizer.ApplyRaspberryPi(cache, boot, fat, setup, log) + ".");
            }
        }

        cache.Flush();
        return string.Join(' ', messages);
    }

    // ---- Files (bootable stick from an ISO) ---------------------------------------------------------------------------

    private static JobResult WriteFiles(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, "ISO wird gelesen …"));
        using var target = DiskTarget.For(job.DriveId, job.DriveSize);
        using var isoFile = new FileStream(job.ImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var iso = ImageInspector.OpenIso(isoFile);
        var files = ImageInspector.FilesOf(iso);
        var tooLarge = files.Where(file => file.Length > FatMaxFileSize).ToList();
        var temp = Path.Combine(job.TempDirectory.Length > 0 ? job.TempDirectory : Path.GetTempPath(), "thixflash-" + job.Id.ToString("N"));
        var parts = new List<string>();
        try
        {
            foreach (var (path, length) in tooLarge)
            {
                if (!string.Equals(ImageInspector.CleanPath(path), "sources/install.wim", StringComparison.OrdinalIgnoreCase))
                {
                    return JobResult.Failed($"„{ImageInspector.CleanPath(path)}“ ist größer als 4 GB – FAT32 kann diese Datei nicht aufnehmen. Schreibe das Image im DD-Modus.");
                }

                parts = SplitWim(iso, path, length, temp, progress, cancellationToken);
            }

            var copyFiles = files.Where(file => file.Length <= FatMaxFileSize).ToList();
            var unattend = job.Windows.IsEmpty ? null : WindowsUnattend.Build(job.Windows);
            var total = copyFiles.Sum(file => file.Length) + parts.Sum(part => new FileInfo(part).Length) + Customizer.SizeOf(job.Files);
            if (total + 64 * MiB > target.Length)
            {
                return JobResult.Failed($"Das Laufwerk ist zu klein: es braucht {Bytes(total + 64 * MiB)}, hat aber {Bytes(target.Length)}.");
            }

            progress.Report(new JobProgress(JobPhase.Unmounting, 0, 0, 0, "Laufwerk wird ausgehängt …"));
            target.TakeOver(log);
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var device = target.Open(write: true))
            using (var cache = new BlockCacheStream(device, target.Length, isBlank: true))
            {
                progress.Report(new JobProgress(JobPhase.Partitioning, 0, 0, 0, "Partition und FAT32 werden angelegt …"));
                ClearStartAndEnd(cache, target.Length);
                using var fat = CreateFatVolume(cache, target.Length, target.SectorSize, job.Scheme, VolumeLabel(job.VolumeLabel, iso.VolumeLabel), log);
                var meter = new ProgressMeter(progress, JobPhase.Copying, total, "Dateien werden kopiert …");
                long done = 0;
                foreach (var folder in iso.GetDirectories("", "*.*", SearchOption.AllDirectories).Select(FatPath).OrderBy(folder => folder.Length))
                {
                    fat.CreateDirectory(folder);
                }

                foreach (var (path, length) in copyFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    meter.Message = $"Kopiere {ImageInspector.CleanPath(path)} …";
                    using var input = iso.OpenFile(path, FileMode.Open, FileAccess.Read);
                    var fatPath = FatPath(path);
                    hashes[fatPath] = CopyInto(fat, fatPath, input, bytes => meter.Report(done + bytes), cancellationToken);
                    done += length;
                }

                foreach (var part in parts)
                {
                    var name = @"sources\" + Path.GetFileName(part);
                    meter.Message = $"Kopiere sources/{Path.GetFileName(part)} …";
                    using var input = File.OpenRead(part);
                    var partLength = input.Length;
                    hashes[name] = CopyInto(fat, name, input, bytes => meter.Report(done + bytes), cancellationToken);
                    done += partLength;
                }

                if (unattend is not null)
                {
                    Customizer.WriteText(fat, "autounattend.xml", unattend);
                    log("autounattend.xml written");
                }

                if (job.Files.Count > 0)
                {
                    var before = done;
                    done += Customizer.CopyFiles(fat, job.Files, bytes => meter.Report(before + bytes), cancellationToken);
                }

                meter.Report(total, force: true);
                progress.Report(new JobProgress(JobPhase.Finishing, 0, 0, 0, "Daten werden auf das Laufwerk geschrieben …"));
            }

            if (job.Verify)
            {
                var failed = VerifyFiles(target, hashes, progress, cancellationToken);
                if (failed is not null)
                {
                    target.Release(eject: false, log);
                    return JobResult.Failed($"Die Prüfung ist fehlgeschlagen: „{failed.Replace('\\', '/')}“ ist auf dem Laufwerk nicht so wie im Image. Das Laufwerk ist vermutlich defekt.");
                }
            }

            progress.Report(new JobProgress(JobPhase.Finishing, 0, 0, 0, "Laufwerk wird freigegeben …"));
            target.Release(job.Eject && !job.BiosBoot, log);
            var biosNote = job.BiosBoot && job.Scheme == PartitionScheme.Mbr ? BiosBoot.Install(job, iso, temp, log) : "";
            var splitNote = parts.Count > 0 ? $" Die install.wim wurde in {parts.Count} Teile geteilt." : "";
            var unattendNote = unattend is not null ? " Die Windows-Optionen liegen als autounattend.xml bei." : "";
            return new JobResult
            {
                Success = true,
                Bytes = total,
                Message = $"{files.Count} Dateien kopiert{(job.Verify ? " und geprüft" : "")}.{splitNote}{unattendNote}{biosNote}",
            };
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // ---- Archive (Unraid: the files of a zip onto FAT32 "UNRAID") ------------------------------------------------------

    /// <summary>A zip file (not an ISO): in Files mode the files of an archive (Unraid).</summary>
    private static bool IsArchive(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
        return ImageSource.Sniff(file) == ImageCompression.Zip;
    }

    private static JobResult WriteArchive(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, "Archiv wird gelesen …"));
        using var target = DiskTarget.For(job.DriveId, job.DriveSize);
        using var zipFile = new FileStream(job.ImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var zip = new ZipArchive(zipFile, ZipArchiveMode.Read);
        if (!UnraidSetup.IsUnraid(zip))
        {
            return JobResult.Failed("Dieses ZIP-Archiv ist kein Unraid-Release – im ISO-Modus schreibt ThixFlash nur ISOs und Unraid.");
        }

        var zipHasEfi = UnraidSetup.HasEfiFolder(zip);
        var files = new List<(ZipArchiveEntry Entry, string Path)>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var path = UnraidSetup.Clean(entry.FullName).TrimEnd('/');
            if (path.Length == 0)
            {
                continue;
            }

            if (!UnraidSetup.IsSafe(path))
            {
                return JobResult.Failed($"Das Archiv enthält einen Pfad außerhalb des Sticks („{entry.FullName}“) – ThixFlash schreibt es nicht.");
            }

            path = UnraidSetup.TargetPath(path, zipHasEfi);
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                folders.Add(path);
                continue;
            }

            if (entry.Length > FatMaxFileSize)
            {
                return JobResult.Failed($"„{path}“ ist größer als 4 GB – FAT32 kann diese Datei nicht aufnehmen.");
            }

            files.Add((entry, path));
            for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
            {
                folders.Add(path[..slash]);
            }
        }

        var total = files.Sum(file => file.Entry.Length) + Customizer.SizeOf(job.Files);
        if (total + 64 * MiB > target.Length)
        {
            return JobResult.Failed($"Das Laufwerk ist zu klein: es braucht {Bytes(total + 64 * MiB)}, hat aber {Bytes(target.Length)}.");
        }

        progress.Report(new JobProgress(JobPhase.Unmounting, 0, 0, 0, "Laufwerk wird ausgehängt …"));
        target.TakeOver(log);
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var checksumFiles = new List<(string Path, string Text)>();
        var patched = new List<string>();
        using (var device = target.Open(write: true))
        using (var cache = new BlockCacheStream(device, target.Length, isBlank: true))
        {
            progress.Report(new JobProgress(JobPhase.Partitioning, 0, 0, 0, "Partition und FAT32 „UNRAID“ werden angelegt …"));
            ClearStartAndEnd(cache, target.Length);

            // MBR, as Unraid's USB Creator makes it (make_bootable puts the BIOS boot code into it), FAT32 named UNRAID
            using var fat = CreateFatVolume(cache, target.Length, target.SectorSize, PartitionScheme.Mbr, UnraidSetup.VolumeLabel, log);
            foreach (var folder in folders.OrderBy(folder => folder.Length))
            {
                fat.CreateDirectory(folder.Replace('/', '\\'));
            }

            var meter = new ProgressMeter(progress, JobPhase.Copying, total, "Dateien werden kopiert …");
            long done = 0;
            foreach (var (entry, path) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                meter.Message = $"Kopiere {path} …";
                var fatPath = path.Replace('/', '\\');
                if (path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) || path.StartsWith("config/", StringComparison.OrdinalIgnoreCase))
                {
                    // small text files: the checksums of the release are kept, the configuration gets the setup
                    string text;
                    using (var reader = new StreamReader(entry.Open(), new System.Text.UTF8Encoding(false)))
                    {
                        text = reader.ReadToEnd();
                    }

                    if (path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumFiles.Add((path, text));
                    }

                    if (UnraidSetup.Patch(path, text, job.Unraid) is { } changed)
                    {
                        patched.Add(path);
                        using var content = new MemoryStream(new System.Text.UTF8Encoding(false).GetBytes(changed));
                        hashes[fatPath] = CopyInto(fat, fatPath, content, _ => { }, cancellationToken);
                        done += entry.Length;
                        continue;
                    }
                }

                using (var input = entry.Open())
                {
                    hashes[fatPath] = CopyInto(fat, fatPath, input, bytes => meter.Report(done + bytes), cancellationToken);
                }

                done += entry.Length;
            }

            if (job.Files.Count > 0)
            {
                var before = done;
                done += Customizer.CopyFiles(fat, job.Files, bytes => meter.Report(before + bytes), cancellationToken);
            }

            meter.Report(total, force: true);
            progress.Report(new JobProgress(JobPhase.Finishing, 0, 0, 0, "Daten werden auf das Laufwerk geschrieben …"));
        }

        log($"{files.Count} files of the archive written{(patched.Count > 0 ? ", set up: " + string.Join(", ", patched) : "")}");
        var broken = UnraidSetup.FirstBroken(checksumFiles.Select(file => (file.Path.Replace('/', '\\'), file.Text)), hashes);
        if (broken is not null)
        {
            target.Release(eject: false, log);
            return JobResult.Failed($"Das Archiv ist beschädigt: „{broken.Replace('\\', '/')}“ stimmt nicht mit seiner Prüfsumme überein. Bitte neu herunterladen.");
        }

        if (job.Verify)
        {
            var failed = VerifyFiles(target, hashes, progress, cancellationToken);
            if (failed is not null)
            {
                target.Release(eject: false, log);
                return JobResult.Failed($"Die Prüfung ist fehlgeschlagen: „{failed.Replace('\\', '/')}“ ist auf dem Laufwerk nicht so wie im Archiv. Das Laufwerk ist vermutlich defekt.");
            }
        }

        progress.Report(new JobProgress(JobPhase.Finishing, 0, 0, 0, "Laufwerk wird freigegeben …"));
        target.Release(job.Eject, log);
        var setupNote = patched.Count > 0 ? " Servername und Netzwerk sind eingetragen." : "";
        return new JobResult
        {
            Success = true,
            Bytes = total,
            Message = $"{files.Count} Dateien kopiert{(job.Verify ? " und geprüft" : "")}.{setupNote} Der Stick startet per UEFI; "
                      + "für einen PC, der nur mit BIOS startet, make_bootable auf dem Stick als Administrator ausführen.",
        };
    }

    /// <summary>A new partition table (GPT or MBR, one partition from 1 MiB on) with a FAT32 volume in it.</summary>
    internal static FatFileSystem CreateFatVolume(Stream disk, long length, int sectorSize, PartitionScheme scheme, string label, Action<string> log)
    {
        var geometry = Geometry.FromCapacity(length, sectorSize);
        var virtualDisk = new DiscUtils.Raw.Disk(disk, Ownership.None, geometry);
        int index;
        if (scheme == PartitionScheme.Gpt)
        {
            // One "Basic data" partition from 1 MiB to the last whole MiB before the backup table. Not CreateAligned: on a disk of 16 GB or more
            // DiscUtils adds a Microsoft Reserved partition of 128 MB in front (as Windows does for its system disk) – a stick does not want it.
            var gpt = GuidPartitionTable.Initialize(virtualDisk);
            var alignment = MiB / sectorSize;
            var lastUsable = length / sectorSize - 34;
            var last = (lastUsable + 1) / alignment * alignment - 1;
            index = gpt.Create(alignment, last, PartitionReader.BasicDataType, 0, "THIXFLASH");
        }
        else
        {
            // 0x0C (FAT32 with LBA), active, from 1 MiB on – CreateAligned would choose 0x0B (FAT32 with CHS) on small disks, which some
            // firmwares do not boot from; an MBR reaches at most 2 TiB
            var mbr = BiosPartitionTable.Initialize(virtualDisk);
            var alignment = MiB / sectorSize;
            var last = Math.Min(length / sectorSize - 1, uint.MaxValue);
            index = mbr.CreatePrimaryBySector(alignment, last, 0x0C, true);
        }

        log($"Partition table {scheme} with a FAT partition (index {index})");
        return FatFileSystem.FormatPartition(virtualDisk, index, label);
    }

    /// <summary>A path of the ISO as DiscUtils names it on the FAT volume ("EFI\BOOT\BOOTX64.EFI", without ";1" and a trailing dot).</summary>
    private static string FatPath(string isoPath) => ImageInspector.CleanPath(isoPath).Replace('/', '\\');

    /// <summary>A FAT volume name: at most 11 characters, upper case, no characters FAT does not take.</summary>
    internal static string VolumeLabel(string wanted, string? fallback)
    {
        var text = (wanted.Trim().Length > 0 ? wanted : fallback ?? "").ToUpperInvariant();
        var clean = new string(text.Where(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' or ' ').ToArray()).Trim();
        return clean.Length == 0 ? "THIXFLASH" : clean.Length > 11 ? clean[..11].TrimEnd() : clean;
    }

    private static List<string> SplitWim(DiscFileSystem iso, string path, long length, string temp, IProgress<JobProgress> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(temp);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(temp))!).AvailableFreeSpace;
        if (free < length * 2 + 512 * MiB)
        {
            throw new IOException($"Zum Teilen der install.wim braucht ThixFlash {Bytes(length * 2)} freien Platz auf dem Computer (frei: {Bytes(free)}).");
        }

        var wim = Path.Combine(temp, "install.wim");
        var meter = new ProgressMeter(progress, JobPhase.Splitting, length, "install.wim wird aus dem ISO kopiert …");
        using (var input = iso.OpenFile(path, FileMode.Open, FileAccess.Read))
        using (var output = new FileStream(wim, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            Copy(input, output, bytes => meter.Report(bytes), cancellationToken);
        }

        var split = new ProgressMeter(progress, JobPhase.Splitting, 1000, "install.wim wird geteilt (größer als 4 GB) …");
        var parts = WimSplitter.Split(wim, Path.Combine(temp, "parts"), fraction => split.Report((long)(fraction * 1000)), cancellationToken);
        File.Delete(wim);
        return parts;
    }

    private static string CopyInto(FatFileSystem fat, string path, Stream input, Action<long> copied, CancellationToken cancellationToken)
    {
        using var output = fat.OpenFile(path, FileMode.Create, FileAccess.ReadWrite);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Copy(input, output, copied, cancellationToken, sha);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    /// <summary>Reads every copied file back from the drive and compares its SHA-256; returns the first that differs (null: all the same).</summary>
    private static string? VerifyFiles(DiskTarget target, Dictionary<string, string> hashes, IProgress<JobProgress> progress, CancellationToken cancellationToken)
    {
        using var device = target.Open(write: false);
        using var cache = new BlockCacheStream(device, target.Length, isBlank: false);
        var partition = PartitionReader.Read(cache, target.SectorSize).First(candidate => candidate.IsFatLike);
        using var fat = new FatFileSystem(new SubStream(cache, partition.Start, partition.Length), Ownership.None);
        var total = hashes.Keys.Sum(path => fat.FileExists(path) ? fat.GetFileLength(path) : 0);
        var meter = new ProgressMeter(progress, JobPhase.Verifying, total, "Kopierte Dateien werden geprüft …");
        long done = 0;
        foreach (var (path, expected) in hashes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!fat.FileExists(path))
            {
                return path;
            }

            using var input = fat.OpenFile(path, FileMode.Open, FileAccess.Read);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var start = done;
            Copy(input, Stream.Null, bytes => meter.Report(start + bytes), cancellationToken, sha);
            done += input.Length;
            if (Convert.ToHexStringLower(sha.GetHashAndReset()) != expected)
            {
                return path;
            }
        }

        meter.Report(total, force: true);
        return null;
    }

    // ---- Backup -------------------------------------------------------------------------------------------------------

    private static JobResult Backup(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, "Bereite vor …"));
        using var target = DiskTarget.For(job.DriveId, job.DriveSize);
        var output = job.ImagePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        long length;
        string hash;
        try
        {
            using var device = target.Open(write: false);
            length = target.Length;
            if (job.BackupUsedOnly)
            {
                using var cache = new BlockCacheStream(device, target.Length, isBlank: false, maxBlocks: 8);
                var end = PartitionReader.EndOfLastPartition(cache, target.SectorSize);
                if (end > 0)
                {
                    length = Math.Min(target.Length, Align(end, (int)MiB));
                }
            }

            log($"Backup of {length} of {target.Length} bytes into {Path.GetFileName(output)} ({job.BackupFormat})");
            using var file = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            using (var sink = OpenBackupSink(file, job.BackupFormat, Path.GetFileName(output), out var zip))
            {
                var meter = new ProgressMeter(progress, JobPhase.Reading, length, "Laufwerk wird gelesen …");
                hash = HashOf(device, length, target.SectorSize, meter, cancellationToken, sink);
                sink.Flush();
                zip?.Dispose();
            }
        }
        catch
        {
            TryDeleteFile(output);
            throw;
        }

        if (job.OwnerUserId >= 0 && !OperatingSystem.IsWindows())
        {
            UnixOwner.Give(output, job.OwnerUserId, job.OwnerGroupId);
        }

        log($"Backup done, SHA-256 {hash}");
        return new JobResult { Success = true, Bytes = length, Sha256 = hash, Message = $"Gesichert: {Bytes(length)} in {Path.GetFileName(output)}." };
    }

    private static Stream OpenBackupSink(FileStream file, BackupFormat format, string fileName, out ZipArchive? zip)
    {
        zip = null;
        switch (format)
        {
            case BackupFormat.ImgGz:
                return new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
            case BackupFormat.Zip:
                zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
                var inner = Path.GetFileNameWithoutExtension(fileName);
                var entry = zip.CreateEntry(inner.EndsWith(".img", StringComparison.OrdinalIgnoreCase) ? inner : inner + ".img", CompressionLevel.Fastest);
                return entry.Open();
            default:
                return new NonClosingStream(file);
        }
    }

    // ---- Format -------------------------------------------------------------------------------------------------------

    private static JobResult Format(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        using var target = DiskTarget.For(job.DriveId, job.DriveSize);
        var label = VolumeLabel(job.VolumeLabel, "USB");
        progress.Report(new JobProgress(JobPhase.Unmounting, 0, 0, 0, "Laufwerk wird ausgehängt …"));
        if (job.FileSystem == FormatFileSystem.Fat32 || target is FileDiskTarget)
        {
            target.TakeOver(log);
            progress.Report(new JobProgress(JobPhase.Formatting, 0, 0, 0, "FAT32 wird angelegt …"));
            using (var device = target.Open(write: true))
            using (var cache = new BlockCacheStream(device, target.Length, isBlank: true))
            {
                ClearStartAndEnd(cache, target.Length);
                using var fat = CreateFatVolume(cache, target.Length, target.SectorSize, job.Scheme, label, log);
            }

            target.Release(job.Eject, log);
            return new JobResult { Success = true, Message = $"Formatiert: FAT32 „{label}“." };
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new JobProgress(JobPhase.Formatting, 0, 0, 0, $"{FileSystemName(job.FileSystem)} wird angelegt …"));
        SystemFormatter.Format(target, job.FileSystem, job.Scheme, label, log);
        if (job.Eject)
        {
            target.Release(true, log);
        }

        return new JobResult { Success = true, Message = $"Formatiert: {FileSystemName(job.FileSystem)} „{label}“." };
    }

    internal static string FileSystemName(FormatFileSystem fileSystem) => fileSystem switch
    {
        FormatFileSystem.ExFat => "exFAT",
        FormatFileSystem.Ntfs => "NTFS",
        _ => "FAT32",
    };

    // ---- Plumbing -----------------------------------------------------------------------------------------------------

    /// <summary>Reads <paramref name="length"/> bytes from the start of a drive (whole sectors), hashes them and hands them on.</summary>
    private static string HashOf(Stream device, long length, int sectorSize, ProgressMeter meter, CancellationToken cancellationToken, Stream? sink = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = GC.AllocateUninitializedArray<byte>(CopyBuffer);
        device.Position = 0;
        long done = 0;
        while (done < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wanted = (int)Math.Min(CopyBuffer, length - done);
            var padded = Align(wanted, sectorSize);
            var read = Fill(device, buffer.AsSpan(0, padded));
            if (read < wanted)
            {
                throw new IOException("Das Laufwerk lässt sich nicht bis zum Ende lesen.");
            }

            sha.AppendData(buffer, 0, wanted);
            sink?.Write(buffer, 0, wanted);
            done += wanted;
            meter.Report(done);
        }

        meter.Report(done, force: true);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static void Copy(Stream input, Stream output, Action<long> copied, CancellationToken cancellationToken, IncrementalHash? sha = null)
    {
        var buffer = GC.AllocateUninitializedArray<byte>(1 << 20);
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
            sha?.AppendData(buffer, 0, read);
            total += read;
            copied(total);
        }
    }

    /// <summary>Fills the buffer as far as the stream goes (a packed stream gives a little at a time).</summary>
    private static int Fill(Stream stream, Span<byte> buffer)
    {
        var filled = 0;
        while (filled < buffer.Length)
        {
            var read = stream.Read(buffer[filled..]);
            if (read <= 0)
            {
                break;
            }

            filled += read;
        }

        return filled;
    }

    private static int Fill(Stream stream, byte[] buffer) => Fill(stream, buffer.AsSpan());

    /// <summary>Zeros the last MiB (an old backup GPT would make some systems see the old partitions).</summary>
    private static void ClearEnd(Stream device, long length, int sectorSize)
    {
        var start = Math.Max(0, (length - MiB) / sectorSize * sectorSize);
        device.Position = start;
        device.Write(new byte[length - start], 0, (int)(length - start));
        device.Position = 0;
    }

    /// <summary>Zeros the first and the last MiB of a disk being built anew (old tables and boot sectors).</summary>
    private static void ClearStartAndEnd(Stream cache, long length)
    {
        var zeros = new byte[MiB];
        cache.Position = 0;
        cache.Write(zeros, 0, (int)Math.Min(MiB, length));
        if (length > 2 * MiB)
        {
            cache.Position = length - MiB;
            cache.Write(zeros, 0, (int)MiB);
        }

        cache.Position = 0;
    }

    internal static int Align(int value, int unit) => (value + unit - 1) / unit * unit;

    internal static long Align(long value, int unit) => (value + unit - 1) / unit * unit;

    internal static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : value.ToString(value >= 100 ? "0" : "0.0", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " " + units[unit];
    }

    /// <summary>A failure in German, with what the person can do.</summary>
    private static string Explain(Exception exception) => exception switch
    {
        UnauthorizedAccessException => "Kein Zugriff auf das Laufwerk – ThixFlash braucht dafür Administratorrechte.",
        IOException io when io.HResult == unchecked((int)0x80070013) => "Das Laufwerk ist schreibgeschützt (Schalter an der SD-Karte?).",
        IOException io when io.HResult == unchecked((int)0x80070015) || io.HResult == unchecked((int)0x8007001F) => "Das Laufwerk ist nicht mehr da (abgezogen?).",
        InvalidDataException data => $"Das Image ist beschädigt oder unvollständig ({data.Message}).",
        InvalidFileSystemException fs => $"Das Dateisystem ließ sich nicht lesen ({fs.Message}).",
        _ => exception.Message,
    };

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Temporary folder {folder} could not be removed: {exception.Message}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Unfinished backup {path} could not be removed: {exception.Message}");
        }
    }
}

/// <summary>A stream whose Dispose leaves the inner one open (the plain .img backup writes straight into its file).</summary>
internal sealed class NonClosingStream(Stream inner) : Stream
{
    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override void Flush() => inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
}

/// <summary>macOS: a backup made by the elevated worker (root) belongs to the person who asked for it.</summary>
internal static class UnixOwner
{
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int chown(string path, int owner, int group);

    public static void Give(string path, int user, int group)
    {
        if (chown(path, user, group) != 0)
        {
            Log.Warning($"chown of {Path.GetFileName(path)} failed ({System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})");
        }
    }
}
