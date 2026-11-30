using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.UI.Localization;

namespace NetEngineerPro.UI.Controls;

public sealed class PortView
{
    public required Port Port { get; init; }
    public required PortAssessment Assessment { get; init; }
}

/// <summary>
/// Interactive front panel (spec §9). Uses a generic layout (odd ports top row, even bottom row, SFP cages grouped on the right,
/// one chassis per stack member) because no model-specific layout has been hardware-verified. Every state has a color AND a symbol.
/// </summary>
public sealed class FrontPanel : StackPanel
{
    public event Action<Port>? PortSelected;
    public Func<Port, ContextMenu>? MenuFactory { get; set; }
    Border? _selected;
    readonly List<Border> _buttons = new();

    public static string StateBrush(PortVisualState s) => s switch
    {
        PortVisualState.Connected => "PortConnected", PortVisualState.Disconnected => "PortDisconnected", PortVisualState.ConfirmedFault => "PortFault",
        PortVisualState.SuspectedFault => "PortSuspected", PortVisualState.HighErrors => "PortErrors", PortVisualState.AdminDisabled => "PortDisabled", _ => "PortUnknown",
    };

    public static string StateSymbol(PortVisualState s) => s switch
    {
        PortVisualState.Connected => "✓", PortVisualState.Disconnected => "–", PortVisualState.ConfirmedFault => "✕", PortVisualState.SuspectedFault => "!",
        PortVisualState.HighErrors => "≈", PortVisualState.AdminDisabled => "⊘", _ => "?",
    };

    public void Show(Device device, IReadOnlyList<PortView> ports)
    {
        Children.Clear(); _buttons.Clear(); _selected = null;
        var phys = ports.Where(p => p.Port.IsPhysical).ToList();
        if (phys.Count == 0) { Children.Add(Ui.Muted("No physical interfaces have been collected for this switch yet.")); return; }
        foreach (var unit in phys.GroupBy(p => p.Port.Unit).OrderBy(g => g.Key))
        {
            var chassis = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
            chassis.SetResourceReference(Border.BackgroundProperty, "Chassis");
            var body = new StackPanel();
            var title = Ui.Text($"{device.Hostname} · {device.Model}{(phys.Select(p => p.Port.Unit).Distinct().Count() > 1 ? $" · stack member {unit.Key}" : "")} · generic layout", 11, false, "ChassisText");
            title.Margin = new Thickness(0, 0, 0, 6);
            body.Children.Add(title);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var groups = new[]
            {
                unit.Where(p => p.Port.MediaType == PortMediaType.Management).ToList(),
                unit.Where(p => p.Port.MediaType is PortMediaType.Rj45 or PortMediaType.Combo or PortMediaType.Unknown).ToList(),
                unit.Where(p => p.Port.MediaType is PortMediaType.Sfp or PortMediaType.SfpPlus or PortMediaType.Sfp28 or PortMediaType.Qsfp or PortMediaType.Qsfp28 or PortMediaType.Stack).ToList(),
            };
            foreach (var g in groups.Where(g => g.Count > 0))
            {
                var ordered = g.OrderBy(p => p.Port.PortNumber).ThenBy(p => p.Port.IfIndex).ToList();
                var grid = new Grid { Margin = new Thickness(0, 0, 18, 0) };
                grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition());
                var cols = (ordered.Count + 1) / 2;
                for (var c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                for (var i = 0; i < ordered.Count; i++)
                {
                    var b = PortButton(ordered[i]);
                    Grid.SetColumn(b, i / 2); Grid.SetRow(b, ordered.Count == 1 ? 0 : i % 2);
                    grid.Children.Add(b);
                }
                row.Children.Add(grid);
            }
            body.Children.Add(row);
            chassis.Child = body;
            Children.Add(chassis);
        }
        Children.Add(Legend());
    }

