using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// Automation workspace modelled on AutomationDesk: project tree of sequences with verdicts, block library,
/// graphical sequence builder, block property editor, results browser and HTML report generation.
/// Sequences run on a separate offline platform (deterministic, faster than real time), so the live
/// experiment is not disturbed.
/// </summary>
public sealed class AutomationView : UserControl, ISelfCheck
{
    WorkbenchViewModel? vm;
    readonly TreeView project = new() { BorderThickness = new Thickness(0) };
    readonly ListBox builder = new() { BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Ui.Brush("#F7F9FB") };
    readonly TextBlock sequenceTitle = Ui.Label("", 14, true);
    readonly TextBox aliasEditor = new() { AcceptsReturn = true, Height = 74, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBox sequenceName = Ui.Field(width: 220), sequenceDescription = new() { TextWrapping = TextWrapping.Wrap, Height = 44, AcceptsReturn = true };
    readonly ComboBox kind = new() { ItemsSource = Enum.GetValues<BlockKind>() };
    readonly ComboBox variable = new() { IsEditable = true };
    readonly ComboBox op = new() { ItemsSource = SequenceRunner.Operators };
    readonly ComboBox scenario = new() { IsEditable = true };
    readonly TextBox value = Ui.Field(), time = Ui.Field(), tolerance = Ui.Field(), text = Ui.Field(width: 220);
    // Evaluation library (#80): second value / window end / time limit / event condition.
    readonly TextBox value2 = Ui.Field(), time2 = Ui.Field(), limit = Ui.Field();
    readonly ComboBox variable2 = new() { IsEditable = true };
    readonly ComboBox op2 = new() { ItemsSource = SequenceRunner.Operators };
    // Report library (#80).
    readonly CheckBox reportSteps = new() { Content = "Step verdicts", IsChecked = true },
        reportEvidence = new() { Content = "Block evidence table", IsChecked = true },
        reportEvaluationPlots = new() { Content = "Evaluation plots", IsChecked = true },
        reportSignalPlots = new() { Content = "Signal plots per phase", IsChecked = true },
        reportFingerprint = new() { Content = "Setup fingerprint (run ID, SHA-256)", IsChecked = true };
    readonly DataGrid blockResults = Ui.Table();
    readonly DataGrid regression = Ui.Table();
    readonly TextBlock resultSummary = Ui.Label("No results yet", 12);
    readonly TabControl resultTabs = new();
    readonly DataGrid liveResults = Ui.Table();
    readonly TextBlock liveSummary = Ui.Label("No online run yet", 12);
    readonly CheckBox liveCapture = new() { Content = "Record in Measurement Data Pool during online run", IsChecked = true };
    SequenceResult? lastLiveResult;
    readonly CheckBox includeLiveBusManipulations = new()
    {
        Content = "Include live Bus Navigator manipulations",
        ToolTip = "Off by default. Turn on to include current signal overrides and disabled messages when executing. Changes invalidate evidence that used a different run setup.",
        Margin = new Thickness(4, 5, 4, 2)
    };
    readonly Dictionary<TestSequence, SequenceResult> results = new();
    TestSequence? current;
    readonly StackPanel builderFlowEnds = new();

    public AutomationView()
    {
        variable.Name = "AutomationVariableEditor"; op.Name = "AutomationOperatorEditor";
        value.Name = "AutomationValueEditor"; time.Name = "AutomationTimeEditor";
        var ribbon = Ui.RibbonTabs(() => vm,
            ("Home", new[]
            {
                Ui.Group("Execution",
                    Ui.Command("Execute offline", Glyph.Play, () => RunOfflineBatch(false), "Execute selected sequence on an isolated background platform"),
                    Ui.Command("Run on platform", Glyph.Play, RunLive, "Execute on the shared virtual platform; explicit scenario download required"),
                    Ui.Command("Abort", Glyph.Stop, () => vm?.AbortLiveAutomation()),
                    Ui.Command("Execute all", Glyph.Play, () => RunOfflineBatch(true)),
                    Ui.Command("Regression suite", Glyph.Check, () => { vm?.RunRegression(); resultTabs.SelectedIndex = 1; }, "Run the built-in model regression tests")),
                Ui.Group("Report",
                    Ui.Command("Generate report", Glyph.Report, ReportDialog),
                    Ui.Command("PDF report", Glyph.Report, PdfReportDialog, "Write the report as PDF with the report options from the Properties pane"),
                    Ui.Command("Online run report", Glyph.Report, ExportLiveReport),
                    Ui.Command("Regression CSV", Glyph.Export, () => vm?.Export.Execute(null)))
            }),
            ("Project", new[]
            {
                Ui.Group("Sequences",
                    Ui.Command("New sequence", Glyph.New, NewSequence),
                    Ui.Command("Duplicate", Glyph.Copy, Duplicate),
                    Ui.Command("Delete", Glyph.Delete, DeleteSequence)),
                Ui.Group("Exchange",
                    Ui.Command("Import", Glyph.Open, Import),
                    Ui.Command("Export", Glyph.Save, Export)),
                Ui.Group("Templates",
                    Ui.Command("New from template", Glyph.New, () => NewFromTemplate(0), "Setup / Stimulus / Evaluation / Cleanup test (Cleanup always runs)"),
                    Ui.Command("Evaluation example", Glyph.New, () => NewFromTemplate(1), "Lead vehicle brakes: band, reference, event delay, rise time and settling"),
                    Ui.Command("AEB regression example", Glyph.New, NewAebReferenceRegression, "Create 20/40/50 km/h stationary-target scenarios and 500 ms radar CAN loss; trace-based checks, not a UDS DTC test"),
                    Ui.Command("Controlled AEB lab", Glyph.New, () => NewControlledAebLab(), "Create three measured trigger-positive virtual exercises; synthetic lead-speed step, not physical braking or safety qualification"),
                    Ui.Command("Practical ECU labs", Glyph.New, () => NewPracticalEcuLabs(), "Add six independent educational ECU test recipes with scenario fixtures and recorded evidence"))
            }),
            ("Sequence", new[]
            {
                Ui.Group("Blocks",
                    Ui.Command("Move up", Glyph.Up, () => Move(-1)),
                    Ui.Command("Move down", Glyph.Down, () => Move(1)),
                    Ui.Command("Delete block", Glyph.Delete, RemoveBlock)),
                Ui.Group("Test steps",
                    Ui.Command("Export step", Glyph.Save, ExportStep, "Save the test step containing the selected block as its own file"),
                    Ui.Command("Import step", Glyph.Open, ImportStep, "Insert a test step file after the selected block"))
            }));

        // Library: one button per block type (click adds after the selected block).
        var library = new StackPanel();
        library.Children.Add(Ui.Label("Main library", 11, true, Ui.Muted));
        foreach (var k in new[] { BlockKind.Comment, BlockKind.Wait, BlockKind.Log })
            library.Children.Add(LibraryButton(k));
        library.Children.Add(Ui.Label("Control flow", 11, true, Ui.Muted));
        foreach (var k in new[] { BlockKind.If, BlockKind.Else, BlockKind.Loop })
            library.Children.Add(LibraryButton(k));
        library.Children.Add(Ui.Label("Platform access (XIL MAPort)", 11, true, Ui.Muted));
        foreach (var k in new[] { BlockKind.Write, BlockKind.Ramp, BlockKind.Waveform, BlockKind.WaitUntil })
            library.Children.Add(LibraryButton(k));
        library.Children.Add(Ui.Label("Electrical errors (virtual EES)", 11, true, Ui.Muted));
        library.Children.Add(LibraryButton(BlockKind.SetPinFault));
        library.Children.Add(Ui.Label("Evaluation", 11, true, Ui.Muted));
        foreach (var k in new[] { BlockKind.Check, BlockKind.CheckWhile })
            library.Children.Add(LibraryButton(k));
        library.Children.Add(Ui.Label("Evaluation library (recorded signals)", 11, true, Ui.Muted));
        foreach (var k in new[] { BlockKind.EvaluateBand, BlockKind.EvaluateReference, BlockKind.EvaluateEventWithin, BlockKind.EvaluateRiseTime, BlockKind.EvaluateSettling })
            library.Children.Add(LibraryButton(k));
        library.Children.Add(Ui.Label("Test framework", 11, true, Ui.Muted));
        library.Children.Add(LibraryButton(BlockKind.Step));
        library.Children.Add(Ui.Label("Model (ModelDesk)", 11, true, Ui.Muted));
        library.Children.Add(LibraryButton(BlockKind.LoadScenario));
        var left = Ui.Rows(Ui.Pane("Project Manager", project), Ui.Pane("Library Browser", new ScrollViewer { Content = library }), 250);

        builder.SelectionChanged += (_, _) => ShowBlock();
        project.SelectedItemChanged += (_, _) => { if (project.SelectedItem is TreeViewItem { Tag: TestSequence s }) Open(s); };
        var builderHeader = new StackPanel();
        builderHeader.Children.Add(sequenceTitle);
        builderHeader.Children.Add(Ui.Form(("Name", sequenceName), ("Description", sequenceDescription)));
        builderHeader.Children.Add(Ui.Small("Apply name/description", ApplySequenceHeader));
        builderHeader.Children.Add(Ui.Small("Triggered capture…", EditTriggeredCapture));
        builderHeader.Children.Add(includeLiveBusManipulations);
        builderHeader.Children.Add(liveCapture);
        includeLiveBusManipulations.Checked += (_, _) => { if (vm is not null) RefreshVerdicts(); };
        includeLiveBusManipulations.Unchecked += (_, _) => { if (vm is not null) RefreshVerdicts(); };
        var centre = new DockPanel();
        DockPanel.SetDock(builderHeader, Dock.Top);
        centre.Children.Add(builderHeader);
        var start = new TextBlock { Text = "▶ Start · Serial", Foreground = Ui.Muted, Margin = new Thickness(26, 4, 0, 0), FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(start, Dock.Top);
        centre.Children.Add(start);
        DockPanel.SetDock(builderFlowEnds, Dock.Bottom);
        centre.Children.Add(builderFlowEnds);
        centre.Children.Add(builder);

        var props = new StackPanel();
        props.Children.Add(Ui.Form(("Block", kind), ("Variable", variable), ("Operator", op), ("Value", value), ("Tolerance (±)", tolerance),
            ("Time / timeout [s]", time), ("Scenario", scenario), ("Text / waveform", text)));
        props.Children.Add(Ui.Form(("Value 2 / upper / rel. %", value2), ("Time 2 / window end [s]", time2), ("Limit [s]", limit),
            ("Variable 2 (event)", variable2), ("Operator 2", op2)));
        props.Children.Add(Ui.Small("Apply block properties", ApplyBlock));
        props.Children.Add(Ui.Label("Electrical fault: select IO/.../Fault or alias; Value 0=clear, 1=open, 2=ground, 3=supply. Wait before checking the model. Online faults persist until clear or reset; software only.", 11, color: Ui.Muted));
        props.Children.Add(Ui.Label("Waveform uses Time and Text: step: 0=40; 1=60; 2=50 (hold), linear: 0=40; 2=60, or sine: 50; 10; 1 (offset; amplitude; period). Times use 20 ms increments.", 11, color: Ui.Muted));
        props.Children.Add(Ui.Label("Write: Variable := Value. Wait: Time. Wait until: condition with timeout. Check: condition now. " +
            "Check while: condition held for Time. Load scenario: downloads and resets the offline platform.", 11, color: Ui.Muted));

        props.Children.Add(Ui.Label("Evaluation library: blocks evaluate the signals recorded since the last Load scenario (phase time), or since the current innermost loop iteration starts (iteration time). " +
            "Window = Time … Time 2 (0 = until now); add a Wait first. Band: Value … Value 2. Reference: Text = linear: 0=100; 30=100, step: …, " +
            "or variable: Group/Name; Tolerance abs, Value 2 rel. %. Rise time / settling: final Value (settling band = Tolerance), Limit = max time. " +
            "Event: after Variable Operator Value, Variable 2 Operator 2 Value 2 within Limit. Step: Text = step name; a step named Cleanup always runs.", 11, color: Ui.Muted));
        props.Children.Add(Ui.Label("Report library", 12, true));
        foreach (var option in new[] { reportSteps, reportEvidence, reportEvaluationPlots, reportSignalPlots, reportFingerprint })
            props.Children.Add(option);
        props.Children.Add(Ui.Label("Project variable aliases", 12, true));
        props.Children.Add(Ui.Label("One Name=Variable/Path per line. Use $Name in a block. Names are case-sensitive; aliases cannot point to aliases.", 11, color: Ui.Muted));
        props.Children.Add(aliasEditor);
        props.Children.Add(Ui.Small("Apply project aliases", ApplyAliases));

        blockResults.Columns.Add(Ui.TextColumn("#", nameof(BlockResult.Number), 0.3));
        blockResults.Columns.Add(Ui.TextColumn("Phase", nameof(BlockResult.Phase), 0.45));
        blockResults.Columns.Add(Ui.TextColumn("Step", nameof(BlockResult.Step), 0.7));
        blockResults.Columns.Add(Ui.TextColumn("Block", nameof(BlockResult.Block), 2.2));
        blockResults.Columns.Add(Ui.TextColumn("Verdict", nameof(BlockResult.Verdict), 0.6));
        blockResults.Columns.Add(Ui.TextColumn("t [s]", nameof(BlockResult.Time), 0.5));
        blockResults.Columns.Add(Ui.TextColumn("Evidence", nameof(BlockResult.Evidence), 2.6));
        blockResults.LoadingRow += (_, e) => e.Row.Foreground = e.Row.Item is BlockResult r ? VerdictBrush(r.Verdict) : Brushes.Black;
        regression.Columns.Add(Ui.TextColumn("ID", nameof(TestResult.Id), 0.8));
        regression.Columns.Add(Ui.TextColumn("Test", nameof(TestResult.Name), 2.5));
        regression.Columns.Add(new DataGridCheckBoxColumn { Header = "Passed", Binding = new System.Windows.Data.Binding(nameof(TestResult.Passed)), Width = new DataGridLength(0.4, DataGridLengthUnitType.Star) });
        regression.Columns.Add(Ui.TextColumn("Evidence", nameof(TestResult.Evidence), 2.5));
        var sequenceResultPanel = new DockPanel();
        DockPanel.SetDock(resultSummary, Dock.Top);
        sequenceResultPanel.Children.Add(resultSummary);
        sequenceResultPanel.Children.Add(blockResults);
        resultTabs.Items.Add(new TabItem { Header = "Sequence results", Content = sequenceResultPanel });
        resultTabs.Items.Add(new TabItem { Header = "Model regression suite", Content = regression });
        liveResults.Columns.Add(Ui.TextColumn("#", nameof(BlockResult.Number), .3));
        liveResults.Columns.Add(Ui.TextColumn("Block", nameof(BlockResult.Block), 2));
        liveResults.Columns.Add(Ui.TextColumn("Verdict", nameof(BlockResult.Verdict), .7));
        liveResults.Columns.Add(Ui.TextColumn("t [s]", nameof(BlockResult.Time), .6));
        liveResults.Columns.Add(Ui.TextColumn("Evidence", nameof(BlockResult.Evidence), 2.5));
        var livePanel = new DockPanel();
        DockPanel.SetDock(liveSummary, Dock.Top);
        livePanel.Children.Add(liveSummary);
        livePanel.Children.Add(liveResults);
        resultTabs.Items.Add(new TabItem { Header = "Online run evidence", Content = livePanel });

        var top = Ui.Columns(left, Ui.Pane("Sequence Builder", centre), Ui.Pane("Properties", new ScrollViewer { Content = props }), 250, 300);
        Content = Ui.Workspace(ribbon, Ui.Rows(top, Ui.Pane("Result Browser", resultTabs), 230));
        Loaded += (_, _) => Attach();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible || vm is null) return;
            RefreshScenarios();
            RefreshVerdicts();
        };
    }

