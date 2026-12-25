using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    /// in the background, or cancel it: then <paramref name="cancel"/> is called. Null: it cannot be cancelled.
    /// </summary>
    public static async Task RunInDialogAsync(
        XamlRoot xamlRoot, string title, Func<IProgress<string>, Task<string>> run, Action? cancel)
    {
        var panel = new OperationProgressPanel(L.Get("ComposePage.ProgressRunning"));
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel.Root,
            PrimaryButtonText = L.Get("ComposePage.RunInBackground"),
            SecondaryButtonText = cancel is null ? string.Empty : L.Get("About.Cancel"),
            DefaultButton = ContentDialogButton.None,
            XamlRoot = xamlRoot,
        };

        var operation = panel.ShowResultAsync(run, dialog);
        // Asked when the dialog starts to close: an operation that ends during that has shown its result to no one.
        var isLeftRunning = false;
        dialog.Closing += (_, _) => isLeftRunning = !operation.IsCompleted;
        var result = await dialog.ShowQueuedAsync();
        if (result == ContentDialogResult.Secondary)
        {
            cancel?.Invoke();
        }
        else if (isLeftRunning)
        {
            // Esc comes here too: it closes the dialog and the operation goes on.
            _ = NoticeWhenDoneAsync(dialog, title, operation);
            if (!operation.IsCompleted) await Dialogs.ShowInfoAsync(xamlRoot, title, L.Get("ComposePage.BackgroundHint"));
        }
    }

    // One of several containers may have failed, so the notice does not say "success", and its button brings the dialog
    // back with its lines.
    private static async Task NoticeWhenDoneAsync(ContentDialog dialog, string title, Task<(string Text, bool Failed)> operation)
    {
        var (text, failed) = await operation;
        WSLCC_App.App.Main?.ShowNotice(
            L.GetFormat("ComposePage.EndedTitle", title), string.IsNullOrWhiteSpace(text) ? L.Get("ComposePage.BackgroundEnded") : text, failed,
            () => dialog.ShowQueuedAsync());
    }

    /// <returns>How it ended, for the notice of an operation that was left in the background.</returns>
    private async Task<(string Text, bool Failed)> ShowResultAsync(
        Func<IProgress<string>, Task<string>> run, ContentDialog dialog)
    {
        (string Text, bool Failed) end;
        try
        {
            end = (await run(CreateSink()), false);
            Complete(end.Text);
        }
        catch (OperationCanceledException)
        {
            end = (L.Get("ComposePage.Cancelled"), false);
            Cancelled(end.Text);
        }
        catch (Exception ex)
        {
            end = (L.GetFormat("ComposePage.OperationFailed", ex.Message), true);
            Fail(end.Text);
        }
        dialog.PrimaryButtonText = L.Get("ComposePage.DoneButton");
        dialog.SecondaryButtonText = string.Empty;
        return end;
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
            AppendLog(last);
        }
        if (last is null) return;
        _phase.Text = last;
        ScrollToEnd();
    }

    // The lines still on their way go in before the final text, and none after it, so the summary stays last.
    private void Flush()
    {
        _sink?.Deliver();
        _sink?.Close();
    }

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

    // Colours come from styles and never from Application.Current.Resources: those are of the Windows theme, and the
    // dialog follows the theme of the app.
    private void AppendSummary(string text, bool isError)
    {
        // It ended before its first line: "Working..." is no longer true.
        if (_logPanel.Children.Count == 0) _phase.Text = string.Empty;
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        if (isError) block.Style = (Style)Application.Current.Resources["CriticalTextStyle"];
        var divider = new Border
        {
            Margin = new Thickness(0, 6, 0, 6),
            Style = (Style)Application.Current.Resources["DividerStyle"],
        };
        _logPanel.Children.Add(divider);
        _logPanel.Children.Add(block);
        ScrollToEnd();
    }

    private void AppendLog(string text)
    {
        while (_logPanel.Children.Count >= MaxLogEntries)
            _logPanel.Children.RemoveAt(0);

        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            IsTextSelectionEnabled = true,
        };
        _logPanel.Children.Add(block);
    }

    private void ScrollToEnd()
    {
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, _scroll.ScrollableHeight, null);
    }
}
