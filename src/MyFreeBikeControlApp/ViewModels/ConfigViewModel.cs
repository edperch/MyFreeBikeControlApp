using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Core;
using MyFreeBikeControlApp.Input;
using MyFreeBikeControlApp.Obc;
// Disambiguate from System.Windows.Forms.Application.
using Application = System.Windows.Application;

namespace MyFreeBikeControlApp.ViewModels;

public enum RemapPhase
{
    None,
    // XInput (identity-level) capture
    Digital,
    Analog,
    // Generic-HID (raw-level) capture
    HidDigital,
    HidStickX,
    HidStickY,
}

/// <summary>
/// Backs the config window: the mapping rows (US-203), live status/last-input
/// readouts (US-202/203), the broadcast toggle, and the right-click remap
/// wizard (US-206..211). The wizard branches by active source: an XInput pad
/// remaps at the identity level (RemapProfile), while a generic-HID pad
/// calibrates at the raw index/axis level (HidDeviceLayout) — which is what lets
/// an unknown pad's sticks and extra buttons be fixed. Per-frame updates are
/// driven by the window calling <see cref="OnFrame"/> from a UI render timer.
/// </summary>
public sealed class ConfigViewModel : BindableBase
{
    public const string RemapHint = "Tip: right-click any control on the graphic to remap or unbind it.";

    private const float AnalogCaptureThreshold = 0.5f;
    // Raw HID axes are 0..1; ~0.35 from the gesture baseline is a clear, deliberate move.
    private const double HidAxisMoveThreshold = 0.35;
    private static readonly TimeSpan AnalogHold = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan FlashDuration = TimeSpan.FromMilliseconds(600);

    private readonly int _valueCount = Enum.GetValues<GamepadButton>().Length;
    private byte[] _prevValues;

    private string _statusMessage = "Ready.";
    private string _lastInput = "—";
    private string? _remapPrompt;
    private string _broadcastButtonText = "Start Broadcast";
    private bool _isBroadcasting;

    private RemapPhase _phase = RemapPhase.None;
    private string? _remapTargetRegionId;
    private GamepadButton _remapTargetButton;
    private PhysicalControl _remapTargetPhysical;

    // XInput analog capture state
    private PhysicalControl _analogCandidate = PhysicalControl.None;
    private DateTime _analogSince;

    // HID raw capture state
    private PhysicalControl _hidStickTarget;
    private int _hidChosenX = -1;
    private int _hidAxisCandidate = -1;
    private DateTime _hidAxisSince;
    private bool[] _hidPrevButtons = Array.Empty<bool>();
    private double[] _hidAxisBaseline = Array.Empty<double>();

    private string? _flashRegionId;
    private DateTime _flashUntil;

    public BridgeEngine Engine { get; }
    public GamepadLayout Layout { get; }
    public ImageSource GamepadImage { get; }
    public ObservableCollection<BindingRowViewModel> Bindings { get; } = new();

    public ICommand ToggleBroadcastCommand { get; }
    public ICommand ResetRemapCommand { get; }
    public ICommand SaveDiagnosticsCommand { get; }

    private string _diagnosticsText = "";
    private DateTime _nextDiagUpdate = DateTime.MinValue;

    /// <summary>Live snapshot of what the input layer sees (refreshed a few times a second).</summary>
    public string DiagnosticsText { get => _diagnosticsText; set => SetProperty(ref _diagnosticsText, value); }

    /// <summary>Input-source options for the selector.</summary>
    public IReadOnlyList<InputSourceMode> InputSourceOptions { get; } =
        new[] { InputSourceMode.Auto, InputSourceMode.XInputOnly, InputSourceMode.HidOnly };

    /// <summary>Currently selected input source (Auto / XInputOnly / HidOnly).</summary>
    public InputSourceMode SelectedInputSource
    {
        get => Engine.InputSource;
        set
        {
            if (value == Engine.InputSource) return;
            Engine.InputSource = value;
            Raise();
            RefreshBindingStates();
            SetStatus($"Input source set to {value}.");
        }
    }

    // ---- HID device picker (for when several HID controllers are connected) ----
    private string _hidListKey = "";
    private HidControllerInfo? _selectedHidController;
    private DateTime _nextHidRefresh = DateTime.MinValue;

    /// <summary>All HID controllers currently reported by Windows.</summary>
    public ObservableCollection<HidControllerInfo> HidControllers { get; } = new();

    /// <summary>True when at least one HID controller is present (shows the picker).</summary>
    public bool HasHidControllers => HidControllers.Count > 0;

