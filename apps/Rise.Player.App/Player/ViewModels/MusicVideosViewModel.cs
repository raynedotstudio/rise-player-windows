using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Rise.App.Player.Hub;

namespace Rise.App.Player.ViewModels;

/// <summary>
/// A page's Music videos section: the videos to show as cards, and whether there are any to show. The page says
/// where its videos come from (an album's, say) when it asks for them; a section with none takes no space.
/// </summary>
public sealed partial class MusicVideosViewModel : ObservableObject
{
    private readonly IContentHubHost host;

    internal MusicVideosViewModel(IContentHubHost host) => this.host = host;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SectionVisibility))]
    public partial IReadOnlyList<LibraryHubEntry> Videos { get; private set; } = [];

    public Visibility SectionVisibility => Videos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Shows the videos <paramref name="find"/> gives, replacing any shown before. Call it on the UI thread; the
    /// lookup itself runs wherever <paramref name="find"/> runs it. A cancelled load leaves the section as it was.
    /// </summary>
    internal async Task LoadAsync(Func<CancellationToken, Task<IReadOnlyList<StreamingHomeItem>>> find, CancellationToken cancellationToken)
    {
        IReadOnlyList<StreamingHomeItem> found;
        try
        {
            found = await find(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancellationToken.IsCancellationRequested) return;
        Videos = found
            .Select(video => StreamingCardFactory.Create(video, LibraryCardSize.Medium, item => StreamingCardFactory.Play(host, item)))
            .ToList();
    }
}