    Button LibraryButton(BlockKind k)
    {
        var b = Ui.Small("+ " + Pretty(k), () => AddBlock(k), "Add after the selected block");
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        return b;
    }

    static string Pretty(BlockKind k) => k switch
    {
        BlockKind.WaitUntil => "Wait until", BlockKind.CheckWhile => "Check while", BlockKind.LoadScenario => "Load scenario",
        BlockKind.EndIf => "End if", BlockKind.EndLoop => "End loop", BlockKind.Ramp => "Ramp (stimulus)", BlockKind.SetPinFault => "Set / clear pin fault",
        BlockKind.Step => "Step", BlockKind.EvaluateBand => "Eval: band", BlockKind.EvaluateReference => "Eval: reference",
        BlockKind.EvaluateRiseTime => "Eval: rise time", BlockKind.EvaluateSettling => "Eval: settling", BlockKind.EvaluateEventWithin => "Eval: event delay",
        _ => k.ToString()
    };

    void Attach()
    {
        if (vm == null && DataContext is WorkbenchViewModel model)
        {
            vm = model;
            regression.ItemsSource = vm.Results;
            vm.ProjectLoaded += OnProjectLoaded;
            vm.VariablesChanged += RefreshVerdicts;
            vm.ScenarioAdded += _ => { scenario.ItemsSource = vm.Project.Scenarios.Select(s => s.Name).ToList(); };
            RefreshAliasEditor();
            FillProject();
        }
        RefreshScenarios();
        RefreshVerdicts();
    }

    void OnProjectLoaded()
    {
        RefreshAliasEditor();
        results.Clear();
        includeLiveBusManipulations.IsChecked = false;
        blockResults.ItemsSource = null;
        resultSummary.Text = "No results yet";
        resultSummary.Foreground = Ui.Muted;
        resultTabs.SelectedIndex = 0;
        RefreshScenarios();
        FillProject();
    }

    void RefreshScenarios()
    {
        if (vm != null) scenario.ItemsSource = vm.Project.Scenarios.Select(s => s.Name).ToList();
    }

    void FillProject(TestSequence? select = null)
    {
        project.Items.Clear();
        var root = new TreeViewItem { Header = $"Project: {vm!.Project.Name}", IsExpanded = true };
        var folder = new TreeViewItem { Header = "Sequences", IsExpanded = true };
        string setup = CurrentSetup();
        foreach (var s in vm.Project.Sequences)
        {
            var item = new TreeViewItem { Tag = s };
            SetTreeVerdict(item, s, setup);
            folder.Items.Add(item);
            if (s == (select ?? current)) item.IsSelected = true;
        }
        root.Items.Add(folder);
        project.Items.Add(root);
        if (current is null || !vm.Project.Sequences.Contains(current)) Open(select ?? vm.Project.Sequences.FirstOrDefault());
    }

    void Open(TestSequence? s)
    {
        current = s;
        sequenceTitle.Text = s is null ? "No sequence" : s.Name;
        sequenceName.Text = s?.Name ?? ""; sequenceDescription.Text = s?.Description ?? "";
        RenderBlocks(0);
        ShowCurrentVerdict(CurrentSetup());
    }

