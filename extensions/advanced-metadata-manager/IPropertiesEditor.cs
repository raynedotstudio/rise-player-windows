using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Rise.Amm;

/// <summary>What a properties window edits. The picture is shown and changed in the same way for all of them.</summary>
public interface IPropertiesEditor : INotifyPropertyChanged
{
    event EventHandler? SaveSucceeded;
    event EventHandler<string>? SaveFailed;

    bool IsReadOnly { get; }
    bool IsSaving { get; }
    bool CanEditArtwork { get; }
    byte[]? Artwork { get; }
    bool HasArtwork { get; }

    IAsyncRelayCommand SaveCommand { get; }
    IAsyncRelayCommand PickArtworkCommand { get; }
    IAsyncRelayCommand ExportArtworkCommand { get; }
    IRelayCommand RemoveArtworkCommand { get; }
}
