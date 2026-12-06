using System.Diagnostics;
using Microsoft.Maui.Graphics;

namespace LittleBlocks.Android;

public partial class MainPage : ContentPage
{
    private readonly GameWorld _world = new();
    private readonly AndroidAudioEngine _audio = new();
    private readonly IDispatcherTimer _timer;
    private long _lastTick;
    private TouchMode _touchMode;
    private bool _isVisible;

    public MainPage()
    {
        InitializeComponent();
        Shell.SetNavBarIsVisible(this, false);
        GameView.Drawable = _world;
        _world.SoundEffectRequested += _audio.PlayEffect;
        _audio.Failure += ShowAudioFailure;
        GameView.StartInteraction += OnTouchStart;
        GameView.DragInteraction += OnTouchDrag;
        GameView.EndInteraction += OnTouchEnd;

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.IsRepeating = true;
        _timer.Tick += OnTimerTick;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _isVisible = true;
        _lastTick = Stopwatch.GetTimestamp();
        _timer.Start();
        try
        {
            await _audio.StartAsync();
        }
        catch (InvalidOperationException exception)
        {
            ShowAudioFailure(exception.Message);
        }
        catch (IOException exception)
        {
            ShowAudioFailure(exception.Message);
        }

        if (!_isVisible)
        {
            _audio.Stop();
        }
    }

    protected override void OnDisappearing()
    {
        _isVisible = false;
        _timer.Stop();
        _world.SetInput(0, 0);
        _audio.Stop();
        base.OnDisappearing();
    }

    private void ShowAudioFailure(string message)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
            await DisplayAlertAsync("Audio unavailable", message, "OK"));
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = (float)Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds;
        _lastTick = now;
        _world.Update(elapsed);
        GameView.Invalidate();
    }

    private void OnTouchStart(object? sender, TouchEventArgs e)
    {
        if (!e.Touches.Any())
        {
            return;
        }

        var point = e.Touches[0];
        var width = (float)GameView.Width;
        var height = (float)GameView.Height;
        _world.SetInput(0, 0);
        _touchMode = TouchMode.None;

        var talkCenter = new PointF(width - 66, height - 102);
        if (Distance(point, talkCenter) <= 56)
        {
            _touchMode = TouchMode.Talk;
            _world.Interact();
            GameView.Invalidate();
            return;
        }

        var stickCenter = new PointF(88, height - 100);
        if (Distance(point, stickCenter) <= 82)
        {
            _touchMode = TouchMode.Joystick;
            UpdateJoystick(point, stickCenter);
        }
    }

    private void OnTouchDrag(object? sender, TouchEventArgs e)
    {
        if (_touchMode != TouchMode.Joystick || !e.Touches.Any())
        {
            return;
        }

        var stickCenter = new PointF(88, (float)GameView.Height - 100);
        UpdateJoystick(e.Touches[0], stickCenter);
    }

    private void OnTouchEnd(object? sender, TouchEventArgs e)
    {
        _touchMode = TouchMode.None;
        _world.SetInput(0, 0);
    }

    private void UpdateJoystick(PointF point, PointF center)
    {
        const float radius = 58;
        var horizontal = Math.Clamp((point.X - center.X) / radius, -1, 1);
        var vertical = Math.Clamp((center.Y - point.Y) / radius, -1, 1);
        _world.SetInput(horizontal, vertical);
    }

    private static float Distance(PointF first, PointF second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private enum TouchMode
    {
        None,
        Joystick,
        Talk
    }
}
