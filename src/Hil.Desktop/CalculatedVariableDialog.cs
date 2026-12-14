using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Hil.Core;

namespace Hil.Desktop;

/// <summary>
/// ControlDesk-style "calculated variable" editor: name, expression with [Group/Variable] references,
/// unit, display range and description. The definition is checked against the platform before OK.
/// </summary>
internal sealed class CalculatedVariableDialog : Window
{
    readonly TextBox name = Ui.Field(width: 260), unit = Ui.Field(width: 90), min = Ui.Field("-1000", 90), max = Ui.Field("1000", 90),
        description = Ui.Field(width: 360);
    readonly TextBox expression = new() { Width = 360, Height = 70, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, Margin = new Thickness(2) };
    readonly ComboBox insert = new() { Width = 260, IsEditable = true, Margin = new Thickness(2) };
    readonly TextBlock status = Ui.Label("", 11.5);
    readonly Func<CalculatedVariableDefinition, string?> validate;

    public CalculatedVariableDefinition? Result { get; private set; }

    public CalculatedVariableDialog(CalculatedVariableDefinition? existing, IEnumerable<string> variablePaths,
        Func<CalculatedVariableDefinition, string?> validate)
    {
        this.validate = validate;
        Title = existing is null ? "New calculated variable" : $"Edit calculated variable {existing.Name}";
        Width = 520; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        insert.ItemsSource = variablePaths.ToList();
        if (existing is not null)
        {
            name.Text = existing.Name; expression.Text = existing.Expression; unit.Text = existing.Unit;
            min.Text = existing.Min.ToString(CultureInfo.InvariantCulture); max.Text = existing.Max.ToString(CultureInfo.InvariantCulture);
            description.Text = existing.Description;
        }
        else expression.Text = "[Plant/EgoSpeed] - [Environment/LeadSpeed]";
        var insertRow = new StackPanel { Orientation = Orientation.Horizontal };
        insertRow.Children.Add(insert);
        insertRow.Children.Add(Ui.Small("Insert", () =>
        {
            if (string.IsNullOrWhiteSpace(insert.Text)) return;
            int at = expression.CaretIndex;
            string reference = "[" + insert.Text.Trim() + "]";
            expression.Text = expression.Text.Insert(at, reference);
            expression.CaretIndex = at + reference.Length;
            expression.Focus();
        }, "Insert the variable reference at the cursor"));
        var form = Ui.Form(("Name (Calculated/…)", name), ("Expression", expression), ("Variable", insertRow),
            ("Unit", unit), ("Display min", min), ("Display max", max), ("Description", description));
        var help = Ui.Label("Use [Group/Variable] references, + - * / % ^, comparisons (result 1/0), && || !, " +
            "abs sqrt sign round floor ceil min max clamp(x,lo,hi) if(c,a,b). Division by zero reads as 0.", 11, color: Ui.Muted);
        help.TextWrapping = TextWrapping.Wrap;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Ui.Small("Check", () => Build(check: true)));
        buttons.Children.Add(Ui.Small("OK", () => { if (Build(check: false) is { } d) { Result = d; DialogResult = true; } }));
        buttons.Children.Add(Ui.Small("Cancel", () => DialogResult = false));
        status.TextWrapping = TextWrapping.Wrap;
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(form); root.Children.Add(help); root.Children.Add(status); root.Children.Add(buttons);
        Content = root;
    }

    CalculatedVariableDefinition? Build(bool check)
    {
        try
        {
            double Parse(TextBox box, string label) =>
                double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v
                : throw new ArgumentException($"{label} must be a number.");
            var d = new CalculatedVariableDefinition(name.Text.Trim(), expression.Text.Trim(), unit.Text.Trim(),
                Parse(min, "Display min"), Parse(max, "Display max"), description.Text.Trim());
            d.ValidateShape();
            if (validate(d) is { } problem) throw new ArgumentException(problem);
            status.Foreground = Ui.Pass;
            status.Text = check ? $"OK — {d.Path} can be created." : "";
            return d;
        }
        catch (ArgumentException ex)
        {
            status.Foreground = Ui.Fail;
            status.Text = ex.Message;
            return null;
        }
    }
}
