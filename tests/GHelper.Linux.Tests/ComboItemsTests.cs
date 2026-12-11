using Avalonia.Controls;
using GHelper.Linux.UI;

namespace GHelper.Linux.Tests;

public static class ComboItemsTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Combo items ---");

        // The mouse window refills the DPI combo when a DPI level is picked in it.
        Harness.Scenario("ComboItems_RefillInOwnSelectionChanged", _ =>
        {
            string[] levels = ["DPI 1: 400", "DPI 2: 800", "DPI 3: 1600", "DPI 4: 3200"];
            var combo = new ComboBox();
            ComboItems.FillCombo(combo, levels, 0);
            bool loading = false;
            combo.SelectionChanged += (_, _) =>
            {
                if (loading)
                    return;
                loading = true;
                ComboItems.FillCombo(combo, levels, combo.SelectedIndex);
                loading = false;
            };

            combo.SelectedIndex = 3;

            Harness.Assert(combo.SelectedIndex == 3 && combo.Items.Count == 4,
                $"selected {combo.SelectedIndex} of {combo.Items.Count}");
        });
    }
}