    Border PortButton(PortView v)
    {
        var p = v.Port; var a = v.Assessment;
        var sfp = p.MediaType is not (PortMediaType.Rj45 or PortMediaType.Unknown or PortMediaType.Combo or PortMediaType.Management);
        var b = new Border { Width = sfp ? 44 : 38, Height = 34, Margin = new Thickness(2), CornerRadius = new CornerRadius(sfp ? 2 : 4), BorderThickness = new Thickness(2), Cursor = Cursors.Hand, Tag = p };
        b.SetResourceReference(Border.BackgroundProperty, StateBrush(a.VisualState));
        b.SetResourceReference(Border.BorderBrushProperty, "Chassis");
        var g = new Grid();
        var num = new TextBlock { Text = p.MediaType == PortMediaType.Management ? "MG" : p.PortNumber.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0), Foreground = Brushes.White };
        var sym = new TextBlock { Text = StateSymbol(a.VisualState), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1), Foreground = Brushes.White };
        g.Children.Add(num); g.Children.Add(sym);
        var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        void Ico(string glyph, string brush) { var t = Ui.Icon(glyph, 8.5, brush); icons.Children.Add(t); }
        if (a.Indicators.HasFlag(PortIndicators.Uplink)) Ico("", "Uplink");
        if (a.Indicators.HasFlag(PortIndicators.Poe)) Ico("", "Poe");
        if (a.Indicators.HasFlag(PortIndicators.Locked)) Ico("", "Text");
        if (a.Indicators.HasFlag(PortIndicators.Reserved)) Ico("", "Text");
        g.Children.Add(icons);
        if (a.Indicators.HasFlag(PortIndicators.Uplink)) { var bar = new Border { Height = 3, VerticalAlignment = VerticalAlignment.Top }; bar.SetResourceReference(Border.BackgroundProperty, "Uplink"); g.Children.Add(bar); }
        if (a.Indicators.HasFlag(PortIndicators.Poe)) { var bar = new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left }; bar.SetResourceReference(Border.BackgroundProperty, "Poe"); g.Children.Add(bar); }
        b.Child = g;
        _buttons.Add(b);
        b.ToolTip = Tooltip(v);
        ToolTipService.SetInitialShowDelay(b, 250);
        AutomationName(b, $"Port {p.Name}: {a.StatusLabel}");
        b.MouseLeftButtonUp += (_, _) => Select(b, p);
        b.MouseRightButtonUp += (_, e) =>
        {
            Select(b, p);
            if (MenuFactory != null) { var m = MenuFactory(p); m.PlacementTarget = b; m.IsOpen = true; }
            e.Handled = true;
        };
        return b;
    }

    static void AutomationName(UIElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

    void Select(Border b, Port p)
    {
        if (_selected != null) _selected.SetResourceReference(Border.BorderBrushProperty, "Chassis");
        _selected = b;
        b.SetResourceReference(Border.BorderBrushProperty, "Accent");
        PortSelected?.Invoke(p);
    }

    public void SelectByIfIndex(int ifIndex)
    {
        var b = _buttons.FirstOrDefault(x => x.Tag is Port p && p.IfIndex == ifIndex);
        if (b?.Tag is Port port) { Select(b, port); b.BringIntoView(); }
    }

    static object Tooltip(PortView v)
    {
        var p = v.Port; var a = v.Assessment;
        var s = new StackPanel { MaxWidth = 380 };
        s.Children.Add(Ui.Text($"{p.Name}  {(p.Alias.Length > 0 ? "— " + p.Alias : "")}", 13, true));
        s.Children.Add(Ui.Text($"{a.StatusLabel} · {p.AdminStatus}/{p.OperStatus}", 12, false, "TextMuted"));
        if (p.OperStatus == OperStatus.Up) s.Children.Add(Ui.Text($"{CounterMath.FormatSpeed(p.SpeedMbps)} {p.Duplex} · in {CounterMath.FormatBps(p.InBps)} / out {CounterMath.FormatBps(p.OutBps)}", 12));
        if (p.Mode != SwitchportMode.Unknown) s.Children.Add(Ui.Text(p.Mode == SwitchportMode.Trunk ? $"Trunk · native {p.NativeVlan}" : $"Access VLAN {p.AccessVlan}", 12));
        if (p.NeighborName.Length > 0) s.Children.Add(Ui.Text($"{p.NeighborProtocol}: {p.NeighborName} {p.NeighborPort}", 12));
        else if (p.EndpointCount > 0) s.Children.Add(Ui.Text($"{p.EndpointCount} MAC address(es)", 12));
        if (p.PoeStatus.Length > 0) s.Children.Add(Ui.Text($"PoE: {p.PoeStatus} {p.PoeClass}", 12));
        if (p.CrcPerMinute is > 0) s.Children.Add(Ui.Text($"CRC {p.CrcPerMinute:0.#}/min", 12, false, "Warn"));
        if (p.Reserved) s.Children.Add(Ui.Text($"Reserved: {p.ReservedFor}", 12));
        var prim = a.Primary;
        if (prim.Problem != ProblemType.Healthy) s.Children.Add(Ui.Text($"{Reporting.Labels.Problem(prim.Problem)} ({Reporting.Labels.Confidence(prim.Confidence)})", 12, true, Ui.SeverityBrush(prim.Severity), true));
        s.Children.Add(Ui.Text("Click for details · right-click for actions", 10.5, false, "TextMuted"));
        return s;
    }

    static UIElement Legend()
    {
        var w = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        void Item(string brush, string sym, string key)
        {
            var b = new Border { Width = 22, Height = 18, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 6, 0) };
            b.SetResourceReference(Border.BackgroundProperty, brush);
            b.Child = new TextBlock { Text = sym, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 6) };
            sp.Children.Add(b); sp.Children.Add(Ui.Text(Loc.T(key), 12));
            w.Children.Add(sp);
        }
        Item("PortConnected", "✓", "legend.connected"); Item("PortDisconnected", "–", "legend.disconnected"); Item("PortFault", "✕", "legend.fault");
        Item("PortSuspected", "!", "legend.suspected"); Item("PortErrors", "≈", "legend.errors"); Item("PortDisabled", "⊘", "legend.disabled");
        void Ind(string glyph, string brush, string key)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 6) };
            var i = Ui.Icon(glyph, 13, brush); i.Margin = new Thickness(0, 0, 6, 0); sp.Children.Add(i); sp.Children.Add(Ui.Text(Loc.T(key), 12)); w.Children.Add(sp);
        }
        Ind("", "Uplink", "legend.uplink"); Ind("", "Poe", "legend.poe"); Ind("", "Text", "legend.lock");
        return w;
    }
}
