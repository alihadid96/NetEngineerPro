using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using NetEngineerPro.UI.Localization;

namespace NetEngineerPro.UI.Controls;

/// <summary>Small code-first builders used by the pages (consistent spacing, theme-aware brushes).</summary>
public static class Ui
{
    public static T Brush<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement { e.SetResourceReference(p, key); return e; }

    public static TextBlock Text(string s, double size = 13, bool bold = false, string brush = "Text", bool wrap = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Muted(string s) { var t = Text(s, 12, false, "TextMuted", true); return t; }

    public static TextBlock Bound(string path, double size = 13, bool bold = false, string brush = "Text", object? source = null, bool wrap = false)
    {
        var t = Text("", size, bold, brush, wrap);
        var b = new Binding(path) { Mode = BindingMode.OneWay };
        if (source != null) b.Source = source;
        t.SetBinding(TextBlock.TextProperty, b);
        return t;
    }

    public static TextBlock Icon(string glyph, double size = 16, string brush = "Text")
    {
        var t = Text(glyph, size, false, brush);
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return t;
    }

    public static Button Button(string text, ICommand? cmd, string? glyph = null, bool accent = false, object? parameter = null, string? tooltip = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) { var i = Icon(glyph, 14, accent ? "AccentText" : "Text"); i.Margin = new Thickness(0, 0, text.Length > 0 ? 6 : 0, 0); content.Children.Add(i); }
        if (text.Length > 0) content.Children.Add(Text(text, 13, accent, accent ? "AccentText" : "Text"));
        var b = new Button { Content = content, Command = cmd, CommandParameter = parameter, ToolTip = tooltip };
        if (accent) b.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        return b;
    }

    public static Button Button(string text, Action click, string? glyph = null, bool accent = false)
    {
        var b = Button(text, (ICommand?)null, glyph, accent);
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    public static StackPanel Col(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    public static Border Card(UIElement content, string? title = null, double? width = null)
    {
        var inner = new DockPanel();
        if (title != null) { var h = Text(title, 14, true); h.Margin = new Thickness(0, 0, 0, 10); DockPanel.SetDock(h, Dock.Top); inner.Children.Add(h); }
        inner.Children.Add(content);
        var b = new Border { Child = inner };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        if (width != null) b.Width = width.Value;
        return b;
    }

    public static Border Kpi(string label, string value, string tone = "Text", string? sub = null, double width = 168)
    {
        var s = new StackPanel();
        s.Children.Add(Text(label.ToUpperInvariant(), 10.5, false, "TextMuted"));
        var v = Text(value, 24, true, tone); v.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(v);
        if (sub != null) s.Children.Add(Text(sub, 11, false, "TextMuted"));
        var b = Card(s); b.Width = width; b.Padding = new Thickness(12, 10, 12, 10);
        return b;
    }

    public static Border Badge(string text, string brush, string fg = "AccentText")
    {
        var b = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, brush);
        b.Child = Text(text, 11, true, fg);
        return b;
    }

    public static FrameworkElement Labeled(string label, FrameworkElement control, double labelWidth = 150)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = Text(label, 13, false, "TextMuted"); g.Children.Add(l);
        System.Windows.Controls.Grid.SetColumn(control, 1); g.Children.Add(control);
        return g;
    }

