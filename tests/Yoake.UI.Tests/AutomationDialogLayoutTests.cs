using Avalonia.Controls;
using Avalonia.Layout;
using Xunit;
using Yoake.Core.Automation;
using Yoake.UI.Controls;

namespace Yoake.UI.Tests;

public sealed class AutomationDialogLayoutTests
{
    [Fact]
    public void DropdownStretchesAcrossAuthoredSpanAndPreservesSelection()
    {
        var definition = new AutomationLine();
        definition["class"] = "dropdown"; definition["name"] = "choice";
        definition["items"] = new Dictionary<string,object?> { {"1","Short"}, {"2","A much longer DependencyControl selection"} };
        definition["value"] = "Short"; definition["width"] = 3; definition["height"] = 2;
        var panel = new AutomationDialogPanel([definition]);
        var root = Assert.IsType<DockPanel>(panel.Content);
        var grid = Assert.IsType<Grid>(root.Children[1]);
        var dropdown = Assert.IsAssignableFrom<ComboBox>(Assert.Single(grid.Children));
        Assert.True(double.IsNaN(dropdown.Width));
        Assert.Equal(HorizontalAlignment.Stretch, dropdown.HorizontalAlignment);
        Assert.Equal(3, Grid.GetColumnSpan(dropdown));
        Assert.Equal(2, Grid.GetRowSpan(dropdown));
        Assert.All(grid.ColumnDefinitions, column => Assert.Equal(0d, column.MinWidth));
        Assert.All(grid.RowDefinitions, row => Assert.Equal(0d, row.MinHeight));
        dropdown.SelectedItem = "A much longer DependencyControl selection";
        Assert.True(panel.TryRead("OK", false, out var result));
        Assert.Equal("A much longer DependencyControl selection", result.Values["choice"]);
    }

    [Fact]
    public void SteppedFloatUsesReferenceDefaultRange()
    {
        var definition = new AutomationLine();
        definition["class"] = "floatedit"; definition["name"] = "number";
        definition["value"] = 50; definition["step"] = 1;
        var panel = new AutomationDialogPanel([definition]);
        var grid = Assert.IsType<Grid>(Assert.IsType<DockPanel>(panel.Content).Children[1]);
        var entry = Assert.IsType<TextBox>(Assert.IsType<Grid>(Assert.Single(grid.Children)).Children[0]);
        entry.Text = "101";
        Assert.False(panel.TryRead("OK", false, out _));
        entry.Text = "100";
        Assert.True(panel.TryRead("OK", false, out var result));
        Assert.Equal(100d, result.Values["number"]);
    }
}
