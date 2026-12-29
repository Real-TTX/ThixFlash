using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ThixFlash.Core.Business;
using ThixFlash.Core.Infrastructure;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// One line on the pipe between the app and the elevated worker (JSON). The job carries the cultures of the app (<see cref="UiCulture"/>, <see cref="Culture"/>): the worker
/// is another process that did not read the setting Language, and its progress and result texts are shown by the app.
/// </summary>
internal sealed record WorkerMessage(string Type, FlashJob? Job = null, JobProgress? Progress = null, JobResult? Result = null, string? Message = null,
    string? UiCulture = null, string? Culture = null)
{
    public const string Hello = "hello";
    public const string StartJob = "job";
    public const string Cancel = "cancel";
    public const string ProgressReport = "progress";
    public const string LogLine = "log";
    public const string Done = "result";

    public static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>An IProgress that reports on the calling thread, in order (the worker sends each report at once).</summary>
internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

/// <summary>
/// The elevated worker: "ThixFlash --flash-worker &lt;pipe&gt;" started by the app with administrator rights (UAC on Windows, the password
/// dialog of macOS). It connects to the pipe of the app, takes one job, checks it again (AccessGuard: the drive must be the same and allowed),
/// runs it and reports progress, log lines and the result. When the app goes away (the pipe closes), the job is cancelled.
/// </summary>
internal static class WorkerHost
{
    public const string Argument = "--flash-worker";

    public static int Run(string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(30_000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        var gate = new object();
        void Send(WorkerMessage message)
        {
            lock (gate)
            {
                try
                {
                    writer.WriteLine(JsonSerializer.Serialize(message, WorkerMessage.Json));
                }
                catch (IOException)
                {
                    // the app went away: the job is cancelled by the reader below
                }
            }
        }

        Send(new WorkerMessage(WorkerMessage.Hello));
        var first = reader.ReadLine();
        var start = first is null ? null : JsonSerializer.Deserialize<WorkerMessage>(first, WorkerMessage.Json);
        if (start?.Job is not { } job)
        {
            return 2;
        }

        SpeakLike(start);

        using var cancel = new CancellationTokenSource();
        var listener = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (JsonSerializer.Deserialize<WorkerMessage>(line, WorkerMessage.Json)?.Type == WorkerMessage.Cancel)
                    {
                        cancel.Cancel();
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or ObjectDisposedException)
            {
            }

            cancel.Cancel(); // the app is gone: stop
        })
        {
            IsBackground = true,
            Name = "ThixFlash worker pipe",
        };
        listener.Start();

        JobResult result;
        try
        {
            AccessGuard.EnsureJobAllowed(job, DriveService.ListAll());
            result = FlashEngine.Run(job, new InlineProgress<JobProgress>(progress => Send(new WorkerMessage(WorkerMessage.ProgressReport, Progress: progress))),
                line => Send(new WorkerMessage(WorkerMessage.LogLine, Message: line)), cancel.Token);
        }
        catch (BusinessException exception)
        {
            result = JobResult.Failed(exception.Message);
        }

        Send(new WorkerMessage(WorkerMessage.Done, Result: result));
        return result.Success ? 0 : 1;
    }

    /// <summary>The worker speaks the language the app chose (its texts reach the person through the app), not the one of the system.</summary>
    private static void SpeakLike(WorkerMessage start)
    {
        try
        {
            if (start.UiCulture is { Length: > 0 } ui)
            {
                CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(ui);
            }

            if (start.Culture is { Length: > 0 } formats)
            {
                CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(formats);
            }
        }
        catch (CultureNotFoundException)
        {
            // an unknown culture: the system's
        }
    }
}

/// <summary>
/// Runs a job with the rights it needs: in this process when it has them (an image file as the target, an app started as administrator /
/// root), else in the elevated worker – Windows: the program again with "runas" (UAC), macOS: through osascript "with administrator privileges"
/// (the password dialog of the system). The two talk over a pipe of this session (Windows: only this user; macOS: a socket in /tmp with a name
/// nobody can guess).
/// </summary>
internal static class Elevation
{
    /// <summary>The time the person has to confirm UAC or type the password.</summary>
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(3);

    /// <summary>Tests: run every job in this process.</summary>
    internal static bool InProcessForTests { get; set; }

