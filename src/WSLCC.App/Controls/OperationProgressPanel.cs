using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WSLCC.App.Services;
using WSLCC.Core.Cli;
using WSLCC_App;

namespace WSLCC.App.Controls;

internal sealed class OperationProgressPanel
{
    private const int MaxLogEntries = 300;

    private readonly TextBlock _phase;
    private readonly ProgressBar _bar;
    private readonly StackPanel _logPanel;
    private readonly ScrollViewer _scroll;
    private BatchedProgress<string>? _sink;

    public StackPanel Root { get; }

    public OperationProgressPanel(string initialPhase)
    {
        _phase = new TextBlock
        {
            Text = initialPhase,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        };
        _bar = new ProgressBar
        {
            IsIndeterminate = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _logPanel = new StackPanel { Spacing = 2 };
        _scroll = new ScrollViewer
        {
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _logPanel,
        };
        Root = new StackPanel { Spacing = 12 };
        Root.Children.Add(_phase);
        Root.Children.Add(_bar);
        Root.Children.Add(_scroll);
    }

    /// <summary>
    /// Runs an operation behind a dialog that shows its lines and its result. The user may leave it running
    /// in the background, or cancel it: then <paramref name="cancel"/> is called.
    /// </summary>
    public static async Task RunInDialogAsync(
        XamlRoot xamlRoot, string title, Func<IProgress<string>, Task<string>> run, Action cancel)
    {
        var panel = new OperationProgressPanel(L.Get("ComposePage.ProgressRunning"));
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel.Root,
            PrimaryButtonText = L.Get("ComposePage.RunInBackground"),
            SecondaryButtonText = L.Get("ComposePage.CancelButton"),
            DefaultButton = ContentDialogButton.None,
            XamlRoot = xamlRoot,
        };

        var operation = panel.ShowResultAsync(run, dialog);
        var result = await dialog.ShowQueuedAsync();
        if (result == ContentDialogResult.Primary && !operation.IsCompleted)
        {
            var info = new ContentDialog
            {
                Title = title,
                Content = L.Get("ComposePage.BackgroundHint"),
                CloseButtonText = L.Get("ComposePage.DoneButton"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot,
            };
            await info.ShowQueuedAsync();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            cancel();
        }
    }

    private async Task ShowResultAsync(Func<IProgress<string>, Task<string>> run, ContentDialog dialog)
    {
        try
        {
            Complete(await run(CreateSink()));
        }
        catch (OperationCanceledException)
        {
            Cancelled(L.Get("ComposePage.Cancelled"));
        }
        catch (Exception ex)
        {
            Fail(L.GetFormat("ComposePage.OperationFailed", ex.Message));
        }
        dialog.PrimaryButtonText = L.Get("ComposePage.DoneButton");
        dialog.SecondaryButtonText = string.Empty;
    }

    /// <summary>A burst of lines costs one call on the UI thread, one layout and one scroll.</summary>
    public IProgress<string> CreateSink() => _sink ??= BatchedProgress<string>.ForCurrentContext(ReportLines);

    public void Report(string? line) => ReportLines([line ?? string.Empty]);

    private void ReportLines(IReadOnlyList<string> lines)
    {
        string? last = null;
        // Lines that would leave the panel at once are not added.
        for (var index = Math.Max(lines.Count - MaxLogEntries, 0); index < lines.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(lines[index])) continue;
            last = lines[index].TrimEnd();
            AppendLog(last, emphasize: true);
        }
        if (last is null) return;
        _phase.Text = last;
        ScrollToEnd();
    }

    // The lines still on their way go in before the final text, so the summary stays last.
    private void Flush() => _sink?.Deliver();

    public void Complete(string summary)
    {
        Flush();
        _bar.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(summary))
        {
            _phase.Text = string.Empty;
            return;
        }
        AppendSummary(summary, isError: false);
    }

    public void Fail(string message)
    {
        Flush();
        _bar.Visibility = Visibility.Collapsed;
        AppendSummary(message, isError: true);
    }

    public void Cancelled(string message)
    {
        Flush();
        _bar.Visibility = Visibility.Collapsed;
        _phase.Text = message;
    }

    private void AppendSummary(string text, bool isError)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = isError
                ? (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"]
                : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
        };
        var divider = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 6, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
        };
        _logPanel.Children.Add(divider);
        _logPanel.Children.Add(block);
        ScrollToEnd();
    }

    private void AppendLog(string text, bool emphasize)
    {
        while (_logPanel.Children.Count >= MaxLogEntries)
            _logPanel.Children.RemoveAt(0);

        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            IsTextSelectionEnabled = true,
            Foreground = emphasize
                ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        _logPanel.Children.Add(block);
    }

    private void ScrollToEnd()
    {
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, _scroll.ScrollableHeight, null);
    }
}
