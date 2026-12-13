using Avalonia.Controls;

namespace GHelper.Linux.UI;

internal static class ComboItems
{
    /// <summary>Replaces the items of a combo with text items and selects one. The combo
    /// drops its selection first: Avalonia throws when the selected item is removed inside
    /// the combo's own SelectionChanged, for example when a mouse DPI level is picked.</summary>
    public static void FillCombo(ComboBox combo, IEnumerable<string> items, int selectedIndex)
    {
        combo.SelectedIndex = -1;
        combo.Items.Clear();
        foreach (var item in items)
            combo.Items.Add(new ComboBoxItem { Content = item });
        if (combo.Items.Count > 0)
            combo.SelectedIndex = Math.Clamp(selectedIndex, 0, combo.Items.Count - 1);
    }
}
