using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library.Native;

namespace Rise.App.Player;

// The small picture over the seek bar of a video from YouTube, of the place the pointer is at.
public sealed partial class PlayerPage
{
    private const double PreviewWidth = 192;
    private const double PreviewHeight = 144;
    // Moving to and fro near one place goes between these, and each takes up to 2 MB.
    private const int KeptSheets = 3;

    private readonly List<(int Index, BitmapImage Picture)> sheets = new();
    private readonly TranslateTransform sheetPlace = new();

    private void ShowPreview(double milliseconds)
    {
        if (ViewModel.Preview is not { Sheets.Length: > 0 } preview)
        {
            SeekPreview.Visibility = Visibility.Collapsed;
            return;
        }
        var scale = Math.Min(PreviewWidth / preview.Width, PreviewHeight / preview.Height);
        var (width, height) = (preview.Width * scale, preview.Height * scale);
        var perSheet = preview.Columns * preview.Rows;
        var place = Math.Clamp((int)(milliseconds / preview.IntervalMs), 0, preview.Sheets.Length * perSheet - 1);
        if (SeekPreview.Width != width || SeekPreview.Height != height || SeekPreview.Clip is null)
        {
            (SeekPreview.Width, SeekPreview.Height) = (width, height);
            SeekPreview.Clip = new RectangleGeometry { Rect = new(0, 0, width, height) };
            SeekPreviewSheet.RenderTransform = sheetPlace;
        }
        var picture = SheetAt(preview, place / perSheet, scale);
        if (!ReferenceEquals(SeekPreviewSheet.Source, picture))
        {
            SeekPreviewSheet.Source = picture;
            SizeSheet(picture, scale);
        }
        var cell = place % perSheet;
        sheetPlace.X = -(cell % preview.Columns) * width;
        sheetPlace.Y = -(cell / preview.Columns) * height;
        SeekPreview.Visibility = Visibility.Visible;
    }

    private BitmapImage SheetAt(RisePreview preview, int index, double scale)
    {
        var known = sheets.FindIndex(sheet => sheet.Index == index);
        var picture = known >= 0 ? sheets[known].Picture : new BitmapImage(new Uri(preview.Sheets[index]));
        if (known >= 0) sheets.RemoveAt(known);
        else picture.ImageOpened += (_, _) => { if (ReferenceEquals(SeekPreviewSheet.Source, picture)) SizeSheet(picture, scale); };
        sheets.Add((index, picture));
        if (sheets.Count > KeptSheets) sheets.RemoveAt(0);
        return picture;
    }

    // The last sheet is often shorter, so its size is only known once it is there.
    private void SizeSheet(BitmapImage picture, double scale)
    {
        SeekPreviewSheet.Width = picture.PixelWidth * scale;
        SeekPreviewSheet.Height = picture.PixelHeight * scale;
    }

    private void ForgetPreview()
    {
        sheets.Clear();
        if (SeekToolTip is not null) SeekPreviewSheet.Source = null;
    }
}
