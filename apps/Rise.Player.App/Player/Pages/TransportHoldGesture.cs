using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rise.App.Player.ViewModels;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Gives a previous/next button press-to-skip and hold-to-seek behaviour, shared by the player and the mini bar.
internal sealed class TransportHoldGesture
{
    private static readonly TimeSpan HoldDelay = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(600);

    private readonly PlayerViewModel viewModel;
    private readonly Button button;
    private readonly int direction;
    private readonly DispatcherQueueTimer holdTimer;
    private readonly DispatcherQueueTimer repeatTimer;
    private bool holdTriggered;

    private TransportHoldGesture(PlayerViewModel viewModel, Button button, int direction)
    {
        this.viewModel = viewModel;
        this.button = button;
        this.direction = direction;
        holdTimer = button.DispatcherQueue.CreateTimer();
        holdTimer.Interval = HoldDelay;
        holdTimer.OnTick(this, static gesture => gesture.OnHeld());
        repeatTimer = button.DispatcherQueue.CreateTimer();
        repeatTimer.Interval = RepeatDelay;
        repeatTimer.OnTick(this, static gesture => gesture.Seek());

        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => StopTimers()), true);
        button.PointerExited += (_, _) => StopTimers();
        button.PointerCanceled += (_, _) => StopTimers();
        button.Click += OnClick;
    }

    // Attaches the gesture to a previous or next button. A short click runs the skip command, a hold seeks repeatedly.
    internal static void Attach(Button button, PlayerViewModel viewModel, int direction) =>
        new TransportHoldGesture(viewModel, button, direction);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed)
        {
            holdTriggered = true;
            viewModel.SeekToChapter(direction);
            e.Handled = true;
            return;
        }
        holdTriggered = false;
        holdTimer.Start();
    }

    private void OnHeld()
    {
        holdTimer.Stop();
        holdTriggered = true;
        Seek();
        repeatTimer.Start();
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (holdTriggered)
        {
            holdTriggered = false;
            return;
        }
        if (direction < 0) viewModel.PreviousCommand.Execute(null);
        else viewModel.NextCommand.Execute(null);
    }

    private void Seek()
    {
        if (direction < 0) viewModel.SeekHoldBackCommand.Execute(null);
        else viewModel.SeekHoldForwardCommand.Execute(null);
    }

    private void StopTimers()
    {
        holdTimer.Stop();
        repeatTimer.Stop();
    }
}
