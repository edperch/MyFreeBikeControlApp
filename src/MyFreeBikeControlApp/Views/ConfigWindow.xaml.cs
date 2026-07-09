using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Core;
using MyFreeBikeControlApp.Input;
using MyFreeBikeControlApp.ViewModels;
// UseWindowsForms pulls System.Drawing and System.Windows.Forms into scope; force
// the WPF types for the simple names this file uses.
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Cursors = System.Windows.Input.Cursors;

namespace MyFreeBikeControlApp.Views;

/// <summary>
/// The graphical mapping window (EPIC-02). Renders the gamepad artwork with a
/// live overlay: neon-green highlights on active controls, crosshairs tracking
/// each analog stick, per-region labels, and the right-click remap wizard.
/// The overlay is refreshed every frame from the poller's current snapshot.
/// </summary>
public partial class ConfigWindow : Window
{
    private const double StageW = 1000;
    private const double StageH = 692;

    private readonly ConfigViewModel _vm;
    private readonly GamepadLayout _layout;
    private readonly int _valueCount = Enum.GetValues<GamepadButton>().Length;

    private readonly Dictionary<string, RegionVisual> _visuals = new();

    // Overlay brushes (frozen for perf).
    private static readonly Brush FaintOutline = Freeze(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)));
    private static readonly Brush NeonActive = Freeze(new SolidColorBrush(Color.FromArgb(140, 0, 255, 90)));
    private static readonly Brush RemapBlue = Freeze(new SolidColorBrush(Color.FromArgb(170, 60, 130, 255)));
    private static readonly Brush FlashGreen = Freeze(new SolidColorBrush(Color.FromArgb(200, 46, 213, 115)));
    private static readonly Brush Transparent = Brushes.Transparent;
    private static readonly Brush CrosshairBrush = Freeze(new SolidColorBrush(Color.FromArgb(230, 0, 255, 200)));

    public ConfigWindow(BridgeEngine engine)
    {
        InitializeComponent();

        _layout = GamepadLayoutRegion.Load();
        _vm = new ConfigViewModel(engine, _layout);
        DataContext = _vm;

        BuildOverlay();

        Loaded += (_, _) => CompositionTarget.Rendering += OnRender;
        Closed += (_, _) => CompositionTarget.Rendering -= OnRender;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _vm.CancelRemap();
        };
        // Clicking empty overlay space cancels an in-progress capture.
        OverlayCanvas.MouseLeftButtonDown += (_, _) => _vm.CancelRemap();
    }

    /// <summary>Lets the host push a status message into the window (US-304).</summary>
    public void SetStatus(string message) => _vm.SetStatus(message);

    // ------------------------------------------------------------- Overlay build

    private void BuildOverlay()
    {
        foreach (var region in _layout.Regions)
        {
            double x = region.X * StageW;
            double y = region.Y * StageH;
            double w = region.Width * StageW;
            double h = region.Height * StageH;

            var highlight = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(region.Kind == RegionKind.Stick ? 999 : 6),
                BorderBrush = FaintOutline,
                BorderThickness = new Thickness(1),
                Background = Transparent,
                Cursor = Cursors.Hand,
                ToolTip = $"{region.DisplayLabel} — left-click to map, right-click to remap",
            };
            Canvas.SetLeft(highlight, x);
            Canvas.SetTop(highlight, y);

            var label = new TextBlock
            {
                Text = region.DisplayLabel,
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black, BlurRadius = 3, ShadowDepth = 0, Opacity = 0.9,
                },
            };
            Canvas.SetLeft(label, x + 2);
            Canvas.SetTop(label, y - 15);

            // Interactions.
            var capturedRegion = region;
            highlight.MouseLeftButtonDown += (_, e) => { e.Handled = true; OnRegionClicked(capturedRegion); };
            highlight.ContextMenu = BuildContextMenu(capturedRegion);

            OverlayCanvas.Children.Add(highlight);
            OverlayCanvas.Children.Add(label);

            Ellipse? crosshair = null;
            if (region.Kind == RegionKind.Stick)
            {
                crosshair = new Ellipse
                {
                    Width = 20,
                    Height = 20,
                    Fill = CrosshairBrush,
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed,
                };
                OverlayCanvas.Children.Add(crosshair);
            }

            _visuals[region.Id] = new RegionVisual(region, highlight, label, crosshair);
        }
    }

    private ContextMenu BuildContextMenu(LayoutRegion region)
    {
        var menu = new ContextMenu();

        if (region.Kind == RegionKind.Stick)
        {
            // A stick has two independently-remappable things: its axes and its click.
            var remapAxes = new MenuItem { Header = "Remap Stick Axes…" };
            remapAxes.Click += (_, _) => _vm.BeginRemap(region);

            var remapClick = new MenuItem { Header = "Remap Stick Click (L3/R3)…" };
            remapClick.Click += (_, _) => _vm.BeginRemapStickClick(region);

            menu.Items.Add(remapAxes);
            menu.Items.Add(remapClick);
        }
        else
        {
            var remap = new MenuItem { Header = "Remap…" };
            remap.Click += (_, _) => _vm.BeginRemap(region);
            menu.Items.Add(remap);
        }

        var unbind = new MenuItem { Header = "Unbind" };
        unbind.Click += (_, _) => _vm.Unbind(region);
        menu.Items.Add(unbind);
        return menu;
    }

    private void OnRegionClicked(LayoutRegion region)
    {
        // Focus the matching mapping row so the dropdown is one interaction away (US-203).
        GamepadButton target = region.Kind == RegionKind.Stick
            ? RemapProfile.Zones(region.Physical).FirstOrDefault(GamepadButton.None)
            : region.Button;

        var row = _vm.Bindings.FirstOrDefault(b => b.Button == target);
        if (row is not null)
        {
            BindingList.SelectedItem = row;
            BindingList.ScrollIntoView(row);
        }
    }

    // ------------------------------------------------------------- Per-frame render

    private void OnRender(object? sender, EventArgs e)
    {
        var state = _vm.Engine.Poller.CurrentState;
        _vm.OnFrame(state);
        UpdateOverlay(state);
    }

    private void UpdateOverlay(GamepadState state)
    {
        // Map physical values onto on-screen identities via the active translation.
        var translation = _vm.Engine.CurrentTranslation;
        Span<byte> onscreen = stackalloc byte[_valueCount];
        for (int i = 1; i < _valueCount; i++)
        {
            var os = translation[i];
            if (os == GamepadButton.None) continue;
            byte v = state.RawValues[i];
            if (v > onscreen[(int)os]) onscreen[(int)os] = v;
        }

        string? remapTarget = _vm.RemapTargetRegionId;
        string? flash = _vm.FlashRegionId;

        foreach (var visual in _visuals.Values)
        {
            var region = visual.Region;
            bool active;

            if (region.Kind == RegionKind.Stick)
            {
                active = false;
                foreach (var z in RemapProfile.Zones(region.Physical))
                {
                    if (onscreen[(int)z] > 0) { active = true; break; } // Span can't be captured by a lambda
                }
                // Also light up when the stick click (L3/R3) is pressed.
                var click = region.Physical == PhysicalControl.LeftStick ? GamepadButton.LeftStickButton
                          : region.Physical == PhysicalControl.RightStick ? GamepadButton.RightStickButton
                          : GamepadButton.None;
                if (click != GamepadButton.None && onscreen[(int)click] > 0) active = true;

                UpdateCrosshair(visual, region, state);
            }
            else
            {
                active = region.Button != GamepadButton.None && onscreen[(int)region.Button] > 0;
            }

            visual.Highlight.Background =
                region.Id == remapTarget ? RemapBlue :
                region.Id == flash ? FlashGreen :
                active ? NeonActive :
                Transparent;

            // Gray labels for unbound controls (US-209).
            var row = _vm.Bindings.FirstOrDefault(b => b.Button == region.Button);
            visual.Label.Opacity = (row is { IsUnbound: true }) ? 0.4 : 1.0;
        }
    }

    private void UpdateCrosshair(RegionVisual visual, LayoutRegion region, GamepadState state)
    {
        if (visual.Crosshair is null) return;

        var pos = region.Physical == PhysicalControl.LeftStick ? state.LeftStick : state.RightStick;
        if (pos.Magnitude <= 0f)
        {
            visual.Crosshair.Visibility = Visibility.Collapsed;
            return;
        }

        double cxCenter = (region.X + (region.Width / 2)) * StageW;
        double cyCenter = (region.Y + (region.Height / 2)) * StageH;
        double halfW = (region.Width * StageW) / 2;
        double halfH = (region.Height * StageH) / 2;

        double cx = cxCenter + (pos.X * halfW);
        double cy = cyCenter - (pos.Y * halfH); // screen Y is inverted vs stick Y

        Canvas.SetLeft(visual.Crosshair, cx - (visual.Crosshair.Width / 2));
        Canvas.SetTop(visual.Crosshair, cy - (visual.Crosshair.Height / 2));
        visual.Crosshair.Visibility = Visibility.Visible;
    }

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    /// <summary>Holds the visual elements for one region.</summary>
    private sealed record RegionVisual(LayoutRegion Region, Border Highlight, TextBlock Label, Ellipse? Crosshair);
}
