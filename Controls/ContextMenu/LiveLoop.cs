using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace AcrfAnnotationTool.Controls.Menus;

/// <summary>
/// Continuous per-frame callback on the shared <see cref="MotionScheduler"/> frame batch.
/// Runs only while the owner is attached, effectively visible, inside the viewport (when <see cref="TracksViewport"/>)
/// and at a motion level of at least <see cref="MinimumLevel"/>.
/// </summary>
public sealed class LiveLoop : IMotionDriver, IDisposable
{
    private readonly Visual _owner;
    private readonly Func<double, bool> _step;
    private ArcMotionLevel _minimumLevel = ArcMotionLevel.Full;
    private bool _tracksViewport;
    private double _viewportMargin;
    private bool _active;
    private bool _running;
    private bool _inViewport = true;
    private bool _waitingForLayout;
    private bool _viewportHooked;
    private bool _attached;
    private bool _disposed;

    public LiveLoop(Visual owner, Func<double, bool> step)
    {
        _owner = owner;
        _step = step;
        _attached = owner.IsAttachedToVisualTree();
        owner.AttachedToVisualTree += OnAttached;
        owner.DetachedFromVisualTree += OnDetached;
        owner.PropertyChanged += OnOwnerPropertyChanged;
        if (owner is StyledElement styled)
        {
            styled.ResourcesChanged += OnResourcesChanged;
        }
        TracksViewport = true;
    }

    public event Action<bool>? RunningChanged;

    public ArcMotionLevel MinimumLevel
    {
        get => _minimumLevel;
        set
        {
            _minimumLevel = value;
            Refresh();
        }
    }

    public bool TracksViewport
    {
        get => _tracksViewport;
        set
        {
            if (_tracksViewport == value)
            {
                return;
            }
            _tracksViewport = value;
            _inViewport = true;
            Refresh();
        }
    }

    public double ViewportMargin
    {
        get => _viewportMargin;
        set => _viewportMargin = Math.Max(0, value);
    }

    public bool IsActive => _active;

    public bool IsRunning => _running;

    public bool CanRun
    {
        get
        {
            if (_disposed || !_attached || !_owner.IsVisible || !_owner.IsEffectivelyVisible)
            {
                return false;
            }
            if (_tracksViewport && !_inViewport)
            {
                return false;
            }
            return ArcMotion.GetEffectiveLevel(_owner) >= _minimumLevel;
        }
    }

    Visual? IMotionDriver.Owner => _owner;

    public void Start()
    {
        if (_active && _running)
        {
            return;
        }
        _active = true;
        Refresh();
    }

    public void Stop()
    {
        _active = false;
        Refresh();
    }

    public void Refresh()
    {
        HookViewport(_tracksViewport && _active && !_disposed && _owner.IsVisible);
        var run = _active && CanRun;
        WaitForLayout(_active && !run && !_disposed && _attached && _owner.IsVisible && !_owner.IsEffectivelyVisible);
        if (run == _running)
        {
            return;
        }
        if (run && !MotionScheduler.Register(this, _owner))
        {
            return;
        }
        SetRunning(run);
    }

    private void HookViewport(bool hook)
    {
        if (hook == _viewportHooked || _owner is not Layoutable layoutable)
        {
            return;
        }
        _viewportHooked = hook;
        if (hook)
        {
            layoutable.EffectiveViewportChanged += OnViewportChanged;
        }
        else
        {
            layoutable.EffectiveViewportChanged -= OnViewportChanged;
            _inViewport = true;
        }
    }

    private void WaitForLayout(bool wait)
    {
        if (wait == _waitingForLayout || _owner is not Layoutable layoutable)
        {
            return;
        }
        _waitingForLayout = wait;
        if (wait)
        {
            layoutable.LayoutUpdated += OnLayoutUpdated;
        }
        else
        {
            layoutable.LayoutUpdated -= OnLayoutUpdated;
        }
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => Refresh();

    private void SetRunning(bool running)
    {
        if (_running == running)
        {
            return;
        }
        _running = running;
        RunningChanged?.Invoke(running);
    }

    bool IMotionDriver.Advance(double dt)
    {
        if (!_running)
        {
            return false;
        }
        if (!_step(dt))
        {
            _active = false;
            SetRunning(false);
            return false;
        }
        return _running;
    }

    void IMotionDriver.Snap()
    {
        SetRunning(false);
        WaitForLayout(_active && !_disposed && _attached && _owner.IsVisible && !_owner.IsEffectivelyVisible);
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => AttachmentChanged(true);

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => AttachmentChanged(false);

    private void AttachmentChanged(bool attached)
    {
        _attached = attached;
        _inViewport = true;
        Refresh();
    }

    private void OnResourcesChanged(object? sender, ResourcesChangedEventArgs e) => Refresh();

    private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == ArcMotion.LevelProperty)
        {
            Refresh();
        }
    }

    private void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var size = _owner.Bounds.Size;
        var inView = size.Width <= 0 || size.Height <= 0 || e.EffectiveViewport.Intersects(new Rect(size).Inflate(_viewportMargin));
        if (inView == _inViewport)
        {
            return;
        }
        _inViewport = inView;
        Refresh();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _active = false;
        SetRunning(false);
        WaitForLayout(false);
        HookViewport(false);
        _disposed = true;
        _owner.AttachedToVisualTree -= OnAttached;
        _owner.DetachedFromVisualTree -= OnDetached;
        _owner.PropertyChanged -= OnOwnerPropertyChanged;
        if (_owner is StyledElement styled)
        {
            styled.ResourcesChanged -= OnResourcesChanged;
        }
    }
}
