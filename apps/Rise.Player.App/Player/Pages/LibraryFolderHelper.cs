using System.Globalization;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public static class LibraryFolderHelper
{
    public static string GetLocationSummary(int locations, int songs, int videos)
    {
        var locationText = locations == 1
            ? Strings.Format("Library_Location_One.Text", locations)
            : Strings.Format("Library_Location_Many.Text", locations);
        return string.Join(" \u00B7 ", locationText, GetMediaSummary(songs, videos));
    }

    public static string GetMediaSummary(int songs, int videos)
    {
        var songText = Strings.Format(songs == 1 ? "Hub_Stat_Song_One.Text" : "Hub_Stat_Songs_Many.Text", songs.ToString(CultureInfo.CurrentCulture));
        var videoText = Strings.Format(videos == 1 ? "Hub_Stat_Video_One.Text" : "Hub_Stat_Videos_Many.Text", videos.ToString(CultureInfo.CurrentCulture));
        return string.Join(" \u00B7 ", songText, videoText);
    }
}