    /// <summary>The HID controller the user chose to use.</summary>
    public HidControllerInfo? SelectedHidController
    {
        get => _selectedHidController;
        set
        {
            if (Nullable.Equals(_selectedHidController, value)) return;
            _selectedHidController = value;
            Raise();
            if (value is HidControllerInfo info && info.DeviceId != Engine.PreferredHidDeviceId)
            {
                Engine.PreferredHidDeviceId = info.DeviceId;
                RefreshBindingStates();
                SetStatus($"Using HID controller: {info.Name} ({info.VidPid}).");
            }
        }
    }

    public ConfigViewModel(BridgeEngine engine, GamepadLayout layout)
    {
        Engine = engine;
        Layout = layout;
        _prevValues = new byte[_valueCount];
        GamepadImage = LoadImage();

        ToggleBroadcastCommand = new RelayCommand(ToggleBroadcast);
        ResetRemapCommand = new RelayCommand(ResetRemap);
        SaveDiagnosticsCommand = new RelayCommand(() =>
        {
            try
            {
                string path = Engine.SaveDiagnosticsToFile();
                SetStatus($"Diagnostics saved to {path}");
            }
            catch (Exception ex) { SetStatus($"Could not save diagnostics: {ex.Message}"); }
        });

        BuildBindings();
        _isBroadcasting = engine.IsBroadcasting;
        _broadcastButtonText = _isBroadcasting ? "Stop Broadcast" : "Start Broadcast";

        engine.BroadcastStateChanged += r => OnUi(() =>
        {
            IsBroadcasting = r;
            BroadcastButtonText = r ? "Stop Broadcast" : "Start Broadcast";
        });
        engine.StatusMessage += msg => OnUi(() => SetStatus(msg));
        engine.ClientCountChanged += n => OnUi(() =>
            SetStatus(n == 0 ? "No apps connected." : $"{n} app(s) connected."));
        engine.ActiveDeviceChanged += () => OnUi(() =>
        {
            RefreshBindingStates();
            string kind = engine.ActiveIsHid ? "generic HID" : "XInput";
            SetStatus($"Controller detected: {engine.Poller.DeviceId} ({kind}).");
        });

        RefreshBindingStates();
        RefreshHidControllers();
    }

