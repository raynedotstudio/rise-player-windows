using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Documents;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

// Turns an Apple Music biography into a paragraph. The core reads its few tags and drops the rest.
internal static class BioParser
{
    public static Paragraph ToParagraph(string bio)
    {
        var paragraph = new Paragraph();
        foreach (var part in Ask("artists.biography", With("html", bio), Json.StyledTextArray)!)
        {
            paragraph.Inlines.Add(part.IsLineBreak ? new LineBreak() : new Run
            {
                Text = part.Text,
                FontWeight = part.IsBold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = part.IsItalic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
            });
        }
        return paragraph;
    }
}