    void RefreshAliasEditor()
    {
        if (vm is null) return;
        var aliases = AutomationVariableAliases.Snapshot(vm.Project.AutomationAliases);
        string selected = variable.Text;
        aliasEditor.Text = string.Join(Environment.NewLine, aliases.Select(x => x.Key + "=" + x.Value));
        variable.ItemsSource = vm.Bench.Variables.All.Select(v => v.Path).Concat(aliases.Select(x => "$" + x.Key)).ToList();
        variable.Text = selected;
        string selected2 = variable2.Text;
        variable2.ItemsSource = variable.ItemsSource;
        variable2.Text = selected2;
    }

    void ApplyAliases()
    {
        if (vm is null) return;
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in aliasEditor.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2) throw new ArgumentException($"Expected Name=Variable/Path on line '{line}'.");
            if (!aliases.TryAdd(pair[0], pair[1])) throw new ArgumentException($"Duplicate Automation alias '{pair[0]}'.");
        }
        if (AutomationVariableAliases.Validate(aliases, vm.Bench.Variables) is { } problem) throw new ArgumentException(problem);
        vm.Project.AutomationAliases = aliases;
        RefreshAliasEditor();
        RefreshVerdicts();
        vm.Log($"Applied {aliases.Count} project Automation variable aliases.");
    }

    string CurrentSetup() => !vm!.IsApplicationCurrent ? "application-not-current" : AutomationRunEvidence.SetupFingerprint(vm.Project.Scenarios,
        vm.Bench.Model.Parameters, vm.Bench.Bus, vm.Bench.Scenario, includeLiveBusManipulations.IsChecked == true, vm.Project.AutomationAliases, vm.Bench.CalculatedVariables);

    SequenceResult? CurrentResult(TestSequence sequence, string setup) =>
        results.TryGetValue(sequence, out var run) && run.Evidence?.Matches(sequence, setup) == true &&
        run.ApplicationBuildSha256 == vm!.LoadedApplicationBuildSha256 ? run : null;

    void SetTreeVerdict(TreeViewItem item, TestSequence sequence, string setup)
    {
        var run = CurrentResult(sequence, setup);
        var mark = run?.Verdict switch { Verdict.Passed => "✔ ", Verdict.Failed => "✘ ", Verdict.Error => "⚠ ",
            Verdict.Info => "• ", _ => results.ContainsKey(sequence) ? "↻ " : "○ " };
        item.Header = mark + sequence.Name;
        item.Foreground = run is null ? Brushes.Black : VerdictBrush(run.Verdict);
    }

    void ShowCurrentVerdict(string setup)
    {
        if (current != null && CurrentResult(current, setup) is { } run) { ShowResult(run); return; }
        blockResults.ItemsSource = null;
        resultSummary.Foreground = Ui.Muted;
        resultSummary.Text = current != null && results.ContainsKey(current)
            ? "Sequence or setup changed. Execute again for a current verdict."
            : "No run for the selected sequence.";
    }

    void RefreshVerdicts()
    {
        string setup = CurrentSetup();
        if (project.Items.Count > 0 && project.Items[0] is TreeViewItem root &&
                root.Items.Count > 0 && root.Items[0] is TreeViewItem folder)
            foreach (var item in folder.Items.OfType<TreeViewItem>())
                if (item.Tag is TestSequence sequence) SetTreeVerdict(item, sequence, setup);
        ShowCurrentVerdict(setup);
    }

    /// <summary>Draws the sequence as a vertical flow of blocks inside a Serial container, from Start to End.</summary>
    void RenderBlocks(int select)
    {
        builder.Items.Clear();
        builderFlowEnds.Children.Clear();
        if (current is null) return;
        var depths = SequenceRunner.Depths(current.Blocks);
        var structure = SequenceRunner.Structure(current.Blocks).Error;
        for (int i = 0; i < current.Blocks.Count; i++)
        {
            var b = current.Blocks[i];
            var row = new DockPanel { Margin = new Thickness(depths[i] * 28, 0, 0, 0) };
            var number = new TextBlock { Text = (i + 1).ToString(), Width = 22, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center };
            var tag = new Border { Background = KindBrush(b.Kind), CornerRadius = new CornerRadius(3, 0, 0, 3), Padding = new Thickness(6, 4, 6, 4), Width = 96,
                Child = new TextBlock { Text = Pretty(b.Kind), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold } };
            var desc = new TextBlock { Text = b.Describe(), Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var card = new Border { BorderBrush = KindBrush(b.Kind), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Background = Brushes.White, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
            var inner = new DockPanel(); inner.Children.Add(tag); inner.Children.Add(desc); card.Child = inner;
            var connector = new StackPanel();
            connector.Children.Add(new Border { Width = 2, Height = 10, Background = Ui.Muted, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(68, 0, 0, 0) });
            connector.Children.Add(card);
            row.Children.Add(number); row.Children.Add(connector);
            builder.Items.Add(row);
        }
        builder.SelectedIndex = Math.Min(select, builder.Items.Count - 1);
        builderFlowEnds.Children.Add(new TextBlock { Text = current.Blocks.Count == 0 ? "Empty sequence — add blocks from the Library Browser" : $"■ End of Serial ({current.Blocks.Count} blocks)", Foreground = Ui.Muted, Margin = new Thickness(26, 4, 0, 4) });
        if (structure is { } e)
            builderFlowEnds.Children.Add(new TextBlock { Text = $"⚠ Block {e.Index + 1}: {e.Message}", Foreground = Ui.Fail, Margin = new Thickness(26, 0, 0, 4) });
    }

    static Brush KindBrush(BlockKind k) => k switch
    {
        BlockKind.Check or BlockKind.CheckWhile => Ui.Brush("#2E7D32"),
        BlockKind.Write or BlockKind.WaitUntil => Ui.Brush("#1565C0"),
        BlockKind.LoadScenario => Ui.Brush("#6A1B9A"),
        BlockKind.If or BlockKind.Else or BlockKind.EndIf or BlockKind.Loop or BlockKind.EndLoop => Ui.Brush("#B26A00"),
        BlockKind.Ramp => Ui.Brush("#00838F"),
        BlockKind.Comment => Ui.Brush("#78909C"),
        BlockKind.Step => Ui.Brush("#263238"),
        BlockKind.EvaluateBand or BlockKind.EvaluateReference or BlockKind.EvaluateRiseTime or BlockKind.EvaluateSettling or BlockKind.EvaluateEventWithin => Ui.Brush("#1B5E20"),
        _ => Ui.Brush("#455A64")
    };

    static Brush VerdictBrush(Verdict v) => v switch { Verdict.Passed => Ui.Pass, Verdict.Failed => Ui.Fail, Verdict.Error => Ui.Error, _ => Brushes.Black };

    void ShowBlock()
    {
        if (current is null || builder.SelectedIndex < 0 || builder.SelectedIndex >= current.Blocks.Count) return;
        var b = current.Blocks[builder.SelectedIndex];
        kind.SelectedItem = b.Kind; variable.Text = b.Variable; op.SelectedItem = b.Operator;
        value.Text = Ui.Num(b.Value, "G17"); time.Text = Ui.Num(b.Time, "G17"); tolerance.Text = Ui.Num(b.Tolerance, "G17");
        scenario.Text = b.Kind == BlockKind.LoadScenario ? b.Text : ""; text.Text = b.Kind == BlockKind.LoadScenario ? "" : b.Text;
        value2.Text = Ui.Num(b.Value2, "G17"); time2.Text = Ui.Num(b.Time2, "G17"); limit.Text = Ui.Num(b.Limit, "G17");
        variable2.Text = b.Variable2 ?? ""; op2.SelectedItem = b.Operator2;
    }

    void ApplyBlock()
    {
        if (current is null || builder.SelectedIndex < 0) return;
        double Read(TextBox box, string label) => Ui.TryParse(box.Text.Length == 0 ? "0" : box.Text, out var v) ? v : throw new FormatException($"{label}: enter a number.");
        var k = (BlockKind)(kind.SelectedItem ?? BlockKind.Comment);
        var b = new TestBlock
        {
            Kind = k, Variable = variable.Text.Trim(), Operator = op.SelectedItem as string ?? "==",
            Value = Read(value, "Value"), Time = Read(time, "Time"), Tolerance = Read(tolerance, "Tolerance"),
            Text = k == BlockKind.LoadScenario ? scenario.Text.Trim() : k == BlockKind.Step ? text.Text.Trim() : text.Text
        };
        if (b.IsEvaluation)
        {
            // Unused evaluation fields stay at their defaults so ordinary blocks keep their JSON and fingerprint.
            b.Value2 = Read(value2, "Value 2"); b.Time2 = Read(time2, "Time 2"); b.Limit = Read(limit, "Limit");
            if (k == BlockKind.EvaluateEventWithin)
            {
                b.Variable2 = variable2.Text.Trim();
                b.Operator2 = op2.SelectedItem as string;
            }
        }
        if (SequenceRunner.ValidateBlock(b, vm!.Bench.Variables, vm.Project.Scenarios, vm.Project.AutomationAliases) is { } problem)
            throw new ArgumentException(problem);
        int i = builder.SelectedIndex;
        current.Blocks[i] = b;
        RenderBlocks(i);
        RefreshVerdicts();
        vm!.Log($"{current.Name}: block {i + 1} = {b.Describe()}");
    }

    void AddBlock(BlockKind k)
    {
        if (current is null) return;
        var b = new TestBlock { Kind = k, Operator = ">=", Time = k is BlockKind.Wait or BlockKind.WaitUntil or BlockKind.CheckWhile or BlockKind.Ramp ? 5 : 0 };
        if (k is BlockKind.Write) { b.Variable = "Environment/LeadSpeed"; b.Value = 30; }
        if (k is BlockKind.WaitUntil or BlockKind.Check or BlockKind.CheckWhile or BlockKind.Log or BlockKind.If) { b.Variable = "Environment/Gap"; b.Value = 5; }
        if (k is BlockKind.Loop) b.Value = 3;
        if (k == BlockKind.SetPinFault) { b.Variable = "IO/AI1/Fault"; b.Value = 1; }
        if (k == BlockKind.Waveform) { b.Variable = "ACC/SetSpeed"; b.Time = 2; b.Text = "step: 0=40; 1=60; 2=50"; }
        if (k is BlockKind.Ramp) { b.Variable = "Environment/LeadSpeed"; b.Value = 30; }
        if (k is BlockKind.LoadScenario) b.Text = vm!.Project.Scenarios[0].Name;
        if (k is BlockKind.Comment) b.Text = "Describe the test step";
        if (k is BlockKind.Step)
            b.Text = new[] { "Setup", "Stimulus", "Evaluation", "Cleanup" }.FirstOrDefault(n => !current.Blocks.Any(x => x.Kind == BlockKind.Step && x.Text == n))
                ?? $"Step {current.Blocks.Count(x => x.Kind == BlockKind.Step) + 1}";
        if (k is BlockKind.EvaluateBand) { b.Variable = "Environment/Gap"; b.Value = 5; b.Value2 = 1000; }
        if (k is BlockKind.EvaluateReference) { b.Variable = "Plant/EgoSpeed"; b.Text = "linear: 0=100; 10=100"; b.Tolerance = 2; }
        if (k is BlockKind.EvaluateRiseTime) { b.Variable = "Plant/EgoSpeed"; b.Value = 80; b.Limit = 10; }
        if (k is BlockKind.EvaluateSettling) { b.Variable = "Plant/EgoSpeed"; b.Value = 80; b.Tolerance = 2; b.Limit = 15; }
        if (k is BlockKind.EvaluateEventWithin)
        {
            b.Variable = "Environment/LeadSpeed"; b.Operator = "<"; b.Value = 95;
            b.Variable2 = "ACC/AccelRequest"; b.Operator2 = "<"; b.Value2 = -0.5; b.Limit = 1.5;
        }
        int at = builder.SelectedIndex < 0 ? current.Blocks.Count : builder.SelectedIndex + 1;
        current.Blocks.Insert(at, b);
        // Containers are inserted with their closing block, as in AutomationDesk.
        if (k == BlockKind.If) current.Blocks.Insert(at + 1, new TestBlock { Kind = BlockKind.EndIf });
        if (k == BlockKind.Loop) current.Blocks.Insert(at + 1, new TestBlock { Kind = BlockKind.EndLoop });
        RenderBlocks(at);
        RefreshVerdicts();
    }

    void RemoveBlock()
    {
        if (current is null || builder.SelectedIndex < 0) return;
        int i = builder.SelectedIndex;
        current.Blocks.RemoveAt(i);
        RenderBlocks(Math.Max(0, i - 1));
        RefreshVerdicts();
    }

    void Move(int delta)
    {
        if (current is null) return;
        int i = builder.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= current.Blocks.Count) return;
        (current.Blocks[i], current.Blocks[j]) = (current.Blocks[j], current.Blocks[i]);
        RenderBlocks(j);
        RefreshVerdicts();
    }

    bool ApplyTriggeredCapture(AutomationCapture? settings)
    {
        if (current is null || vm is null) return false;
        settings?.MakeRecorder(vm.Bench.Variables, () => 0, vm.Project.AutomationAliases);
        current.TriggeredCapture = settings;
        RefreshVerdicts();
        return true;
    }

    void EditTriggeredCapture()
    {
        if (current is null || vm is null) return;
        var settings = current.TriggeredCapture;
        var enabled = new CheckBox { IsChecked = settings is not null, Content = "Arm starting at each offline scenario phase" };
        var channels = new TextBox { Text = string.Join(", ", settings?.Channels ?? new[] { "Plant/EgoSpeed" }), MinWidth = 345 };
        var start = new TextBox { Text = FormatTrigger(settings?.Start) };
        var stop = new TextBox { Text = FormatTrigger(settings?.Stop) };
        var raster = new TextBox { Text = (settings?.Downsample ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        var pre = new TextBox { Text = Invariant(settings?.PreTrigger ?? 0) };
        var duration = new TextBox { Text = Invariant(settings?.StopAfter ?? 0) };
        var error = Ui.Label("", 12, color: Brushes.Firebrick);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(enabled);
        panel.Children.Add(Ui.Label("Condition format: variable operator value mode (Rising, Falling or Level). Use $Alias or a full path; use a decimal point.", 11));
        panel.Children.Add(Ui.Form(("Channels (comma-separated)", channels), ("Start condition", start), ("Stop condition (optional)", stop),
            ("Raster in 20 ms steps", raster), ("Pre-trigger [s]", pre), ("Stop after [s] (0 = off)", duration)));
        panel.Children.Add(error);
        var dialog = new Window { Title = "Automation · Triggered capture", Content = panel, Width = 660,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (Window.GetWindow(this) is { } owner) dialog.Owner = owner;
        panel.Children.Add(Ui.Small("Apply capture settings", () =>
        {
            try
            {
                if (ApplyTriggeredCapture(enabled.IsChecked == true ? new AutomationCapture(
                    channels.Text.Split(',', StringSplitOptions.TrimEntries), ParseTrigger(start.Text),
                    string.IsNullOrWhiteSpace(stop.Text) ? null : ParseTrigger(stop.Text),
                    int.Parse(raster.Text, System.Globalization.CultureInfo.InvariantCulture),
                    ParseNumber(pre.Text), ParseNumber(duration.Text)) : null))
                    dialog.DialogResult = true;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
            { error.Text = ex.Message; }
        }));
        dialog.ShowDialog();
    }

    static string Invariant(double v) => v.ToString("G17", System.Globalization.CultureInfo.InvariantCulture);
    static double ParseNumber(string s) => double.Parse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
    static string FormatTrigger(RecorderTrigger? t) => t is null ? "" : $"{t.Variable} {t.Operator} {Invariant(t.Value)} {t.Mode}";
    static RecorderTrigger ParseTrigger(string text)
    {
        var p = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (p.Length != 4 || !Enum.GetNames<RecorderTriggerMode>().Contains(p[3], StringComparer.OrdinalIgnoreCase))
            throw new FormatException("Enter a variable, operator, numeric threshold and Rising, Falling or Level.");
        return new(p[0], p[1], ParseNumber(p[2])) { Mode = Enum.Parse<RecorderTriggerMode>(p[3], true) };
    }

    void ApplySequenceHeader()
    {
        if (current is null) return;
        string n = sequenceName.Text.Trim();
        if (n.Length == 0) throw new ArgumentException("Sequence name must not be empty.");
        if (vm!.Project.Sequences.Any(s => s != current && s.Name == n)) throw new ArgumentException($"A sequence named '{n}' already exists.");
        current.Name = n; current.Description = sequenceDescription.Text.Trim();
        FillProject(current);
        sequenceTitle.Text = n;
    }

    void NewSequence()
    {
        var s = new TestSequence { Name = Unique("TC_New"), Blocks = { new() { Kind = BlockKind.LoadScenario, Text = vm!.Project.Scenarios[0].Name } } };
        vm.Project.Sequences.Add(s);
        current = s;
        FillProject(s);
        Open(s);
    }

    void Duplicate()
    {
        if (current is null) return;
        var s = current.Clone(); s.Name = Unique(current.Name + "_copy");
        vm!.Project.Sequences.Add(s); current = s; FillProject(s); Open(s);
    }

    void DeleteSequence()
    {
        if (current is null) return;
        vm!.Project.Sequences.Remove(current);
        results.Remove(current);
        current = null;
        FillProject();
    }

    string Unique(string baseName)
    {
        string n = baseName; int i = 2;
        while (vm!.Project.Sequences.Any(s => s.Name == n)) n = $"{baseName}_{i++}";
        return n;
    }

    void RequireHealthyWorkbench()
    {
        if (vm!.RequiresUiRecovery)
            throw new InvalidOperationException("Reset the virtual platform or reopen a known-good project before generating test evidence.");
    }

    SequenceResult Execute(TestSequence s)
    {
        RequireHealthyWorkbench();
        vm!.RequireNoLiveAutomation();
        if (!vm!.IsApplicationCurrent) throw new InvalidOperationException("Build and load the application first in ConfigurationDesk. Edited signal chains or bus mappings require another build.");
        var r = SequenceRunner.Run(s, vm.Project.Scenarios, vm.Bench.Model.Parameters, vm.Bench.Bus, vm.Bench.Scenario, includeLiveBusManipulations.IsChecked == true, vm.Project.AutomationAliases, vm.Project.Configuration, vm.Bench.CalculatedVariables);
        results[s] = r;
        vm.Log($"{r.Summary} — {r.VirtualDuration:F1} s virtual in {r.WallTime.TotalMilliseconds:F0} ms. {r.Evidence?.BusManipulation.Describe()}");
        return r;
    }

    async void RunLive()
    {
        if (vm is null || current is null) return;
        if (vm.LiveAutomationActive) { vm.Log("An online run is already active."); return; }
        var sequence = current;
        try
        {
            lastLiveResult = null;
            liveResults.ItemsSource = null;
            liveSummary.Text = $"Running {sequence.Name} on the shared platform — use Abort or platform Stop.";
            resultTabs.SelectedIndex = 2;
            var run = await vm.RunLiveAutomationAsync(sequence, liveCapture.IsChecked == true);
            await Dispatcher.InvokeAsync(() =>
            {
                lastLiveResult = run;
                liveSummary.Text = $"{run.Summary} — {run.VirtualDuration:F2} s virtual (historical online evidence)"
                    + (run.Pacing is { } timing ? " · " + timing.Describe() : "");
                liveResults.ItemsSource = run.Blocks;
                resultTabs.SelectedIndex = 2;
            });
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or AccessViolationException))
        {
            await Dispatcher.InvokeAsync(() =>
            {
                liveSummary.Text = "Online run error: " + ex.Message;
                vm.Log(liveSummary.Text);
            });
        }
    }

    void ExportLiveReport()
    {
        if (lastLiveResult is null) throw new InvalidOperationException("Execute an online run before exporting its historical evidence.");
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "HTML report (*.html)|*.html", FileName = "online-run.html" };
        if (d.ShowDialog() == true) WriteOnlineReport(d.FileName);
    }

    // Native save dialog and automated test harness use the same report writer.
    public void WriteOnlineReport(string path)
    {
        if (lastLiveResult is not { } run) throw new InvalidOperationException("Execute an online run before exporting its historical evidence.");
        Ui.EnsureDirectory(path);
        File.WriteAllText(path, SequenceRunner.HtmlReport([run], "Online platform run — historical evidence", CurrentReportOptions()));
    }

    // Modal workbench-wide edit lock, but the dispatcher remains responsive for Abort and progress.
    // Capture all mutable project inputs on the UI thread before handing work to a private virtual bench.
    void RunOfflineBatch(bool all, bool abortFixture = false)
    {
        if (vm is null || (!all && current is null)) return;
        RequireHealthyWorkbench();
        vm.RequireNoLiveAutomation();
        if (!vm.IsApplicationCurrent) throw new InvalidOperationException("Build and load the current application first.");
        var originals = all ? vm.Project.Sequences.ToArray() : new[] { current! };
        if (originals.Length == 0) return;
        var snapshot = HilProject.FromJson(vm.Project.CaptureLiveState(vm.Bench).ToJson());
        var initial = vm.Bench.Scenario.Clone();
        var sequences = originals.Select(s => s.Clone()).ToArray();
        bool manipulate = includeLiveBusManipulations.IsChecked == true;
        var dialog = new OfflineBatchDialog(Window.GetWindow(this), sequences.Length);
        // A new attempt supersedes all selected evidence, even when the operator
        // aborts before reaching a later sequence. Never report an old PASS as
        // evidence for a sequence skipped by the current batch.
        foreach (var original in originals) results.Remove(original);
        FillProject(current);
        ShowCurrentVerdict(CurrentSetup());
        var completed = dialog.Execute((cancel, report) =>
        {
            var source = new Bench();
            snapshot.ApplyTo(source);
            var output = new List<SequenceResult>();
            for (int i = 0; i < sequences.Length; i++)
            {
                int index = i;
                if (i > 0 && cancel.IsCancellationRequested) break;
                report(index, sequences[index].Name, 0);
                var run = SequenceRunner.Run(sequences[index], snapshot.Scenarios, snapshot.Calibration, source.Bus, initial,
                    manipulate, snapshot.AutomationAliases, snapshot.Configuration, snapshot.CalculatedVariables, cancel,
                    seconds => report(index, sequences[index].Name, seconds));
                output.Add(run);
                if (run.Verdict == Verdict.Aborted) break;
            }
            return output;
        }, abortFixture);
        for (int i = 0; i < completed.Count; i++)
        {
            var run = completed[i];
            results[originals[i]] = run;
            vm.Log($"{run.Summary} — {run.VirtualDuration:F1} s virtual in {run.WallTime.TotalMilliseconds:F0} ms.");
        }
        FillProject(current);
        if (all)
        {
            ShowCurrentVerdict(CurrentSetup());
            resultSummary.Text = $"Run all: {completed.Count(r => r.Verdict == Verdict.Passed)}/{originals.Length} passed; {completed.Count}/{originals.Length} executed; {originals.Length - completed.Count} not run.";
            resultSummary.Foreground = Ui.Muted;
        }
        else if (completed.Count > 0) ShowResult(completed[0]);
    }

    void RunCurrent()
    {
        if (current is null) return;
        var r = Execute(current);
        FillProject(current);
        ShowResult(r);
    }

    void RunAll()
    {
        var all = vm!.Project.Sequences.Select(Execute).ToList();
        FillProject(current);
        ShowCurrentVerdict(CurrentSetup());
        resultSummary.Text = $"Run all: {all.Count(x => x.Verdict == Verdict.Passed)}/{all.Count} sequences passed. Select a sequence to see its blocks.";
    }

    void ShowResult(SequenceResult r)
    {
        blockResults.ItemsSource = r.Blocks;
        resultSummary.Text = r.Summary + $" · virtual {r.VirtualDuration:F1} s"
            + (r.Evidence?.BusManipulation.Applied == true ? " · live bus manipulations included" : "");
        resultSummary.Foreground = VerdictBrush(r.Verdict);
        resultTabs.SelectedIndex = 0;
    }

    void ReportDialog()
    {
        RefreshVerdicts();
        if (ReportableRuns().Length == 0)
            throw new InvalidOperationException("No current run evidence. Execute a sequence before generating a report.");
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "HTML report (*.html)|*.html", FileName = $"test-report-{DateTime.Now:yyyyMMdd-HHmm}.html" };
        if (d.ShowDialog() == true) WriteReport(d.FileName);
    }

    SequenceResult[] ReportableRuns()
    {
        RequireHealthyWorkbench();
        string setup = CurrentSetup();
        return vm!.Project.Sequences.Select(s => CurrentResult(s, setup)).OfType<SequenceResult>().ToArray();
    }

    void WriteReport(string path)
    {
        var ordered = ReportableRuns();
        if (ordered.Length == 0)
            throw new InvalidOperationException("No current run evidence. Execute a sequence before generating a report.");
        Ui.EnsureDirectory(path);
        var omitted = vm!.Project.Sequences.Count - ordered.Length;
        File.WriteAllText(path, SequenceRunner.HtmlReport(ordered,
            $"{vm.Project.Name} — test report ({ordered.Length} included, {omitted} without current evidence)", CurrentReportOptions()));
        vm.Log($"HTML report written: {path} ({omitted} sequences without current evidence omitted).");
    }

    ReportOptions CurrentReportOptions() => new()
    {
        IncludeStepSummary = reportSteps.IsChecked == true, IncludeEvidenceTable = reportEvidence.IsChecked == true,
        IncludeEvaluationPlots = reportEvaluationPlots.IsChecked == true, IncludeSignalPlots = reportSignalPlots.IsChecked == true,
        IncludeSetupFingerprint = reportFingerprint.IsChecked == true
    };

    void PdfReportDialog()
    {
        RefreshVerdicts();
        if (ReportableRuns().Length == 0)
            throw new InvalidOperationException("No current run evidence. Execute a sequence before generating a report.");
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "PDF report (*.pdf)|*.pdf", FileName = $"test-report-{DateTime.Now:yyyyMMdd-HHmm}.pdf" };
        if (d.ShowDialog() == true) WritePdfReport(d.FileName);
    }

    void WritePdfReport(string path)
    {
        var ordered = ReportableRuns();
        if (ordered.Length == 0)
            throw new InvalidOperationException("No current run evidence. Execute a sequence before generating a report.");
        Ui.EnsureDirectory(path);
        var options = CurrentReportOptions();
        File.WriteAllBytes(path, SequenceRunner.PdfReport(ordered, $"{vm!.Project.Name} — test report ({ordered.Length} sequences)", options));
        vm.Log($"PDF report written: {path} ({options.Describe()}).");
    }

    void NewAebReferenceRegression()
    {
        if (vm is null) return;
        if (vm.LiveAutomationActive)
        {
            vm.Log("Abort or finish the online run before adding the AEB example.");
            return;
        }
        var (sequence, scenarios) = AebReferenceRegression.Create(vm.Project.Scenarios.Select(s => s.Name));
        sequence.Name = Unique(sequence.Name);
        foreach (var scenario in scenarios) vm.RegisterScenario(scenario);
        vm.Project.Sequences.Add(sequence);
        FillProject(sequence);
        Open(sequence);
        vm.Log($"Created {sequence.Name} and {scenarios.Count} ModelDesk scenarios. Run offline or build/load the application and run on platform. UDS DTC coverage is not included.");
    }

    IReadOnlyList<TestSequence> NewControlledAebLab()
    {
        if (vm is null) return Array.Empty<TestSequence>();
        vm.RequireNoLiveAutomation();
        var created = new List<TestSequence>();
        var names = new HashSet<string>(vm.Project.Scenarios.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        foreach (int speed in new[] { 20, 40, 50 })
        {
            var (sequence, scenario) = AebTriggerRegression.Create(speed);
            string root = scenario.Name;
            for (int i = 2; !names.Add(scenario.Name); i++) scenario.Name = $"{root} ({i})";
            sequence.Name = Unique(sequence.Name);
            sequence.Blocks[0].Text = scenario.Name;
            vm.RegisterScenario(scenario);
            vm.Project.Sequences.Add(sequence);
            created.Add(sequence);
        }
        FillProject(created[0]); Open(created[0]);
        vm.Log("Created three controlled virtual AEB lab sequences and scenarios. Build/load the application, select a sequence and Execute offline. Review measured TTC, AEB event and clearance; no physical safety qualification.");
        return created;
    }

    IReadOnlyList<TestSequence> NewPracticalEcuLabs()
    {
        if (vm is null) return Array.Empty<TestSequence>();
        vm.RequireNoLiveAutomation();
        var created = new List<TestSequence>();
        var names = new HashSet<string>(vm.Project.Scenarios.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var (sequence, scenario) in PracticalEcuLabs.Create())
        {
            string root = scenario.Name;
            for (int i = 2; !names.Add(scenario.Name); i++) scenario.Name = $"{root} ({i})";
            sequence.Name = Unique(sequence.Name);
            sequence.Blocks[0].Text = scenario.Name;
            vm.RegisterScenario(scenario);
            vm.Project.Sequences.Add(sequence);
            created.Add(sequence);
        }
        FillProject(created[0]); Open(created[0]);
        vm.Log("Added six practical ECU labs. Use a default built application with optional power source disabled. Execute offline or run on the virtual platform and inspect recorded signal evidence; reset after an interrupted run.");
        return created;
    }

    void NewFromTemplate(int index)
    {
        var template = TestTemplates.All[index];
        var s = template.Create(vm!.Project.Scenarios);
        s.Name = Unique(s.Name);
        vm.Project.Sequences.Add(s);
        current = s;
        FillProject(s);
        Open(s);
        vm.Log($"New test from template '{template.Name}': {s.Name}.");
    }

    void ExportStep()
    {
        if (current is null || builder.SelectedIndex < 0) throw new InvalidOperationException("Select a block of a test step.");
        string json = TestStepExchange.Export(current, builder.SelectedIndex);
        var (start, _) = TestStepExchange.StepRange(current.Blocks, builder.SelectedIndex);
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Test step (*.gsstep.json)|*.gsstep.json", FileName = $"{current.Blocks[start].Text.Trim()}.gsstep.json" };
        if (d.ShowDialog() != true) return;
        File.WriteAllText(d.FileName, json);
        vm!.Log($"Test step '{current.Blocks[start].Text.Trim()}' exported: {d.FileName}");
    }

    void ImportStep()
    {
        if (current is null) throw new InvalidOperationException("Open a sequence first.");
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Test step (*.gsstep.json)|*.gsstep.json|JSON (*.json)|*.json" };
        if (d.ShowDialog() == true) InsertStep(File.ReadAllText(d.FileName), d.FileName);
    }

    /// <summary>Inserts a step file after the step containing the selection (or at the end), validated against this project.</summary>
    void InsertStep(string json, string source)
    {
        var blocks = TestStepExchange.Import(json);
        foreach (var b in blocks)
            if (SequenceRunner.ValidateBlock(b, vm!.Bench.Variables, vm.Project.Scenarios, vm.Project.AutomationAliases) is { } problem)
                throw new InvalidDataException($"{b.Describe()}: {problem}");
        int at = current!.Blocks.Count;
        if (builder.SelectedIndex >= 0 && current.Blocks.Take(builder.SelectedIndex + 1).Any(b => b.Kind == BlockKind.Step))
            at = TestStepExchange.StepRange(current.Blocks, builder.SelectedIndex).End;
        current.Blocks.InsertRange(at, blocks);
        RenderBlocks(at);
        RefreshVerdicts();
        vm!.Log($"Test step '{blocks[0].Text.Trim()}' imported from {source} ({blocks.Count} blocks).");
    }

    void Import()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Sequences (*.json)|*.json" };
        if (d.ShowDialog() != true) return;
        foreach (var s in SequenceRunner.FromJson(File.ReadAllText(d.FileName))) { s.Name = Unique(s.Name); vm!.Project.Sequences.Add(s); }
        FillProject(current);
        vm!.Log($"Sequences imported: {d.FileName}");
    }

    void Export()
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "Sequences (*.json)|*.json", FileName = "sequences.json" };
        if (d.ShowDialog() != true) return;
        File.WriteAllText(d.FileName, SequenceRunner.ToJson(vm!.Project.Sequences));
        vm.Log($"Sequences exported: {d.FileName}");
    }

    /// <summary>TC-AUT-08/09/10 through the editor: template, library blocks, steps, report options, PDF and step exchange.</summary>
    string VerifyEvaluationLibrary()
    {
        NewFromTemplate(1);
        var example = current!;
        try
        {
            // Author one more evaluation block in the editor: event delay on the braking reaction.
            builder.SelectedIndex = example.Blocks.FindIndex(b => b.Kind == BlockKind.EvaluateBand);
            AddBlock(BlockKind.EvaluateEventWithin);
            time2.Text = "15"; limit.Text = "1.5";
            ApplyBlock();
            RunCurrent();
            var run = ReportableRuns().Single(r => r.Name == example.Name);
            var steps = run.Steps.ToDictionary(x => x.Name);
            int plots = run.Blocks.Count(b => b.Plot is not null);
            if (run.Verdict != Verdict.Failed || steps["Evaluation"].Verdict != Verdict.Failed || !steps["Cleanup"].Executed || plots != 6
                || run.Blocks.Count(b => b.Block.StartsWith("Evaluate ACC/AccelRequest", StringComparison.Ordinal) && b.Verdict == Verdict.Passed) != 2)
                throw new InvalidOperationException("TC-AUT-08: evaluation example did not produce the expected verdicts and plots.");
            string html = Ui.TempFile("selfcheck-evaluation.html"), pdf = Ui.TempFile("selfcheck-evaluation.pdf");
            reportFingerprint.IsChecked = false; reportSignalPlots.IsChecked = false;
            WriteReport(html);
            WritePdfReport(pdf);
            string htmlText = File.ReadAllText(html);
            byte[] pdfBytes = File.ReadAllBytes(pdf);
            if (!htmlText.Contains("<h3>Evaluation plots</h3>", StringComparison.Ordinal) || htmlText.Contains("Sequence SHA-256", StringComparison.Ordinal)
                || !htmlText.Contains("<h3>Test steps</h3>", StringComparison.Ordinal)
                || pdfBytes.Length < 2000 || System.Text.Encoding.ASCII.GetString(pdfBytes, 0, 8) != "%PDF-1.4")
                throw new InvalidOperationException("TC-AUT-10: report options or PDF report incorrect.");
            // Step exchange: export the Evaluation step and import it into a new template test.
            int evaluation = example.Blocks.FindIndex(b => b.Kind == BlockKind.Step && b.Text == "Evaluation");
            string json = TestStepExchange.Export(example, evaluation + 1);
            NewFromTemplate(0);
            var target = current!;
            try
            {
                int before = target.Blocks.Count;
                builder.SelectedIndex = target.Blocks.FindIndex(b => b.Kind == BlockKind.Step && b.Text == "Stimulus");
                InsertStep(json, "self-check");
                int cleanup = target.Blocks.FindIndex(b => b.Kind == BlockKind.Step && b.Text == "Cleanup");
                if (target.Blocks.Count != before + 7 || SequenceRunner.Structure(target.Blocks).Error is not null
                    || target.Blocks.FindLastIndex(b => b.Kind == BlockKind.Step && b.Text == "Evaluation") > cleanup)
                    throw new InvalidOperationException("TC-AUT-09: step import did not insert a complete step before Cleanup.");
            }
            finally { DeleteSequence(); }
            current = example;
            return $"TC-AUT-08/09/10: evaluation example run ({string.Join(", ", run.Steps.Select(x => $"{x.Name}: {x.Status}"))}; {plots} evaluation plots); " +
                $"HTML/PDF reports with options ({pdfBytes.Length} B PDF); Evaluation step exported and imported.";
        }
        finally
        {
            reportFingerprint.IsChecked = true; reportSignalPlots.IsChecked = true;
            current = example;
            DeleteSequence();
        }
    }

    public IEnumerable<string> RunSelfCheck()
    {
        if (vm is null) throw new InvalidOperationException("View not attached.");
        vm.ContainUiFailure(new FormatException("Automation recovery fixture"));
        static bool BlocksWhileRecovering(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException e) { return e.Message.Contains("before generating test evidence"); }
        }
        try
        {
            if (!BlocksWhileRecovering(() => Execute(vm.Project.Sequences.First())) ||
                !BlocksWhileRecovering(() => ReportableRuns()))
                throw new InvalidOperationException("Automation generated evidence while UI recovery was pending.");
        }
        finally { vm.Reset.Execute(null); }
        yield return "Automation run and report are blocked until workbench recovery completes.";
        vm.Bench.UnloadApplication();
        bool blocked = false;
        try { Execute(vm.Project.Sequences.First()); }
        catch (InvalidOperationException ex) { blocked = ex.Message.Contains("Build and load"); }
        if (!blocked || !vm.BuildAndLoadApplication(vm.Project.Configuration).Success)
            throw new InvalidOperationException("Automation did not require a loaded application.");
        var oldName = vm.Project.Configuration.ApplicationName;
        vm.Project.Configuration.ApplicationName = oldName + "_edited";
        blocked = false;
        try { Execute(vm.Project.Sequences.First()); }
        catch (InvalidOperationException ex) { blocked = ex.Message.Contains("Build and load"); }
        finally { vm.Project.Configuration.ApplicationName = oldName; }
        if (!blocked) throw new InvalidOperationException("Automation accepted stale application.");
        yield return "Automation refuses missing or stale application.";
        RunAll();
        yield return resultSummary.Text;
        var failed = results.Values.Where(r => r.Verdict != Verdict.Passed).Select(r => r.Name).ToList();
        if (failed.Count > 0) throw new InvalidOperationException("Sequences not passing: " + string.Join(", ", failed));
        var loopProbe = VirtualTestSuite.EvaluationLoopProbe(vm.Project.Scenarios.Single(s => s.Name == "Manual follow (default)").Name, 2);
        loopProbe.Name = Unique("Loop evaluation self-check");
        vm.Project.Sequences.Add(loopProbe);
        Open(loopProbe);
        try
        {
            RunCurrent();
            var rows = results[loopProbe].Blocks.Where(r => r.Index == 4).ToArray();
            if (!rows.Select(r => r.Verdict).SequenceEqual(new[] { Verdict.Passed, Verdict.Failed, Verdict.Failed })
                || rows[2].Plot is not { WindowStart: > 4 })
                throw new InvalidOperationException("Loop evaluation reused stale evidence.");
            yield return "AUT-EVAL-LOOP: Result Browser shows Pass, Fail, Fail for successive iterations.";
        }
        finally { current = loopProbe; DeleteSequence(); }
        NewSequence();
        AddBlock(BlockKind.Check);
        kind.SelectedItem = BlockKind.Check; variable.Text = "Plant/EgoSpeed"; op.SelectedItem = ">"; value.Text = "500";
        ApplyBlock();
        RunCurrent();
        yield return $"edited sequence {current!.Name}: {results[current].Verdict} (expected Failed)";
        if (results[current].Verdict != Verdict.Failed) throw new InvalidOperationException("Failing check was not reported.");
        // Turn the failed test into a pass, then edit the applied check and ensure the old
        // PASS is no longer in either the visible grid or the actual generated report.
        builder.SelectedIndex = 1; value.Text = "0"; ApplyBlock(); RunCurrent();
        var edited = current;
        var passing = CurrentResult(edited, CurrentSetup());
        if (passing?.Verdict != Verdict.Passed) throw new InvalidOperationException("Expected an initial PASS.");
        builder.SelectedIndex = 1; value.Text = "500"; ApplyBlock();
        string staleReport = Ui.TempFile("selfcheck-stale-filter.html");
        WriteReport(staleReport);
        if (blockResults.ItemsSource is not null || CurrentResult(edited, CurrentSetup()) != null
            || File.ReadAllText(staleReport).Contains(edited.Name, StringComparison.Ordinal))
            throw new InvalidOperationException("An edited sequence retained stale verdict evidence.");
        yield return "edited PASS cleared from the result browser and excluded from the exported report";
        var another = vm.Project.Sequences.First(s => s != edited);
        var previouslyRun = CurrentResult(another, CurrentSetup());
        vm.Bench.Bus.Enabled = !vm.Bench.Bus.Enabled;
        RefreshVerdicts();
        if (previouslyRun == null || ReportableRuns().Length != 0)
            throw new InvalidOperationException("A changed bus setup retained reportable evidence.");
        vm.Bench.Bus.Enabled = !vm.Bench.Bus.Enabled;
        RefreshVerdicts();

        var following = vm.Project.Sequences.Single(s => s.Name == "TC_ACC_Following");
        const string radar = "RDR_Object/RDR_ObjValid";
        bool hadOverride = vm.Bench.Bus.Overrides.TryGetValue(radar, out double previousOverride);
        try
        {
            vm.Bench.Bus.Overrides[radar] = 0;
            if (includeLiveBusManipulations.IsChecked != false || CurrentResult(following, CurrentSetup())?.Verdict != Verdict.Passed)
                throw new InvalidOperationException("Transient live manipulation invalidated baseline evidence.");
            var baseline = Execute(following);
            includeLiveBusManipulations.IsChecked = true;
            var faultRun = Execute(following);
            string optedInReport = Ui.TempFile("selfcheck-live-manipulation.html");
            WriteReport(optedInReport);
            if (baseline.Verdict != Verdict.Passed || faultRun.Verdict != Verdict.Failed ||
                !File.ReadAllText(optedInReport).Contains("included by opt-in", StringComparison.Ordinal))
                throw new InvalidOperationException("The Automation opt-in did not distinguish or report the live manipulation.");
        }
        finally
        {
            includeLiveBusManipulations.IsChecked = false;
            if (hadOverride) vm.Bench.Bus.Overrides[radar] = previousOverride;
            else vm.Bench.Bus.Overrides.Remove(radar);
        }
        Execute(following);
        yield return "live bus override ignored by default; explicit opt-in changed verdict and report";
        DeleteSequence();
        NewSequence();
        if (blockResults.ItemsSource is not null || CurrentResult(current!, CurrentSetup()) != null)
            throw new InvalidOperationException("An unrun sequence displayed another sequence's verdict.");
        yield return "unrun sequence shows no verdict; changed bus setup blocks stale evidence";
        builder.SelectedIndex = 0;
        AddBlock(BlockKind.Loop);                       // Loop + End loop after "Load scenario"
        builder.SelectedIndex = 1;
        kind.SelectedItem = BlockKind.Loop; value.Text = "2"; time.Text = "0"; ApplyBlock();
        builder.SelectedIndex = 1;
        AddBlock(BlockKind.Ramp);                       // inside the loop
        RunCurrent();
        var loopResult = results[current!];
        yield return $"UI-built loop sequence: {loopResult.Verdict}, {loopResult.VirtualDuration:F1} s virtual ({current.Blocks.Count} blocks, depth of ramp = {SequenceRunner.Depths(current.Blocks)[2]})";
        if (loopResult.Verdict == Verdict.Error || Math.Abs(loopResult.VirtualDuration - 10) > 1e-6) throw new InvalidOperationException("Loop/Ramp did not execute as built.");
        DeleteSequence();
        string file = Ui.TempFile("selfcheck-report.html");
        WriteReport(file);
        yield return $"report {new FileInfo(file).Length} bytes";

        var oldAliases = vm.Project.AutomationAliases;
        NewSequence();
        var aliasProbe = current!;
        try
        {
            aliasEditor.Text = "VehicleSpeed=Plant/EgoSpeed";
            ApplyAliases();
            AddBlock(BlockKind.Check);
            variable.Text = "$VehicleSpeed";
            op.SelectedItem = ">";
            value.Text = "65";
            ApplyBlock();
            RunCurrent();
            if (CurrentResult(aliasProbe, CurrentSetup())?.Verdict != Verdict.Passed)
                throw new InvalidOperationException("Authoring and executing a variable alias did not pass against ego speed.");
            aliasEditor.Text = "VehicleSpeed=Environment/LeadSpeed";
            ApplyAliases();
            if (CurrentResult(aliasProbe, CurrentSetup()) != null)
                throw new InvalidOperationException("Remapping a variable alias retained stale evidence.");
            RunCurrent();
            if (CurrentResult(aliasProbe, CurrentSetup())?.Verdict != Verdict.Failed ||
                aliasProbe.Blocks[1].Variable != "$VehicleSpeed")
                throw new InvalidOperationException("The same authored sequence did not use the remapped lead speed.");
        }
        finally
        {
            vm.Project.AutomationAliases = oldAliases;
            RefreshAliasEditor();
            DeleteSequence();
        }
        yield return "project alias authored and remapped through Automation; unchanged recipe changed verdict without stale evidence";
        // Leave the control-flow example open so its nesting is visible.
        NewSequence();
        try
        {
            var captured = current!;
            captured.Blocks.Add(new() { Kind = BlockKind.Wait, Time = 0.10 });
            ApplyTriggeredCapture(new(new[] { "Plant/EgoSpeed" },
                ParseTrigger("Plant/EgoSpeed >= 0 Level"), StopAfter: 0.04));
            var run = Execute(captured);
            var sample = run.TriggeredCaptures.Last();
            string captureReport = Ui.TempFile("selfcheck-triggered-capture.html");
            WriteReport(captureReport);
            if (sample.Data?.SampleCount != 3 || sample.Status != "Duration elapsed"
                || !File.ReadAllText(captureReport).Contains("Triggered capture (separate from default evidence)", StringComparison.Ordinal))
                throw new InvalidOperationException("Triggered capture did not reach the Acceptance report independently.");
            ApplyTriggeredCapture(null);
            if (ReportableRuns().Contains(run))
                throw new InvalidOperationException("Changing the capture settings left stale evidence current.");
        }
        finally { DeleteSequence(); }
        yield return "Automation triggered capture: configured and reported separately; edits invalidate old evidence.";
        NewSequence();
        try
        {
            AddBlock(BlockKind.Waveform);
            variable.Text = "ACC/SetSpeed";
            time.Text = "0.08";
            text.Text = "linear: 0=40; 0.08=64";
            ApplyBlock();
            AddBlock(BlockKind.Check);
            variable.Text = "ACC/SetSpeed";
            op.SelectedItem = "==";
            value.Text = "64";
            ApplyBlock();
            RunCurrent();
            var waveRun = ReportableRuns().Single(r => r.Name == current!.Name);
            string path = Ui.TempFile("selfcheck-waveform.html");
            WriteReport(path);
            if (waveRun.Verdict != Verdict.Passed || Math.Abs(waveRun.VirtualDuration - 0.08) > 1e-9
                || !File.ReadAllText(path).Contains("endpoint 64 km/h", StringComparison.Ordinal))
                throw new InvalidOperationException("Waveform authoring did not produce the expected Acceptance evidence.");
        }
        finally { DeleteSequence(); }
        yield return "Automation waveform: built in the editor, verified endpoint and Acceptance report.";
        NewSequence();
        try
        {
            AddBlock(BlockKind.Write); variable.Text="ACC/SetSpeed"; value.Text="80"; ApplyBlock();
            AddBlock(BlockKind.SetPinFault); variable.Text="IO/AI1/Fault"; value.Text="1"; ApplyBlock();
            AddBlock(BlockKind.Wait); time.Text="0.02"; ApplyBlock();
            AddBlock(BlockKind.Check); variable.Text="ACC/SetSpeed"; op.SelectedItem="=="; value.Text="0"; ApplyBlock();
            AddBlock(BlockKind.SetPinFault); variable.Text="IO/AI1/Fault"; value.Text="0"; ApplyBlock();
            AddBlock(BlockKind.Wait); time.Text="0.02"; ApplyBlock();
            AddBlock(BlockKind.Check); variable.Text="ACC/SetSpeed"; op.SelectedItem="=="; value.Text="80"; ApplyBlock();
            RunCurrent(); var faultRun=ReportableRuns().Single(r=>r.Name==current!.Name);
            if (faultRun.Verdict != Verdict.Passed || !SequenceRunner.HtmlReport([faultRun]).Contains("OpenCircuit"))
                throw new InvalidOperationException("AUT-EES-UI-001: virtual electrical fault and recovery did not pass.");
        }
        finally { DeleteSequence(); }
        yield return "AUT-EES-UI-001: electrical error library authored open/clear steps, observed input change and recovery, and produced report.";
        yield return VerifyEvaluationLibrary();
        var abortProbe = new TestSequence { Name = Unique("Offline abort self-check"), Blocks = {
            new() { Kind = BlockKind.LoadScenario, Text = vm.Project.Scenarios.First().Name },
            new() { Kind = BlockKind.Wait, Time = 3599 }
        } };
        vm.Project.Sequences.Add(abortProbe);
        Open(abortProbe);
        try
        {
            RunOfflineBatch(false, abortFixture: true);
            if (results[abortProbe].Verdict != Verdict.Aborted || results[abortProbe].VirtualDuration >= 3599)
                throw new InvalidOperationException("AUT-OFFLINE-ABORT: the actual offline dialog did not cancel execution.");
            yield return "AUT-OFFLINE-ABORT: responsive dialog Abort stopped long virtual sequence.";
        }
        finally { current = abortProbe; DeleteSequence(); }
        // Use an isolated sequence list, so the smoke check does not invalidate
        // the operator's existing result entries merely to test cancellation.
        var savedSequences = vm.Project.Sequences;
        var longProbe = new TestSequence { Name = "Batch abort first", Blocks = {
            new() { Kind = BlockKind.LoadScenario, Text = vm.Project.Scenarios.First().Name },
            new() { Kind = BlockKind.Wait, Time = 3599 }
        } };
        var skippedProbe = new TestSequence { Name = "Previously passed, now skipped", Blocks = {
            new() { Kind = BlockKind.LoadScenario, Text = vm.Project.Scenarios.First().Name },
            new() { Kind = BlockKind.Check, Variable = "Power/Crank", Value = 0 }
        } };
        try
        {
            vm.Project.Sequences = [longProbe, skippedProbe];
            Open(skippedProbe);
            RunOfflineBatch(false);
            if (CurrentResult(skippedProbe, CurrentSetup())?.Verdict != Verdict.Passed)
                throw new InvalidOperationException("AUT-BATCH-STALE: prior PASS fixture did not execute.");
            RunOfflineBatch(true, abortFixture: true);
            if (results[longProbe].Verdict != Verdict.Aborted || results.ContainsKey(skippedProbe)
                || ReportableRuns().Any(r => r.Name == skippedProbe.Name))
                throw new InvalidOperationException("AUT-BATCH-STALE: skipped sequence retained prior evidence.");
            yield return "AUT-BATCH-STALE: aborted batch removed skipped sequence's previously reportable PASS.";
        }
        finally
        {
            results.Remove(longProbe); results.Remove(skippedProbe);
            vm.Project.Sequences = savedSequences;
            Open(savedSequences.FirstOrDefault()); FillProject(current);
        }
        NewAebReferenceRegression();
        var aebFixture = current!;
        try
        {
            RunOfflineBatch(false);
            var aeb = results[aebFixture];
            if (aeb.Blocks.Count(b => b.Plot is not null) != 6 || aeb.Verdict is Verdict.Error or Verdict.Aborted)
                throw new InvalidOperationException("AUT-AEB-UI: real template did not produce six measured plots.");
            yield return $"AUT-AEB-UI: reference sequence executed with {aeb.Verdict} (measured, not forced), six plots.";
        }
        finally
        {
            current = aebFixture; DeleteSequence();
            vm.Project.Scenarios.RemoveAll(s => aebFixture.Blocks.Any(b => b.Kind == BlockKind.LoadScenario && b.Text == s.Name));
        }
        var controlled = NewControlledAebLab().Concat(NewControlledAebLab()).ToArray();
        try
        {
            var scenarioNames = controlled.Select(c => c.Blocks[0].Text).ToArray();
            if (controlled.Length != 6 || scenarioNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 6
                || controlled.Select(c => c.Name).Distinct().Count() != 6)
                throw new InvalidOperationException("AUT-CONTROLLED-AEB-UI: repeated template creation did not preserve unique names.");
            foreach (var fixture in controlled.Take(3))
            {
                Open(fixture);
                RunOfflineBatch(false);
                if (!results.TryGetValue(fixture, out var run) || !AebTriggerRegression.Complete(run))
                    throw new InvalidOperationException($"AUT-CONTROLLED-AEB-UI: {fixture.Name} did not pass against the compiled application: {run?.Summary}");
            }
            var reloaded = HilProject.FromJson(vm.Project.CaptureLiveState(vm.Bench).ToJson());
            if (controlled.Any(c => !reloaded.Sequences.Any(x => x.Name == c.Name && x.Blocks[0].Text == c.Blocks[0].Text)
                || !reloaded.Scenarios.Any(x => x.Name == c.Blocks[0].Text)))
                throw new InvalidOperationException("AUT-CONTROLLED-AEB-UI: project roundtrip lost scenario or sequence links.");
            yield return "AUT-CONTROLLED-AEB-UI: three controlled AEB exercises executed against the compiled application; repeated creation and roundtrip verified.";
        }
        finally
        {
            foreach (var fixture in controlled)
            {
                results.Remove(fixture);
                vm.Project.Sequences.Remove(fixture);
                vm.Project.Scenarios.RemoveAll(s => s.Name == fixture.Blocks[0].Text);
            }
            Open(vm.Project.Sequences.FirstOrDefault()); FillProject(current);
        }
        var practical = NewPracticalEcuLabs().Concat(NewPracticalEcuLabs()).ToArray();
        try
        {
            if (practical.Length != 12 || practical.Select(s => s.Name).Distinct().Count() != 12 ||
                practical.Select(s => s.Blocks[0].Text).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 12)
                throw new InvalidOperationException("AUT-PRACTICAL-UI: nonunique recipes or fixtures.");
            foreach (var recipe in practical.Take(6))
            {
                Open(recipe);
                var run = Execute(recipe);
                if (run.Verdict != Verdict.Passed || run.TriggeredCaptures.LastOrDefault()?.Data is not { SampleCount: >= 3 })
                    throw new InvalidOperationException($"AUT-PRACTICAL-UI: {recipe.Name}: {run.Summary}");
            }
            var persisted = HilProject.FromJson(vm.Project.CaptureLiveState(vm.Bench).ToJson());
            if (practical.Any(s => !persisted.Sequences.Any(x => x.Name == s.Name && x.Blocks[0].Text == s.Blocks[0].Text) ||
                !persisted.Scenarios.Any(x => x.Name == s.Blocks[0].Text)))
                throw new InvalidOperationException("AUT-PRACTICAL-UI: project roundtrip lost fixtures.");
            yield return "AUT-PRACTICAL-UI: all six practical ECU recipes passed, measured captures and repeated creation/project roundtrip verified.";
        }
        finally
        {
            foreach (var recipe in practical)
            {
                results.Remove(recipe);
                vm.Project.Sequences.Remove(recipe);
                vm.Project.Scenarios.RemoveAll(s => s.Name == recipe.Blocks[0].Text);
            }
            Open(vm.Project.Sequences.FirstOrDefault()); FillProject(current);
        }
        var priorScenario = vm.Bench.Scenario.Clone();
        var measurement = vm.Bench.Recorder;
        var channels = measurement.Channels.ToArray();
        var previousDownsample = measurement.Downsample;
        var previousTrigger = measurement.Trigger;
        var previousStopTrigger = measurement.StopTrigger;
        var previousStopAfter = measurement.StopAfter;
        try
        {
            if (measurement.IsRecording) measurement.Stop();
            measurement.Channels.Clear(); measurement.Channels.Add("ACC/Mode");
            measurement.Downsample = 1;
            measurement.Trigger = null; measurement.StopTrigger = null; measurement.StopAfter = 0;
            var online = vm.Project.Sequences.Single(s => s.Name == "TC_BUS_RadarTimeout");
            var run = vm.RunLiveAutomationAsync(online, recordMeasurement: true, paced: false).GetAwaiter().GetResult();
            if (run.Verdict != Verdict.Passed || vm.LiveAutomationActive || vm.IsRunning || measurement.IsRecording ||
                measurement.Last is not { } data || data.SampleCount < 100 || !data.Values[0].Contains(3) ||
                data.Values[0][^1] == 3)
                throw new InvalidOperationException("Online execution did not update the shared bench and independent Measurement recorder.");
            lastLiveResult = run;
            liveResults.ItemsSource = run.Blocks;
            liveSummary.Text = run.Summary + " — historical online evidence";
            yield return "Online Automation radar timeout: shared bench, independent Measurement capture and stopped clock verified.";
        }
        finally
        {
            if (measurement.IsRecording) measurement.Stop();
            measurement.Channels.Clear(); measurement.Channels.AddRange(channels);
            measurement.Downsample = previousDownsample; measurement.Trigger = previousTrigger;
            measurement.StopTrigger = previousStopTrigger; measurement.StopAfter = previousStopAfter;
            vm.LoadScenario(priorScenario);
        }
        var keep = vm.Project.Sequences.FirstOrDefault(s => s.Name == "TC_ACC_LeadSpeedSweep") ?? vm.Project.Sequences.FirstOrDefault();
        if (keep != null) { FillProject(keep); Open(keep); }
        vm.RefreshAll();
    }
}
