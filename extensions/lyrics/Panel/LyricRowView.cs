using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace Rise.Lyrics;

/// <summary>How the rows look, from the user's settings and the player's theme.</summary>
internal sealed record LyricStyle(
    FontFamily? Font,
    double Size,
    FontWeight Weight,
    HorizontalAlignment Alignment,
    bool WordSync,
    bool FadeInactive,
    bool Animate,
    Brush Text,
    Brush Waiting,
    SolidColorBrush Sung)
{
    internal TextAlignment TextAlignment => Alignment switch
    {
        HorizontalAlignment.Center => TextAlignment.Center,
        HorizontalAlignment.Right => TextAlignment.Right,
        _ => TextAlignment.Left,
    };

    internal TextBlock Block(string text)
    {
        var block = new TextBlock { Text = text, FontSize = Size, FontWeight = Weight, Foreground = Text };
        if (Font is not null) block.FontFamily = Font;
        return block;
    }
}

/// <summary>
/// One row of the panel. A timed row is a button that plays from there, so it works with a mouse, touch, the keyboard
/// and a screen reader alike. Each kind of row fills in <see cref="Update"/>, which runs while the row is the current one,
/// each time it said something would change.
/// </summary>
internal abstract class LyricRowView
{
    internal static readonly Thickness Padding = new(10, 6, 10, 6);
    private const float RestingScale = 0.93f;
    private static readonly TimeSpan ChangeTime = TimeSpan.FromMilliseconds(380);

    protected LyricRowView(LyricRow row, LyricStyle style, FrameworkElement content)
    {
        Row = row;
        Style = style;
        Element = row.IsTimed ? CreateButton(row, content) : new Border { Child = content };
        if (Element is Button button) button.Padding = Padding;
        else ((Border)Element).Padding = Padding;

        // Rows grow from the edge the text is lined up with, so that edge stays straight.
        Element.SizeChanged += (_, e) => Element.CenterPoint = new Vector3((float)(e.NewSize.Width * style.Alignment switch
        {
            HorizontalAlignment.Center => 0.5,
            HorizontalAlignment.Right => 1,
            _ => 0,
        }), (float)e.NewSize.Height / 2, 0);
        if (!style.Animate) return;
        Element.OpacityTransition = new ScalarTransition { Duration = ChangeTime };
        Element.ScaleTransition = new Vector3Transition { Duration = ChangeTime };
    }

    internal LyricRow Row { get; }

    internal FrameworkElement Element { get; }

    protected LyricStyle Style { get; }

    /// <summary>Whether the keyboard is on the row, which would lose its place if the row went.</summary>
    internal bool HasFocus => Element is Button { FocusState: not FocusState.Unfocused };

    /// <summary>
    /// Draws the row as it is at this moment of the song, and sets off whatever moves by itself from here.
    /// <paramref name="pulse"/> is the beat, 0 to 1. Returns when in the song the row next needs this.
    /// </summary>
    internal abstract double Update(double positionMs, double pulse, bool isPlaying);

    /// <summary>The song has moved on from this row, which keeps its colour as it fades out.</summary>
    internal virtual void Leave()
    {
    }

    /// <summary>Puts the row back as it looks when it is not the current one.</summary>
    internal abstract void Rest();

    /// <summary>The row is about to be let go of.</summary>
    internal virtual void Discard()
    {
    }

    /// <summary>
    /// Sets how far the row steps back. <paramref name="distance"/> counts rows from the current one, below it
    /// positive; null when there is no current row to step back from.
    /// </summary>
    internal void Place(int? distance, bool isBrowsing)
    {
        if (!Row.IsTimed)
        {
            Element.Opacity = 1;
            return;
        }
        var isCurrent = distance == 0;
        Element.Scale = new Vector3(isCurrent ? 1 : RestingScale, isCurrent ? 1 : RestingScale, 1);
        Element.Opacity = isCurrent ? 1
            : isBrowsing ? 0.85
            : !Style.FadeInactive ? 0.65
            : distance is not { } rows ? 0.58
            // The current line is at the top, and the ones already sung leave past it.
            : rows < 0 ? 0
            : Math.Max(0.14, 0.62 - (0.08 * (rows - 1)));
        Element.IsHitTestVisible = Element.Opacity > 0;
        OnPlaced(distance);
    }

    /// <summary>The row has a new distance from the current one.</summary>
    protected virtual void OnPlaced(int? distance)
    {
    }

    /// <summary>Lets the row lag behind a scroll and catch up, further the lower it is.</summary>
    internal void Trail(int rowsBelow)
    {
        var lag = Math.Min(34, 7 * rowsBelow);
        Slide(TimeSpan.FromMilliseconds(520 + (30 * rowsBelow)), (0, 0), (0.28f, lag), (1, 0));
    }