    public static bool IsElevated
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }

            return geteuid() == 0;
        }
    }

    public static async Task<JobResult> RunAsync(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        var isFile = !Infrastructure.Disks.DiskTarget.IsDeviceId(job.DriveId);
        if (InProcessForTests || isFile || IsElevated)
        {
            AccessGuard.EnsureJobAllowed(job, DriveService.ListAll());
            return await FlashEngine.RunAsync(job, progress, log, cancellationToken);
        }

        return await RunInWorkerAsync(job, progress, log, cancellationToken);
    }

    private static async Task<JobResult> RunInWorkerAsync(FlashJob job, IProgress<JobProgress> progress, Action<string> log, CancellationToken cancellationToken)
    {
        var pipeName = OperatingSystem.IsWindows() ? $"thixflash-{Guid.NewGuid():N}" : Path.Combine("/tmp", $"thixflash-{Guid.NewGuid():N}");
        var options = PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.CurrentUserOnly : PipeOptions.None);
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options);
        progress.Report(new JobProgress(JobPhase.Preparing, 0, 0, 0, !OperatingSystem.IsWindows()
            ? T("Bitte das Passwort eingeben …", "Please enter your password …")
            : T("Bitte die Rückfrage von Windows bestätigen …", "Please confirm the Windows prompt …")));
        Process? worker;
        try
        {
            worker = StartWorker(pipeName);
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return new JobResult { Cancelled = true, Message = CanceledWithoutRights };
        }

        using var waitForConnection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitForConnection.CancelAfter(ConfirmTimeout);
        var connect = server.WaitForConnectionAsync(waitForConnection.Token);
        var exited = worker is null ? Task.Delay(Timeout.Infinite, waitForConnection.Token) : worker.WaitForExitAsync(waitForConnection.Token);
        if (await Task.WhenAny(connect, exited) != connect || !connect.IsCompletedSuccessfully)
        {
            waitForConnection.Cancel();
            return new JobResult
            {
                Cancelled = true,
                Message = cancellationToken.IsCancellationRequested ? T("Abgebrochen.", "Canceled.") : CanceledWithoutRights,
            };
        }

        using var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        await using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        var hello = await reader.ReadLineAsync(cancellationToken);
        if (hello is null)
        {
            return JobResult.Failed(T("Der Hilfsprozess mit Administratorrechten hat sich nicht gemeldet.", "The elevated helper did not respond."));
        }

        var uiCulture = (CultureInfo.DefaultThreadCurrentUICulture ?? CultureInfo.CurrentUICulture).Name;
        var culture = (CultureInfo.DefaultThreadCurrentCulture ?? CultureInfo.CurrentCulture).Name;
        await writer.WriteLineAsync(JsonSerializer.Serialize(new WorkerMessage(WorkerMessage.StartJob, job, UiCulture: uiCulture, Culture: culture), WorkerMessage.Json));
        await using var onCancel = cancellationToken.Register(() =>
        {
            try
            {
                writer.WriteLine(JsonSerializer.Serialize(new WorkerMessage(WorkerMessage.Cancel), WorkerMessage.Json));
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
            }
        });

        while (await reader.ReadLineAsync(CancellationToken.None) is { } line)
        {
            var message = JsonSerializer.Deserialize<WorkerMessage>(line, WorkerMessage.Json);
            switch (message?.Type)
            {
                case WorkerMessage.ProgressReport when message.Progress is { } report:
                    progress.Report(report);
                    break;
                case WorkerMessage.LogLine when message.Message is { } text:
                    log(text);
                    break;
                case WorkerMessage.Done when message.Result is { } result:
                    return result;
            }
        }

        return JobResult.Failed(T("Der Hilfsprozess mit Administratorrechten wurde beendet, bevor der Auftrag fertig war.", "The elevated helper ended before the job was done."));
    }

    /// <summary>The person did not give the administrator rights (UAC declined, password dialog closed or timed out).</summary>
    private static string CanceledWithoutRights =>
        T("Abgebrochen: ohne Administratorrechte kann ThixFlash das Laufwerk nicht beschreiben.", "Canceled: without administrator rights ThixFlash cannot write to the drive.");

    private static Process? StartWorker(string pipeName)
    {
        var program = Environment.ProcessPath ?? throw new InvalidOperationException("The program path is unknown.");
        if (OperatingSystem.IsWindows())
        {
            // .exe of a development run with "dotnet ThixFlash.dll" is dotnet.exe: then the dll is the first argument
            var startInfo = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            startInfo.Arguments = Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? $"\"{Path.Combine(AppContext.BaseDirectory, "ThixFlash.dll")}\" {WorkerHost.Argument} {pipeName}"
                : $"{WorkerHost.Argument} {pipeName}";
            return Process.Start(startInfo);
        }

        if (OperatingSystem.IsLinux())
        {
            return Infrastructure.Disks.LinuxDisks.StartAsRoot(WorkerHost.Argument, pipeName);
        }

        var command = $"{ShellQuote(program)} {WorkerHost.Argument} {ShellQuote(pipeName)} >/dev/null 2>&1";
        var prompt = T("ThixFlash möchte ein Laufwerk beschreiben oder lesen.", "ThixFlash wants to write to or read a drive.");
        var script = $"do shell script \"{AppleScriptEscape(command)}\" with prompt \"{AppleScriptEscape(prompt)}\" with administrator privileges";
        var macStart = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        macStart.ArgumentList.Add("-e");
        macStart.ArgumentList.Add(script);
        return Process.Start(macStart);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string AppleScriptEscape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    [DllImport("libc")]
    private static extern uint geteuid();
}
