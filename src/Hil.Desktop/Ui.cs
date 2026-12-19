using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Hil.Desktop;

/// <summary>
/// Shared look of the workspaces: ribbon with labelled command groups on top, docked panes with
/// header bars (navigator left, working area centre, properties right, messages bottom), as in the dSPACE tools.
/// </summary>
internal static class Ui
{
    public static readonly SolidColorBrush Accent = Brush("#0B5CAD");
    public static readonly SolidColorBrush AccentLight = Brush("#DCE8F5");
    public static readonly SolidColorBrush RibbonBackground = Brush("#F5F7FA");
    public static readonly SolidColorBrush PaneHeader = Brush("#E4EAF1");
    public static readonly SolidColorBrush Line = Brush("#C5CFDA");
    public static readonly SolidColorBrush Muted = Brush("#5B6775");
    public static readonly SolidColorBrush Pass = Brush("#1E7D32");
    public static readonly SolidColorBrush Fail = Brush("#C62828");
    public static readonly SolidColorBrush Warn = Brush("#B26A00");
    public static readonly SolidColorBrush Error = Brush("#8E24AA");
    public static readonly Brush[] Series = { Brush("#1565C0"), Brush("#EF6C00"), Brush("#2E7D32"), Brush("#6A1B9A") };
    public static readonly FontFamily Icons = new("Segoe MDL2 Assets");
    public static readonly FontFamily Mono = new("Consolas");