    public static TextBox Input(string path, object source, double width = 260, string? placeholder = null)
    {
        var t = new TextBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = placeholder };
        t.SetBinding(TextBox.TextProperty, new Binding(path) { Source = source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        return t;
    }

    public static ComboBox Combo(IEnumerable items, string selectedPath, object source, double width = 220, string? display = null)
    {
        var c = new ComboBox { ItemsSource = items, Width = width, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 0) };
        if (display != null) c.DisplayMemberPath = display;
        c.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(selectedPath) { Source = source, Mode = BindingMode.TwoWay });
        return c;
    }

    public static CheckBox Check(string text, string path, object source)
    {
        var c = new CheckBox { Content = text };
        c.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(path) { Source = source, Mode = BindingMode.TwoWay });
        return c;
    }

    /// <summary>Read-only data grid with sortable text columns bound to row properties.</summary>
    public static DataGrid Grid(object itemsSource, params (string Header, string Path, double Width)[] columns)
    {
        var g = new DataGrid();
        if (itemsSource is string path) g.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(path));
        else g.ItemsSource = (IEnumerable)itemsSource;
        foreach (var (h, p, w) in columns)
        {
            var col = new DataGridTextColumn { Header = h, Binding = new Binding(p) { Mode = BindingMode.OneWay }, SortMemberPath = p };
            col.Width = w <= 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(w);
            if (p.EndsWith("Tone")) continue;
            g.Columns.Add(col);
        }
        return g;
    }

    /// <summary>Adds a colored status-dot column (text + color) for accessibility (never color alone).</summary>
    public static DataGridTemplateColumn StatusColumn(string header, string textPath, string brushKeyPath, double width = 130)
    {
        var f = new FrameworkElementFactory(typeof(StackPanel));
        f.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var dot = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        dot.SetValue(FrameworkElement.WidthProperty, 9.0); dot.SetValue(FrameworkElement.HeightProperty, 9.0);
        dot.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        dot.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding(brushKeyPath) { Converter = ResourceBrushConverter.Instance });
        f.AppendChild(dot);
        var t = new FrameworkElementFactory(typeof(TextBlock));
        t.SetBinding(TextBlock.TextProperty, new Binding(textPath));
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        f.AppendChild(t);
        return new DataGridTemplateColumn { Header = header, CellTemplate = new DataTemplate { VisualTree = f }, Width = new DataGridLength(width), SortMemberPath = textPath };
    }

    public static FrameworkElement PageHeader(string title, string? subtitle, params UIElement[] tools)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = false };
        var left = new StackPanel();
        left.Children.Add(Text(title, 22, true));
        if (subtitle != null) { var s = Muted(subtitle); s.MaxWidth = 900; left.Children.Add(s); }
        DockPanel.SetDock(left, Dock.Left); d.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var t in tools) right.Children.Add(t);
        DockPanel.SetDock(right, Dock.Right); d.Children.Add(right);
        return d;
    }

    public static FrameworkElement BusyBar(object vm)
    {
        var p = new ProgressBar { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 0, 0, 8) };
        p.SetBinding(UIElement.VisibilityProperty, new Binding("IsBusy") { Source = vm, Converter = new BooleanToVisibilityConverter() });
        return p;
    }

    public static string SeverityBrush(Core.Models.Severity s) => s switch
    {
        Core.Models.Severity.Critical or Core.Models.Severity.Major => "Error", Core.Models.Severity.Minor or Core.Models.Severity.Warning => "Warn", _ => "Info",
    };

    public static string StatusBrush(Core.Models.DeviceStatus s) => s switch
    {
        Core.Models.DeviceStatus.Online => "Ok", Core.Models.DeviceStatus.Unreachable or Core.Models.DeviceStatus.Offline => "Error",
        Core.Models.DeviceStatus.AuthFailed or Core.Models.DeviceStatus.MonitoringError or Core.Models.DeviceStatus.Stale => "Warn", _ => "PortUnknown",
    };

    public static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(20, 16, 8, 16) };

    public static string Ago(DateTime? utc)
    {
        if (utc == null) return "—";
        var d = DateTime.UtcNow - utc.Value;
        return d.TotalSeconds < 60 ? $"{(int)d.TotalSeconds}s ago" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} min ago" : d.TotalHours < 48 ? $"{(int)d.TotalHours} h ago" : utc.Value.ToLocalTime().ToString("g");
    }

    public static void Confirm(string message, Action yes, string title = "")
    {
        if (MessageBox.Show(message, title.Length > 0 ? title : Loc.T("confirm.title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) yes();
    }
}

/// <summary>Maps a resource key (e.g. "Ok", "Error") to the current theme brush.</summary>
public sealed class ResourceBrushConverter : IValueConverter
{
    public static readonly ResourceBrushConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is string key && Application.Current.TryFindResource(key) is Brush b ? b : Brushes.Gray;
    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
