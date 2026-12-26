using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal sealed class StreamingAuthService : IStreamingAuthService
{
    private readonly Func<XamlRoot?> getXamlRoot;

    public StreamingAuthService(Func<XamlRoot?> getXamlRoot)
    {
        this.getXamlRoot = getXamlRoot;
    }

    public StreamingSession? GetSession(StreamingProvider provider) => StreamingSessionStore.Load(provider);

    public async Task<StreamingSession?> SignInAsync(StreamingProvider provider, CancellationToken cancellationToken = default)
    {
        // One streaming service at a time: another one must be signed out of first.
        if (StreamingSessionStore.SignedInProvider is { } other && other != provider)
            throw new InvalidOperationException($"Sign out of {StreamingProviderNames.Of(other)} before signing in to {StreamingProviderNames.Of(provider)}.");

        var xamlRoot = getXamlRoot();
        if (xamlRoot is null) return null;

        var dialog = new StreamingLoginDialog(provider) { XamlRoot = xamlRoot };
        await dialog.ShowInAppThemeAsync();
        if (dialog.ResultSession is not { } session) return null;

        StreamingSessionStore.Save(session);
        return session;
    }

    public Task SignOutAsync(StreamingProvider provider, CancellationToken cancellationToken = default)
    {
        StreamingSessionStore.Clear(provider);
        return Task.CompletedTask;
    }
}