    public static SolidColorBrush Brush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public static string Num(double v, string format = "0.###") => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Large ribbon button with an icon glyph above its label.</summary>
    public static Button Command(string label, string glyph, Action action, string? tooltip = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 18, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = label, FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 84, Margin = new Thickness(0, 2, 0, 0) });
        var b = new Button
        {
            Content = panel, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(1), MinWidth = 54, MinHeight = 50,
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, ToolTip = tooltip ?? label, VerticalAlignment = VerticalAlignment.Top
        };
        b.Click += (_, _) => Safe(action);
        return b;
    }

    /// <summary>Small inline button.</summary>
    public static Button Small(string label, Action action, string? tooltip = null)
    {
        var b = new Button { Content = label, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(2), ToolTip = tooltip };
        b.Click += (_, _) => Safe(action);
        return b;
    }

    public static Action<string>? ErrorSink { get; set; }

    /// <summary>Runs a UI action; exceptions go to the message viewer instead of crashing the workbench.</summary>
    public static void Safe(Action action)
    {
        try { action(); }
        // A file that is not JSON raises JsonException or its reader subclass, usually with an inner
        // exception. A wrong file picked in an import dialog is an operator mistake, never a reason
        // to close the workbench.
        catch (Exception ex) when (App.CanOfferRecovery(ex) || ex is System.Text.Json.JsonException ||
            ((ex.GetType() == typeof(InvalidOperationException) || ex.GetType() == typeof(OverflowException)
               || ex.GetType() == typeof(System.Text.Json.JsonException) || ex.GetType() == typeof(System.IO.InvalidDataException)
               || ex.GetType() == typeof(KeyNotFoundException))
              && (ex.InnerException is null || App.CanOfferRecovery(ex.InnerException))))
        { ErrorSink?.Invoke("Error: " + ex.Message); }
    }

    /// <summary>A ribbon group: commands side by side with the group caption underneath.</summary>
    public static FrameworkElement Group(string caption, params UIElement[] items)
    {
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) commands.Children.Add(i);
        var stack = new StackPanel();
        stack.Children.Add(commands);
        stack.Children.Add(new TextBlock { Text = caption, FontSize = 10.5, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
        return new Border { Child = stack, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(4, 2, 6, 2), Margin = new Thickness(0, 0, 4, 0) };
    }

    public static Border Ribbon(params FrameworkElement[] groups)
    {
        var panel = new WrapPanel();
        foreach (var g in groups) panel.Children.Add(g);
        return new Border { Child = panel, Background = RibbonBackground, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 3, 4, 3) };
    }

    /// <summary>
    /// Office-style ribbon: a blue File tab (project commands shared by all tools) followed by the tool's own tabs,
    /// each holding labelled command groups — the layout used by ControlDesk, ConfigurationDesk and AutomationDesk.
    /// </summary>
    public static FrameworkElement RibbonTabs(Func<WorkbenchViewModel?> model, params (string Header, FrameworkElement[] Groups)[] tabs)
    {
        var tc = new TabControl { Background = RibbonBackground, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 1), Padding = new Thickness(3, 3, 3, 2) };
        var tabStyle = Application.Current?.TryFindResource("RibbonTabItem") as Style;
        var fileStyle = Application.Current?.TryFindResource("FileTabItem") as Style;
        var file = new WrapPanel();
        file.Children.Add(Group("Project",
            Command("New project", Glyph.New, () => model()?.NewProject.Execute(null)),
            Command("Open project", Glyph.Open, () => model()?.OpenProject.Execute(null)),
            Command("Save project", Glyph.Save, () => model()?.SaveProject.Execute(null)),
            Command("Save as", Glyph.Save, () => model()?.SaveProjectAs.Execute(null))));
        file.Children.Add(Group("Platform",
            Command("Start", Glyph.Play, () => model()?.Start.Execute(null)),
            Command("Stop", Glyph.Stop, () => model()?.Stop.Execute(null)),
            Command("Reset", Glyph.Reset, () => model()?.Reset.Execute(null))));
        tc.Items.Add(new TabItem { Header = "File", Content = file, Style = fileStyle });
        foreach (var (header, groups) in tabs)
        {
            var panel = new WrapPanel();
            foreach (var g in groups) panel.Children.Add(g);
            tc.Items.Add(new TabItem { Header = header, Content = panel, Style = tabStyle });
        }
        // The View tab is shared by all workspaces. Pane visibility is resolved when
        // the command is executed, after the workspace visual tree is actually loaded.
        var windowsButton = Command("Tool windows", Glyph.Settings, () => { });
        windowsButton.Name = "PaneWindowsButton";
        windowsButton.ToolTip = "Show or hide individual navigator, properties and editor panes";
        windowsButton.Click += (_, _) => Safe(() =>
        {
            var menu = new ContextMenu { PlacementTarget = windowsButton,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var panes = WorkspacePanes(tc);
            if (panes.Count == 0)
                menu.Items.Add(new MenuItem { Header = "No tool windows available", IsEnabled = false });
            foreach (var pane in panes)
            {
                var target = pane;
                var item = new MenuItem
                {
                    Header = PaneTitle(target),
                    IsCheckable = true,
                    IsChecked = target.Visibility == Visibility.Visible
                };
                item.Click += (_, _) => SetPaneVisible(target, item.IsChecked);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var show = new MenuItem { Header = "Show all tool windows" };
            show.Click += (_, _) => { foreach (var pane in WorkspacePanes(tc)) SetPaneVisible(pane, true); };
            menu.Items.Add(show);
            menu.IsOpen = true;
        });
        var showAll = Command("Show all panes", Glyph.Check, () =>
        {
            foreach (var pane in WorkspacePanes(tc)) pane.Visibility = Visibility.Visible;
        }, "Restore all hidden panes in the current workspace");
        showAll.Name = "PaneShowAllButton";
        var viewPanel = new WrapPanel();
        viewPanel.Children.Add(Group("Tool windows", windowsButton, showAll));
        tc.Items.Add(new TabItem { Header = "View", Content = viewPanel, Style = tabStyle });
        tc.SelectedIndex = tabs.Length > 0 ? 1 : 0;
        return tc;
    }

    /// <summary>Find managed panes in this ribbon's own workspace (not other open tools).</summary>
    static IReadOnlyList<Border> WorkspacePanes(DependencyObject ribbon)
    {
        DependencyObject root = ribbon;
        for (DependencyObject? parent = ribbon; parent != null;)
        {
            if (parent is UserControl) { root = parent; break; }
            parent = LogicalTreeHelper.GetParent(parent) ?? VisualTreeHelper.GetParent(parent);
        }
        var panes = new List<Border>();
        void Visit(DependencyObject current)
        {
            if (current is Border pane && pane.Tag is string marker &&
                marker.StartsWith("ToolPane:", StringComparison.Ordinal))
            {
                panes.Add(pane);
                return;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
                Visit(VisualTreeHelper.GetChild(current, i));
        }
        Visit(root);
        return panes;
    }

    static string PaneTitle(Border pane) =>
        pane.Tag is string name && name.StartsWith("ToolPane:", StringComparison.Ordinal)
            ? name["ToolPane:".Length..] : "Tool window";

    static bool TryPaneKey(Border pane, out string key)
    {
        for (DependencyObject? current = pane; current != null;)
        {
            if (current is UserControl workspace)
            {
                key = workspace.GetType().Name + "/" + PaneTitle(pane);
                return true;
            }
            current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
        }
        key = "";
        return false;
    }

    static void SetPaneVisible(Border pane, bool visible)
    {
        pane.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (TryPaneKey(pane, out var key)) ToolPaneLayoutStore.SetVisibility(key, visible);
    }

    /// <summary>
    /// A docked tool pane that can float into an owned window and return without rebuilding
    /// its controls or disconnecting the shared platform. Closing the floating window docks
    /// the same live content back in the original position.
    /// </summary>
    public static Border Pane(string title, UIElement content, UIElement? headerExtra = null)
    {
        var header = new DockPanel { Background = PaneHeader };
        var floatButton = new Button
        {
            Name = "PaneFloatButton", Content = "Float", FontSize = 11,
            ToolTip = "Open this pane in a floating window; close that window to dock it back",
            Margin = new Thickness(2), Padding = new Thickness(6, 1, 6, 1),
            MinWidth = 45
        };
        DockPanel.SetDock(floatButton, Dock.Right);
        header.Children.Add(floatButton);
        if (headerExtra != null)
        {
            DockPanel.SetDock(headerExtra, Dock.Right);
            header.Children.Add(headerExtra);
        }
        header.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 4, 8, 4)
        });

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(content);
        var pane = new Border
        {
            Child = dock, BorderBrush = Line, BorderThickness = new Thickness(1),
            Background = Brushes.White, Margin = new Thickness(2),
            Tag = "ToolPane:" + title
        };
        bool restoredLayout = false;
        pane.Loaded += (_, _) =>
        {
            if (restoredLayout || !TryPaneKey(pane, out var key)) return;
            restoredLayout = true;
            pane.Visibility = ToolPaneLayoutStore.Read(key).Visible ? Visibility.Visible : Visibility.Collapsed;
        };

        var hideButton = new Button
        {
            Name = "PaneHideButton", Content = "×", FontSize = 14,
            ToolTip = "Hide this pane (View → Tool windows to restore)",
            Margin = new Thickness(2), Padding = new Thickness(5, 0, 5, 0),
            MinWidth = 28
        };
        DockPanel.SetDock(hideButton, Dock.Right);
        header.Children.Insert(0, hideButton);

        const string dockDragFormat = "GlobalScalarPaneDock";
        Window? floating = null;
        DockPanel? floatingHost = null;
        Button? dockButton = null;

        void Restore()
        {
            if (floating == null) return;
            // WPF controls can have only one visual parent at a time.
            floatingHost?.Children.Remove(content);
            floating.Content = null;
            floatingHost = null;
            if (dockButton != null) dock.Children.Remove(dockButton);
            dock.Children.Add(content);
            dockButton = null;
            floating = null;
            floatButton.Content = "Float";
        }

        hideButton.Click += (_, _) =>
        {
            if (floating != null) floating.Close();
            SetPaneVisible(pane, false);
        };

        floatButton.Click += (_, _) => Safe(() =>
        {
            if (floating != null) { floating.Activate(); return; }
            dock.Children.Remove(content);
            dockButton = new Button
            {
                Content = "Pane is floating — click to dock it here",
                Margin = new Thickness(12), Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            dock.Children.Add(dockButton);

            // Docking target is the original live pane. Drag a floating pane's
            // blue handle onto it, or click the placeholder to dock directly.
            dockButton.AllowDrop = true;
            pane.AllowDrop = true;
            void DragDockOver(object? sender, DragEventArgs e)
            {
                bool valid = floating != null && e.Data.GetDataPresent(dockDragFormat)
                    && ReferenceEquals(e.Data.GetData(dockDragFormat), floating);
                e.Effects = valid ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            }
            void DragDockDrop(object? sender, DragEventArgs e)
            {
                bool valid = floating != null && e.Data.GetDataPresent(dockDragFormat)
                    && ReferenceEquals(e.Data.GetData(dockDragFormat), floating);
                if (valid)
                {
                    floating!.Close();
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                }
            }
            dockButton.DragOver += DragDockOver;
            dockButton.Drop += DragDockDrop;
            pane.DragOver += DragDockOver;
            pane.Drop += DragDockDrop;

            var owner = Window.GetWindow(pane);
            var window = new Window
            {
                Title = title + " — Global Scalar HIL Testing Setup",
                Tag = "GlobalScalarFloatingPane",
                Width = 780, Height = 530, MinWidth = 380, MinHeight = 250,
                Background = Brushes.White, DataContext = pane.DataContext,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
            };
            // An explicit grab handle keeps normal instrument selection and plot dragging
            // independent from docking gestures. The Dock button is keyboard accessible.
            var host = new DockPanel();
            var handleLabel = new TextBlock
            {
                Text = "⇄ Drag this bar onto the original pane to dock",
                Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 10, 0)
            };
            var dockNow = new Button
            {
                Name = "FloatingDockButton", Content = "Dock now",
                ToolTip = "Return this live tool pane to its original workspace",
                Margin = new Thickness(4), Padding = new Thickness(9, 3, 9, 3)
            };
            dockNow.Click += (_, _) => window.Close();
            var handle = new DockPanel
            {
                Name = "FloatingPaneDragHandle", Background = Accent, Height = 34,
                Cursor = Cursors.SizeAll
            };
            DockPanel.SetDock(dockNow, Dock.Right);
            handle.Children.Add(dockNow);
            handle.Children.Add(handleLabel);
            Point start = new();
            bool leftDown = false;
            handle.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject o &&
                    (o == dockNow || IsDescendantOf(o, dockNow))) return;
                start = e.GetPosition(handle);
                leftDown = true;
            };
            handle.PreviewMouseLeftButtonUp += (_, _) => leftDown = false;
            handle.PreviewMouseMove += (_, e) =>
            {
                if (!leftDown || e.LeftButton != MouseButtonState.Pressed) return;
                var now = e.GetPosition(handle);
                if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                leftDown = false;
                DragDrop.DoDragDrop(handle, new DataObject(dockDragFormat, window), DragDropEffects.Move);
            };
            DockPanel.SetDock(handle, Dock.Top);
            host.Children.Add(handle);
            host.Children.Add(content);
            floatingHost = host;
            window.Content = host;
            if (owner != null) window.Owner = owner;
            if (TryPaneKey(pane, out var restoreKey))
            {
                var saved = ToolPaneLayoutStore.Read(restoreKey);
                window.Width = Math.Clamp(saved.FloatWidth, 380, 4000);
                window.Height = Math.Clamp(saved.FloatHeight, 250, 3000);
                // Avoid opening permanently off-screen when monitors are disconnected.
                if (saved.FloatLeft is double x && saved.FloatTop is double y &&
                    double.IsFinite(x) && double.IsFinite(y) &&
                    x >= SystemParameters.VirtualScreenLeft - 80 &&
                    x <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80 &&
                    y >= SystemParameters.VirtualScreenTop - 50 &&
                    y <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50)
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = x;
                    window.Top = y;
                }
                window.Closed += (_, _) =>
                {
                    // RestoreBounds is only guaranteed for a minimized/maximized window.
                    // A normal floating pane must persist its current user-resized dimensions.
                    var bounds = window.WindowState == WindowState.Normal
                        ? new Rect(window.Left, window.Top, window.Width, window.Height)
                        : window.RestoreBounds;
                    ToolPaneLayoutStore.SetFloatingBounds(restoreKey,
                        bounds.Width, bounds.Height, bounds.Left, bounds.Top);
                };
            }
            floating = window;
            floatButton.Content = "Show";
            dockButton.Click += (_, _) => window.Close();
            window.Closed += (_, _) =>
            {
                dockButton.DragOver -= DragDockOver;
                dockButton.Drop -= DragDockDrop;
                pane.DragOver -= DragDockOver;
                pane.Drop -= DragDockDrop;
                Restore();
            };
            try { window.Show(); }
            catch { Restore(); throw; }
        });
        return pane;
    }

    static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? node = element; node != null;
             node = VisualTreeHelper.GetParent(node))
            if (node == ancestor) return true;
        return false;
    }

    public static TextBlock Label(string text, double size = 12, bool bold = false, Brush? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = color ?? Brushes.Black, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2, 4, 2)
    };

    public static DataGrid Table(bool readOnly = true)
    {
        return new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = readOnly, CanUserAddRows = false, CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = Brush("#E3E8EE"), SelectionMode = DataGridSelectionMode.Single, RowHeaderWidth = 0,
            BorderThickness = new Thickness(0), Background = Brushes.White, FontSize = 12
        };
    }

    public static DataGridTextColumn TextColumn(string header, string path, double width = double.NaN, bool readOnly = true)
    {
        var c = new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), IsReadOnly = readOnly };
        if (!double.IsNaN(width)) c.Width = new DataGridLength(width, DataGridLengthUnitType.Star);
        return c;
    }

    /// <summary>Three-column docked layout: left navigator, centre, right properties, each separated by splitters.</summary>
    public static Grid Columns(UIElement left, UIElement centre, UIElement? right, double leftWidth = 240, double rightWidth = 280)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftWidth), MinWidth = 140 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        if (right != null)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rightWidth), MinWidth = 160 });
        }
        Place(g, left, 0);
        Place(g, new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent }, 1);
        Place(g, centre, 2);
        if (right != null)
        {
            Place(g, new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent }, 3);
            Place(g, right, 4);
        }
        return g;
    }

    /// <summary>Two rows: main content above, a resizable bottom pane below.</summary>
    public static Grid Rows(UIElement top, UIElement bottom, double bottomHeight = 190)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(bottomHeight), MinHeight = 60 });
        Grid.SetRow(top, 0); g.Children.Add(top);
        var split = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
        Grid.SetRow(split, 1); g.Children.Add(split);
        Grid.SetRow(bottom, 2); g.Children.Add(bottom);
        return g;
    }

    static void Place(Grid g, UIElement e, int column) { Grid.SetColumn(e, column); g.Children.Add(e); }

    /// <summary>Workspace frame: ribbon on top, body below.</summary>
    public static DockPanel Workspace(FrameworkElement ribbon, UIElement body)
    {
        var d = new DockPanel { Background = Brush("#EEF2F6") };
        DockPanel.SetDock(ribbon, Dock.Top);
        d.Children.Add(ribbon);
        d.Children.Add(body);
        return d;
    }

    public static TextBox Field(string text = "", double width = 90) => new() { Text = text, Width = width, Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center };

    public static bool TryParse(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>Label/value grid used by property editors.</summary>
    public static Grid Form(params (string Label, UIElement Editor)[] rows)
    {
        var g = new Grid { Margin = new Thickness(4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < rows.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = rows[i].Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 3, 8, 3), Foreground = Muted };
            Grid.SetRow(l, i); g.Children.Add(l);
            if (rows[i].Editor is FrameworkElement fe) fe.Margin = new Thickness(2);
            Grid.SetRow(rows[i].Editor, i); Grid.SetColumn(rows[i].Editor, 1); g.Children.Add(rows[i].Editor);
        }
        return g;
    }

    public static string TempFile(string name) => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "GlobalScalarHIL", name);

    public static void EnsureDirectory(string file)
    {
        var dir = System.IO.Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
    }
}

/// <summary>Glyphs from the Segoe MDL2 Assets font (Windows 10/11).</summary>
internal static class Glyph
{
    public const string Play = "", Stop = "", Reset = "", Save = "", Open = "", New = "",
        Add = "", Delete = "", Record = "", Build = "", Check = "", Up = "", Down = "",
        Export = "", Report = "", Filter = "", Settings = "", Car = "", Copy = "",
        Download = "", Warning = "", Network = "", Chart = "", Lock = "", Pause = "", Clear = "";
}