    // ------------------------------------------------------------- Bindable props

    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }
    public string LastInput { get => _lastInput; set => SetProperty(ref _lastInput, value); }
    public string? RemapPrompt { get => _remapPrompt; set { if (SetProperty(ref _remapPrompt, value)) Raise(nameof(IsRemapping)); } }
    public bool IsRemapping => _phase != RemapPhase.None;
    public string BroadcastButtonText { get => _broadcastButtonText; set => SetProperty(ref _broadcastButtonText, value); }
    public bool IsBroadcasting { get => _isBroadcasting; set => SetProperty(ref _isBroadcasting, value); }
    public string? RemapTargetRegionId => _remapTargetRegionId;
    public string? FlashRegionId => DateTime.UtcNow < _flashUntil ? _flashRegionId : null;

    public void SetStatus(string message) => StatusMessage = message;

    // ------------------------------------------------------------- Broadcast

    private void ToggleBroadcast()
    {
        if (Engine.IsBroadcasting)
        {
            Engine.StopBroadcast();
            SetStatus("Broadcast stopped.");
        }
        else
        {
            var result = Engine.StartBroadcast();
            SetStatus(result.Success
                ? $"Broadcasting on TCP port {Engine.Config.TcpPort}."
                : result.Error ?? "Could not start broadcasting.");
        }
    }

    // ------------------------------------------------------------- Remap wizard

    /// <summary>Starts a remap capture for the given region, branching by active source.</summary>
    public void BeginRemap(LayoutRegion region)
    {
        _remapTargetRegionId = region.Id;

        if (Engine.ActiveIsHid)
        {
            if (region.Kind == RegionKind.Stick)
            {
                _phase = RemapPhase.HidStickX;
                _hidStickTarget = region.Physical;
                _hidChosenX = -1;
                _hidAxisCandidate = -1;
                _hidAxisBaseline = SnapshotRawAxes(); // measure movement relative to rest-now
                RemapPrompt = $"Calibrating “{region.DisplayLabel}”. Push it fully RIGHT and hold. (Esc to cancel)";
            }
            else
            {
                _phase = RemapPhase.HidDigital;
                _remapTargetButton = region.Button;
                _hidPrevButtons = SnapshotHidButtons();
                RemapPrompt = $"Press the physical control for “{region.DisplayLabel}”. (Esc to cancel)";
            }
        }
        else
        {
            // Seed prev-values so an already-held control can't instantly satisfy capture.
            Array.Copy(Engine.Poller.CurrentState.RawValues, _prevValues, _valueCount);
            _analogCandidate = PhysicalControl.None;

            if (region.Kind is RegionKind.Stick or RegionKind.Trigger)
            {
                _phase = RemapPhase.Analog;
                _remapTargetPhysical = region.Physical;
                RemapPrompt = $"Move the physical control you want to use as “{region.DisplayLabel}”, and hold it briefly. (Esc to cancel)";
            }
            else
            {
                _phase = RemapPhase.Digital;
                _remapTargetButton = region.Button;
                RemapPrompt = $"Press the physical control you want to use as “{region.DisplayLabel}”. (Esc to cancel)";
            }
        }

        Raise(nameof(RemapTargetRegionId));
    }

    /// <summary>Starts a capture for a stick's click button (L3/R3), separate from its axes.</summary>
    public void BeginRemapStickClick(LayoutRegion region)
    {
        var click = region.Physical switch
        {
            PhysicalControl.LeftStick => GamepadButton.LeftStickButton,
            PhysicalControl.RightStick => GamepadButton.RightStickButton,
            _ => GamepadButton.None,
        };
        if (click == GamepadButton.None) return;

        _remapTargetRegionId = region.Id;
        _remapTargetButton = click;

        if (Engine.ActiveIsHid)
        {
            _phase = RemapPhase.HidDigital;
            _hidPrevButtons = SnapshotHidButtons();
            RemapPrompt = $"Press the {region.DisplayLabel} straight down (the stick click). (Esc to cancel)";
        }
        else
        {
            Array.Copy(Engine.Poller.CurrentState.RawValues, _prevValues, _valueCount);
            _phase = RemapPhase.Digital;
            RemapPrompt = $"Press the physical control for the {region.DisplayLabel} click. (Esc to cancel)";
        }

        Raise(nameof(RemapTargetRegionId));
    }

    /// <summary>Cancels an in-progress capture with no change (US-207/208).</summary>
    public void CancelRemap()
    {
        if (_phase == RemapPhase.None) return;
        _phase = RemapPhase.None;
        _remapTargetRegionId = null;
        RemapPrompt = null;
        Raise(nameof(RemapTargetRegionId));
        SetStatus("Remap cancelled.");
    }

    /// <summary>Explicitly unbinds an on-screen control (US-209), in whichever layer is active.</summary>
    public void Unbind(LayoutRegion region)
    {
        if (Engine.ActiveIsHid)
        {
            if (region.Kind == RegionKind.Stick)
                foreach (var zone in RemapProfile.Zones(region.Physical)) Engine.UnbindHid(zone);
            else
                Engine.UnbindHid(region.Button);
        }
        else
        {
            var profile = ActiveProfile();
            if (region.Kind == RegionKind.Stick)
                foreach (var zone in RemapProfile.Zones(region.Physical)) profile.UnbindOnscreen(zone);
            else
                profile.UnbindOnscreen(region.Button);
            Engine.RebuildTranslation();
            Engine.SaveConfig();
        }

        RefreshBindingStates();
        FlashRegion(region.Id);
        SetStatus($"“{region.DisplayLabel}” unbound.");
    }

    private void ResetRemap()
    {
        if (Engine.ActiveIsHid)
        {
            Engine.ResetActiveHidLayout();
        }
        else
        {
            ActiveProfile().Reset();
            Engine.RebuildTranslation();
            Engine.SaveConfig();
        }
        RefreshBindingStates();
        SetStatus("Remap reset to default for this controller.");
    }

    // ------------------------------------------------------------- Per-frame update

    /// <summary>Called each render tick with the latest snapshot (UI thread).</summary>
    public void OnFrame(GamepadState state)
    {
        DetectLastInput(state);

        switch (_phase)
        {
            case RemapPhase.Digital: TryCaptureDigital(state); break;
            case RemapPhase.Analog: TryCaptureAnalog(state); break;
            case RemapPhase.HidDigital: TryCaptureHidDigital(); break;
            case RemapPhase.HidStickX:
            case RemapPhase.HidStickY: TryCaptureHidStick(); break;
        }

        Array.Copy(state.RawValues, _prevValues, _valueCount);

        // Refresh the live diagnostics a few times a second (cheap; aids debugging).
        if (DateTime.UtcNow >= _nextDiagUpdate)
        {
            _nextDiagUpdate = DateTime.UtcNow.AddMilliseconds(250);
            DiagnosticsText = Engine.BuildDiagnostics();
        }

        if (DateTime.UtcNow >= _nextHidRefresh)
        {
            _nextHidRefresh = DateTime.UtcNow.AddSeconds(1);
            RefreshHidControllers();
        }
    }

    /// <summary>Keeps the HID device list and selection in sync with what's connected.</summary>
    private void RefreshHidControllers()
    {
        var list = Engine.HidControllers;
        string key = string.Join("|", list.Select(c => c.DeviceId));
        if (key != _hidListKey)
        {
            _hidListKey = key;
            HidControllers.Clear();
            foreach (var c in list) HidControllers.Add(c);
            Raise(nameof(HasHidControllers));
        }

        // Sync selection to the engine's preferred device (or first) WITHOUT persisting.
        string pref = Engine.PreferredHidDeviceId;
        HidControllerInfo? match = null;
        foreach (var c in HidControllers)
            if (c.DeviceId == pref) { match = c; break; }
        if (match is null && HidControllers.Count > 0) match = HidControllers[0];

        if (!Nullable.Equals(_selectedHidController, match))
        {
            _selectedHidController = match;
            Raise(nameof(SelectedHidController));
        }
    }

    private void DetectLastInput(GamepadState state)
    {
        for (int i = 1; i < _valueCount; i++)
        {
            if (_prevValues[i] == 0 && state.RawValues[i] != 0)
                LastInput = ((GamepadButton)i).Label();
        }
    }

    // ---- XInput identity-level capture ----

    private void TryCaptureDigital(GamepadState state)
    {
        for (int i = 1; i < _valueCount; i++)
        {
            var button = (GamepadButton)i;
            if (button.IsAnalog()) continue;
            if (_prevValues[i] == 0 && state.RawValues[i] != 0)
            {
                ActiveProfile().RemapDigital(button, _remapTargetButton);
                CompleteXInputCapture(button.Label());
                return;
            }
        }
    }

    private void TryCaptureAnalog(GamepadState state)
    {
        var (best, magnitude) = StrongestAnalog(state);
        if (best == PhysicalControl.None || magnitude < AnalogCaptureThreshold)
        {
            _analogCandidate = PhysicalControl.None;
            return;
        }

        if (best != _analogCandidate)
        {
            _analogCandidate = best;
            _analogSince = DateTime.UtcNow;
            return;
        }

        if (DateTime.UtcNow - _analogSince >= AnalogHold)
        {
            try
            {
                ActiveProfile().RemapAnalog(best, _remapTargetPhysical);
                CompleteXInputCapture(best.ToString());
            }
            catch (ArgumentException ex)
            {
                EndCapture();
                SetStatus(ex.Message);
            }
        }
    }

    private (PhysicalControl control, float magnitude) StrongestAnalog(GamepadState state)
    {
        var candidates = new (PhysicalControl c, float m)[]
        {
            (PhysicalControl.LeftStick, state.LeftStick.Magnitude),
            (PhysicalControl.RightStick, state.RightStick.Magnitude),
            (PhysicalControl.LeftTrigger, state[GamepadButton.LeftTrigger] / 255f),
            (PhysicalControl.RightTrigger, state[GamepadButton.RightTrigger] / 255f),
        };

        PhysicalControl best = PhysicalControl.None;
        float bestMag = 0f;
        foreach (var (c, m) in candidates)
            if (m > bestMag) { best = c; bestMag = m; }
        return (best, bestMag);
    }

    private void CompleteXInputCapture(string capturedLabel)
    {
        Engine.RebuildTranslation();
        Engine.SaveConfig();
        RefreshBindingStates();
        string? region = _remapTargetRegionId;
        EndCapture();
        if (region is not null) FlashRegion(region);
        SetStatus($"Remapped to physical “{capturedLabel}”.");
    }

    // ---- Generic-HID raw-level capture ----

    private void TryCaptureHidDigital()
    {
        int n = Engine.HidPoller.RawButtonCount;
        for (int i = 0; i < n; i++)
        {
            bool now = Engine.HidPoller.RawButton(i);
            bool prev = i < _hidPrevButtons.Length && _hidPrevButtons[i];
            if (!prev && now)
            {
                Engine.RemapHidButton(i, _remapTargetButton);
                CompleteHidCapture($"button {i}");
                return;
            }
        }
        _hidPrevButtons = SnapshotHidButtons();
    }

    private void TryCaptureHidStick()
    {
        // Detect movement relative to the baseline captured when the gesture started,
        // so a mis-sampled rest center can't derail the capture.
        int n = Engine.HidPoller.RawAxisCount;
        int best = -1;
        double bestMag = 0;
        for (int i = 0; i < n; i++)
        {
            if (_phase == RemapPhase.HidStickY && i == _hidChosenX) continue; // don't reuse the X axis
            double d = Math.Abs(AxisMove(i));
            if (d > bestMag) { bestMag = d; best = i; }
        }

        if (best < 0 || bestMag < HidAxisMoveThreshold)
        {
            _hidAxisCandidate = -1;
            return;
        }

        if (best != _hidAxisCandidate)
        {
            _hidAxisCandidate = best;
            _hidAxisSince = DateTime.UtcNow;
            return;
        }

        if (DateTime.UtcNow - _hidAxisSince < AnalogHold) return;

        double delta = AxisMove(best);
        double center = best < _hidAxisBaseline.Length ? _hidAxisBaseline[best] : 0.5; // rest at gesture start
        if (_phase == RemapPhase.HidStickX)
        {
            // Pushing RIGHT must yield +X, so invert if the axis decreased.
            Engine.RemapHidStickAxis(_hidStickTarget, isX: true, best, invert: delta < 0, center: center);
            _hidChosenX = best;
            _hidAxisCandidate = -1;
            _phase = RemapPhase.HidStickY;
            RemapPrompt = "Now push the stick fully DOWN and hold. (Esc to cancel)";
        }
        else
        {
            // Pushing DOWN must yield -Y, so invert if the axis increased.
            Engine.RemapHidStickAxis(_hidStickTarget, isX: false, best, invert: delta > 0, center: center);
            CompleteHidCapture($"axes {_hidChosenX}/{best}");
        }
    }

    /// <summary>Signed movement of raw axis i from the gesture baseline.</summary>
    private double AxisMove(int i)
    {
        double baseline = i < _hidAxisBaseline.Length ? _hidAxisBaseline[i] : 0.5;
        return Engine.HidPoller.RawAxisValue(i) - baseline;
    }

    private double[] SnapshotRawAxes()
    {
        int n = Engine.HidPoller.RawAxisCount;
        var a = new double[n];
        for (int i = 0; i < n; i++) a[i] = Engine.HidPoller.RawAxisValue(i);
        return a;
    }

    private void CompleteHidCapture(string capturedLabel)
    {
        RefreshBindingStates();
        string? region = _remapTargetRegionId;
        EndCapture();
        if (region is not null) FlashRegion(region);
        SetStatus($"Calibrated to raw {capturedLabel}.");
    }

    private bool[] SnapshotHidButtons()
    {
        int n = Engine.HidPoller.RawButtonCount;
        var a = new bool[n];
        for (int i = 0; i < n; i++) a[i] = Engine.HidPoller.RawButton(i);
        return a;
    }

    private void EndCapture()
    {
        _phase = RemapPhase.None;
        _remapTargetRegionId = null;
        RemapPrompt = null;
        Raise(nameof(RemapTargetRegionId));
    }

    private void FlashRegion(string regionId)
    {
        _flashRegionId = regionId;
        _flashUntil = DateTime.UtcNow + FlashDuration;
    }

    // ------------------------------------------------------------- Helpers

    private RemapProfile ActiveProfile() => Engine.Config.GetOrCreateProfile(Engine.ActiveDeviceId);

    private void BuildBindings()
    {
        foreach (var button in GamepadButtons.All)
        {
            var current = Engine.Config.ActionMap.TryGetValue(button, out var a) ? a : ObcAction.None;
            Bindings.Add(new BindingRowViewModel(button, current, OnActionChanged));
        }
    }

    private void OnActionChanged(GamepadButton button, ObcAction action)
    {
        Engine.SetActionMapping(button, action);
        SetStatus($"Saved: {button.Label()} → {action.DisplayName()}.");
    }

    /// <summary>Recomputes each row's unbound state from the active layer (US-209).</summary>
    public void RefreshBindingStates()
    {
        HashSet<GamepadButton> driven;
        if (Engine.ActiveIsHid && Engine.ActiveHidLayout is not null)
        {
            driven = Engine.ActiveHidLayout.DrivenOnscreen();
        }
        else
        {
            var translation = ActiveProfile().BuildTranslation();
            driven = new HashSet<GamepadButton>(translation.Where(b => b != GamepadButton.None));
        }

        foreach (var row in Bindings)
            row.IsUnbound = !driven.Contains(row.Button);
    }

    private static void OnUi(Action action)
    {
        var app = Application.Current;
        if (app is null) { action(); return; }
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.Invoke(action);
    }

    private static ImageSource LoadImage()
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.UriSource = new Uri("pack://application:,,,/Assets/GamepadLayout.png", UriKind.Absolute);
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.EndInit();
        img.Freeze();
        return img;
    }
}