    /// <summary>Brings the row up into place as the lyrics appear.</summary>
    internal void Enter(int order) => Slide(TimeSpan.FromMilliseconds(420 + (45 * order)), (0, 28 + (10 * order)), (1, 0));

    private void Slide(TimeSpan duration, params (float At, float Y)[] steps)
    {
        if (!Style.Animate) return;
        // Not from the row's own visual: once that has been handed out, WinUI refuses to set the row's Scale and
        // Translation ("Access is denied"), which takes the whole app down.
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.7f), new Vector2(0.2f, 1));
        var slide = compositor.CreateVector3KeyFrameAnimation();
        foreach (var (at, y) in steps) slide.InsertKeyFrame(at, new Vector3(0, y, 0), ease);
        slide.Duration = duration;
        slide.Target = "Translation";
        Element.StartAnimation(slide);
    }

    private static Button CreateButton(LyricRow row, FrameworkElement content)
    {
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(button, row.Kind == LyricRowKind.Interlude ? ResourceStrings.Get("Lyrics_Interlude") : row.Text);
        return button;
    }
}

/// <summary>A line timed as a whole, or not at all: the current one takes the accent colour.</summary>
internal sealed class LyricLineView : LyricRowView
{
    private readonly TextBlock block;

    internal LyricLineView(LyricRow row, LyricStyle style) : this(row, style, CreateBlock(row, style))
    {
    }

    private LyricLineView(LyricRow row, LyricStyle style, TextBlock block) : base(row, style, block) => this.block = block;

    internal override double Update(double positionMs, double pulse, bool isPlaying)
    {
        if (block.Foreground != Style.Sung) block.Foreground = Style.Sung;
        return double.PositiveInfinity;
    }

    internal override void Rest() => block.Foreground = Style.Text;

    internal static TextBlock CreateBlock(LyricRow row, LyricStyle style)
    {
        var block = style.Block(row.Text);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextAlignment = style.TextAlignment;
        return block;
    }
}

/// <summary>
/// A line timed word by word: colour sweeps through each word for as long as it is sung, the word lifts as it is
/// reached, and one that is held swells. A block for every word of a song takes tens of megabytes, so a line is one plain
/// block until it is about to be sung, and again once it has gone.
/// </summary>
internal sealed class LyricWordsView : LyricRowView
{
    // Half the width of the soft edge between sung and unsung, as a share of the word.
    private const double SoftEdge = 0.16;
    private const double HeldMs = 850;
    private static readonly Vector3 Lifted = new(0, -2, 0);

    private enum WordState
    {
        Resting,
        Waiting,
        Singing,
        Sung
    }

    private sealed class Word(TimedWord timing, TextBlock block)
    {
        internal TimedWord Timing { get; } = timing;
        internal TextBlock Block { get; } = block;
        internal WordState State { get; set; }
    }

    // The next lines are split into words early, so a line is ready before the song reaches it.
    private const int RowsReady = 2;

    private readonly Border holder;
    // Empty while the line is one plain block.
    private Word[] words = [];
    // One word is sung at a time, so a line needs one sweep.
    private readonly WordSweep sweep;

    internal LyricWordsView(LyricRow row, LyricStyle style) : this(row, style, new Border { Child = LyricLineView.CreateBlock(row, style) })
    {
    }

    private LyricWordsView(LyricRow row, LyricStyle style, Border holder) : base(row, style, holder)
    {
        this.holder = holder;
        // The height kept by Join only suits the width it was measured at.
        holder.SizeChanged += (_, e) =>
        {
            if (words.Length == 0 && e.PreviousSize.Width != e.NewSize.Width) holder.MinHeight = 0;
        };
        sweep = new WordSweep(style.Sung.Color, SoftEdge);
    }

    internal override double Update(double positionMs, double pulse, bool isPlaying)
    {
        Split();
        var next = double.PositiveInfinity;
        foreach (var word in words)
        {
            var state = positionMs < word.Timing.StartMs ? WordState.Waiting
                : positionMs >= word.Timing.EndMs || !Style.Animate ? WordState.Sung
                : WordState.Singing;
            if (state != word.State) SetState(word, state);
            if (state == WordState.Waiting) next = Math.Min(next, word.Timing.StartMs);
            if (state != WordState.Singing) continue;
            // A line that has just been made has no size to sweep across until it is laid out.
            next = Math.Min(next, WordSweep.CanSweep(word.Block) ? word.Timing.EndMs : positionMs + 16);
            sweep.Follow(word.Block, word.Timing, positionMs, isPlaying);
        }
        return next;
    }

    internal override void Leave()
    {
        foreach (var word in words)
            if (word.State != WordState.Sung) SetState(word, WordState.Sung);
    }

    internal override void Rest()
    {
        foreach (var word in words)
            if (word.State != WordState.Resting) SetState(word, WordState.Resting);
    }

    internal override void Discard() => sweep.Stop();

