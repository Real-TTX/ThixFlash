using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixFlash.Core.Business;
using ThixFlash.Core.Models;

namespace ThixFlash.Controls;

/// <summary>
/// The card of a running job (UI rule: one code base for every page that starts one): what runs, the step, a progress bar, speed and time left,
/// "Abbrechen" – and afterwards the result with its checksum. It follows FlashService (also a job started elsewhere: the tray, another page).
/// Several on one window work: each shows only the jobs of its <see cref="Kinds"/>.
/// </summary>
public sealed class JobPanel : Border
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _step = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _numbers = new();
    private readonly ProgressBar _bar = new() { Maximum = 1, Height = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _cancel = PageLayout.Button("x", T("Abbrechen", "Cancel"));
    private readonly MatIcon _icon = new() { Icon = "rocket", Size = 22, VerticalAlignment = VerticalAlignment.Top };

    public JobPanel(params JobKind[] kinds)
    {
        Kinds = kinds.Length == 0 ? [JobKind.Write, JobKind.Backup, JobKind.Format] : kinds;
        this.Themed("MatCard");
        IsVisible = false;
        _bar.Themed("MatProgress");
        _numbers.Themed("MatText.Muted");
        _step.Themed("MatText.Muted");
        _icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        AutomationProperties.SetName(_bar, T("Fortschritt", "Progress"));
        _cancel.Click += (_, _) => FlashService.Cancel();
        var text = new StackPanel { Spacing = 6, Children = { _title, _step, _bar, _numbers } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 14 };
        grid.Children.Add(_icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        _cancel.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_cancel, 2);
        grid.Children.Add(_cancel);
        Child = grid;

        FlashService.Started += (_, job) => Ui.Post(() => Start(job));
        FlashService.ProgressChanged += (_, progress) => Ui.Post(() => Show(progress));
        FlashService.Finished += (_, outcome) => Ui.Post(() => Finish(outcome));
        if (FlashService.Current is { } running)
        {
            Start(running);
            if (FlashService.LastProgress is { } last)
            {
                Show(last);
            }
        }
    }

    /// <summary>The kinds of jobs this panel shows.</summary>
    public IReadOnlyList<JobKind> Kinds { get; }

    /// <summary>A job of this panel runs.</summary>
    public bool IsRunning { get; private set; }

    public string Title => _title.Text ?? "";

    public string Step => _step.Text ?? "";

    public double Value => _bar.Value;

    public Button CancelButton => _cancel;

    /// <summary>The last job of this panel ended (the page shows its result).</summary>
    public event EventHandler<JobOutcome>? Ended;

    private void Start(FlashJob job)
    {
        if (!Kinds.Contains(job.Kind))
        {
            return;
        }

        IsRunning = true;
        IsVisible = true;
        _icon.Icon = job.Kind switch
        {
            JobKind.Backup => "archive",
            JobKind.Format => "broom",
            _ => "rocket",
        };
        _title.Text = Texts.JobTitle(job);
        _step.Text = T("Bereite vor …", "Preparing …");
        _numbers.Text = "";
        _bar.IsIndeterminate = true;
        _bar.Value = 0;
        _cancel.IsVisible = true;
        _cancel.IsEnabled = true;
    }

    private void Show(JobProgress progress)
    {
        if (!IsRunning)
        {
            return;
        }

        _step.Text = $"{Texts.PhaseName(progress.Phase)}: {progress.Message}";
        _bar.IsIndeterminate = progress.Total <= 0;
        _bar.Value = progress.Fraction;
        var parts = new List<string>();
        if (progress.Total > 0)
        {
            parts.Add(progress.Fraction.ToString("P0", Culture));
            if (progress.Phase is not JobPhase.Splitting and not JobPhase.Applying)
            {
                parts.Add(F("{0} von {1}", "{0} of {1}", Ui.FormatSize(progress.Done), Ui.FormatSize(progress.Total)));
            }
        }

        if (Texts.Speed(progress.BytesPerSecond) is { Length: > 0 } speed && progress.Phase is not JobPhase.Splitting and not JobPhase.Applying)
        {
            parts.Add(speed);
        }

        if (progress.Remaining is { } left && left.TotalSeconds >= 1)
        {
            parts.Add(F("noch {0}", "{0} left", Ui.FormatDuration(left)));
        }

        _numbers.Text = string.Join(" · ", parts);
    }

    private void Finish(JobOutcome outcome)
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        IsVisible = false;
        Ended?.Invoke(this, outcome);
    }
}
