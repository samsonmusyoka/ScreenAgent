using System.Windows;
using System.Windows.Threading;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.App.Services;

/// <summary>
/// Shows confirmation and retry prompts on the WPF UI thread. Prompts are always shown top-most relative to the
/// main window and default to the safe choice (No / Abort) so dismissing a dialog never approves an action.
/// </summary>
public sealed class WpfUserInteraction : IUserInteraction
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<Window?> _ownerProvider;

    public WpfUserInteraction(Dispatcher dispatcher, Func<Window?> ownerProvider)
    {
        _dispatcher = dispatcher;
        _ownerProvider = ownerProvider;
    }

    public async Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return false;
        request ??= new ConfirmationRequest();

        var message = request.Message;
        if (!string.IsNullOrWhiteSpace(request.ActionJson))
            message += "\n\nAction:\n" + Shorten(request.ActionJson!, 1200);
        if (request.Forced)
            message += "\n\nThis action always requires your confirmation and cannot be bypassed.";

        try
        {
            return await _dispatcher.InvokeAsync(() =>
            {
                var owner = _ownerProvider();
                var result = owner is not null
                    ? MessageBox.Show(owner, message, request.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                    : MessageBox.Show(message, request.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                return result == MessageBoxResult.Yes;
            }, DispatcherPriority.Normal, ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<UserPromptChoice> AskUserAsync(UserPromptRequest request, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return UserPromptChoice.Abort;
        request ??= new UserPromptRequest();

        var message =
            request.Message +
            "\n\nYes = " + request.SuggestionRetry +
            "\nNo = " + request.SuggestionSkip +
            "\nCancel = Abort the plan";

        try
        {
            return await _dispatcher.InvokeAsync(() =>
            {
                var owner = _ownerProvider();
                var result = owner is not null
                    ? MessageBox.Show(owner, message, request.Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel)
                    : MessageBox.Show(message, request.Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                return result switch
                {
                    MessageBoxResult.Yes => UserPromptChoice.Retry,
                    MessageBoxResult.No => UserPromptChoice.Skip,
                    _ => UserPromptChoice.Abort
                };
            }, DispatcherPriority.Normal, ct);
        }
        catch (OperationCanceledException)
        {
            return UserPromptChoice.Abort;
        }
    }

    private static string Shorten(string value, int max) =>
        value.Length <= max ? value : value[..max] + "\n…";
}
