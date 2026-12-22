using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal interface IStreamingHomeProvider
{
    StreamingProvider Provider { get; }
    /// <summary>What one of the service's Explore tabs shows.</summary>
    Task<StreamingHomeFeed> LoadAsync(ExploreTab tab, StreamingSession? session, CancellationToken cancellationToken = default);
}

internal interface IStreamingAuthService
{
    StreamingSession? GetSession(StreamingProvider provider);
    Task<StreamingSession?> SignInAsync(StreamingProvider provider, CancellationToken cancellationToken = default);
    Task SignOutAsync(StreamingProvider provider, CancellationToken cancellationToken = default);
}