    // The line just sung keeps its words while it fades out.
    protected override void OnPlaced(int? distance)
    {
        if (distance is >= 0 and <= RowsReady) Split();
        else if (distance != -1) Join();
    }

    private void Split()
    {
        if (words.Length > 0) return;
        words = CreateWords(Row, Style);
        holder.MinHeight = 0;
        holder.Child = CreatePanel(words, Style);
    }

    private void Join()
    {
        if (words.Length == 0) return;
        sweep.Stop();
        words = [];
        // The lines below stay where they are, even if the plain block is a little shorter.
        holder.MinHeight = holder.ActualHeight;
        holder.Child = LyricLineView.CreateBlock(Row, Style);
    }

    private void SetState(Word word, WordState state)
    {
        if (word.State == WordState.Singing) sweep.Stop();
        word.State = state;
        word.Block.Foreground = state switch
        {
            // The sweep lays the sung colour over a word that is being sung.
            WordState.Waiting or WordState.Singing => Style.Waiting,
            WordState.Sung => Style.Sung,
            _ => Style.Text,
        };
        if (!Style.Animate) return;
        word.Block.Translation = state is WordState.Singing or WordState.Sung ? Lifted : Vector3.Zero;
        var isHeld = state == WordState.Singing && word.Timing.EndMs - word.Timing.StartMs >= HeldMs;
        if (isHeld) word.Block.CenterPoint = new Vector3((float)word.Block.ActualWidth / 2, (float)word.Block.ActualHeight * 0.7f, 0);
        word.Block.Scale = isHeld ? new Vector3(1.07f, 1.07f, 1) : Vector3.One;
    }

    private static Word[] CreateWords(LyricRow row, LyricStyle style)
    {
        var words = new Word[row.Words.Count];
        for (var i = 0; i < words.Length; i++)
        {
            var timing = row.Words[i];
            var block = style.Block(timing.Text);
            if (timing.EndsWord) block.Margin = new Thickness(0, 0, style.Size * 0.27, 0);
            if (style.Animate)
            {
                block.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(260) };
                block.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(420) };
            }
            words[i] = new Word(timing, block);
        }
        return words;
    }

    private static WordWrapPanel CreatePanel(Word[] words, LyricStyle style)
    {
        var panel = new WordWrapPanel { Alignment = style.Alignment, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var word in words) panel.Add(word.Block, word.Timing.EndsWord);
        return panel;
    }
}

/// <summary>Three dots that fill one after another until the singing starts again, moving with the music.</summary>
internal sealed class LyricInterludeView : LyricRowView
{
    private const int DotCount = 3;
    private const double Unfilled = 0.28;
    // The dots are set this often, and glide between settings by themselves.
    private const double StepMs = 40;

    private readonly StackPanel dots;

    internal LyricInterludeView(LyricRow row, LyricStyle style) : this(row, style, CreateDots(style))
    {
    }

    private LyricInterludeView(LyricRow row, LyricStyle style, StackPanel dots) : base(row, style, dots) => this.dots = dots;

    internal override double Update(double positionMs, double pulse, bool isPlaying)
    {
        var filled = DotCount * (positionMs - Row.StartMs) / Math.Max(1, Row.EndMs - Row.StartMs);
        for (var i = 0; i < DotCount; i++)
        {
            var dot = dots.Children[i];
            dot.Opacity = Unfilled + ((1 - Unfilled) * Math.Clamp(filled - i, 0, 1));
            if (!Style.Animate) continue;
            // A slow breath under the beat, a little later for each dot, so the row is alive in quiet passages too.
            var breath = Math.Sin((positionMs / 900) - (i * 0.7));
            var scale = (float)(1 + (0.07 * breath) + (0.3 * pulse));
            dot.Scale = new Vector3(scale, scale, 1);
        }
        return positionMs + StepMs;
    }

    internal override void Rest()
    {
        foreach (var dot in dots.Children)
        {
            dot.Opacity = Unfilled;
            dot.Scale = Vector3.One;
        }
    }

    private static double DotSize(LyricStyle style) => Math.Max(8, style.Size * 0.42);

    /// <summary>The dots with the room above and below them.</summary>
    internal static double HeightFor(LyricStyle style) => DotSize(style) * 2;

    private static StackPanel CreateDots(LyricStyle style)
    {
        var size = DotSize(style);
        var dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = size * 0.75,
            HorizontalAlignment = style.Alignment,
            Margin = new Thickness(2, size * 0.5, 2, size * 0.5),
        };
        for (var i = 0; i < DotCount; i++)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = size,
                Height = size,
                Fill = style.Sung,
                Opacity = Unfilled,
                CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0),
            };
            if (style.Animate)
            {
                dot.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(StepMs * 1.6) };
                dot.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(StepMs * 1.6) };
            }
            dots.Children.Add(dot);
        }
        return dots;
    }
}
