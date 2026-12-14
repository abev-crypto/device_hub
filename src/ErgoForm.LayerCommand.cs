using System.Globalization;

namespace G600Studio;

internal sealed partial class ErgoPage
{
    private readonly Label layerCommandCaption = Caption("対象レイヤー", 9);
    private readonly ComboBox layerCommandTarget = Selector(220);
    private int preferredLayerCommandTarget = 1;
    private bool refreshingLayerCommandTarget;
    private string? appliedLayerCommandSearch;

    private void SetupLayerCommandEditor(TableLayoutPanel keyEditor)
    {
        layerCommandCaption.Visible = layerCommandTarget.Visible = false;
        layerCommandTarget.AccessibleName = layerCommandCaption.Text;
        layerCommandTarget.SelectedIndexChanged += (_, _) =>
        {
            if (!refreshingLayerCommandTarget && layerCommandTarget.SelectedIndex >= 0)
            {
                preferredLayerCommandTarget = layerCommandTarget.SelectedIndex;
                RefreshAssignmentLabel();
            }
        };

        var labels = Flow();
        labels.Controls.AddRange([gestureCaption, layerCommandCaption]);
        keyEditor.Controls.Add(labels, 0, 4);
        var selectors = Flow();
        selectors.Controls.AddRange([gestures, layerCommandTarget]);
        keyEditor.Controls.Add(selectors, 0, 5);
    }

    private void RefreshLayerCommandEditor()
    {
        var choice = choices.SelectedChoice;
        var command = choice?.LayerCommand;
        bool showingCommand = command != null;
        gestureCaption.Visible = gestures.Visible = !showingCommand;
        gestures.Enabled = choice != null && ChoiceAllowsGesture(choice);
        layerCommandCaption.Visible = layerCommandTarget.Visible = showingCommand;

        string query = search.Text.Trim();
        if (!string.Equals(appliedLayerCommandSearch, query, StringComparison.OrdinalIgnoreCase))
        {
            appliedLayerCommandSearch = null;
            if (command != null && TryReadLayerCommandSearch(query, command, out int target))
            {
                preferredLayerCommandTarget = target;
                appliedLayerCommandSearch = query;
            }
        }
        if (command == null)
        {
            RefreshAssignmentLabel();
            return;
        }

        refreshingLayerCommandTarget = true;
        if (layerCommandTarget.Items.Count != command.TargetCount)
        {
            layerCommandTarget.Items.Clear();
            for (int layer = 0; layer < command.TargetCount; layer++) layerCommandTarget.Items.Add($"L{layer}");
        }
        layerCommandTarget.SelectedIndex = Math.Min(preferredLayerCommandTarget, command.TargetCount - 1);
        refreshingLayerCommandTarget = false;
        layerCommandCaption.Text = $"{command.Name} の対象レイヤー";
        RefreshAssignmentLabel();
    }

    private void RefreshAssignmentLabel()
    {
        apply.Text = choices.SelectedChoice?.LayerCommand is { } command
            ? $"{command.Name}({Math.Min(preferredLayerCommandTarget, command.TargetCount - 1)}) を割り当て"
            : "選択キーに割り当て";
    }

    private static bool TryReadLayerCommandSearch(string query, LayerKeyCommand command, out int target)
    {
        target = -1;
        int targetStart = command.Name.Length + 1;
        return query.Length > targetStart + 1 && query.StartsWith(command.Name + "(", StringComparison.OrdinalIgnoreCase) &&
            query.EndsWith(')') && int.TryParse(query.AsSpan(targetStart, query.Length - targetStart - 1),
                NumberStyles.None, CultureInfo.InvariantCulture, out target) && target < command.TargetCount;
    }

    private KeyChoice ResolveLayerCommand(KeyChoice choice)
    {
        if (choice.LayerCommand is not { } command) return choice;
        int target = Math.Min(preferredLayerCommandTarget, command.TargetCount - 1);
        string name = $"{command.Name}({target})";
        return choice with { Code = command.BaseCode + target, Label = name, Symbol = name, LayerCommand = null };
    }

    private void SelectAssignedLayerCommand(int index)
    {
        if (!catalog.TryGetLayerCommand(KeyCodeInView(index), out var command, out int target)) return;
        if (command.LayerCommand is { } keyCommand && TryReadLayerCommandSearch(search.Text.Trim(), keyCommand, out int searchedTarget) &&
            searchedTarget != target)
            search.Clear();
        if (!choices.Choices.Contains(command))
        {
            groups.SelectedItem = command.Group;
            search.Clear();
        }
        preferredLayerCommandTarget = target;
        appliedLayerCommandSearch = search.Text.Trim();
        choices.SelectChoice(command);
    }

    private void ShowLayerCommands()
    {
        var momentary = catalog.PaletteChoices().FirstOrDefault(choice => choice.LayerCommand?.Name == "MO");
        if (momentary == null) return;
        if (selectedKeys.Count == 1 && catalog.TryGetLayerCommand(KeyCodeInView(selectedKeys.Single()), out _, out _))
            SelectAssignedLayerCommand(selectedKeys.Single());
        else
        {
            search.Clear();
            groups.SelectedItem = momentary.Group;
            choices.SelectChoice(momentary);
        }
        layerCommandTarget.Focus();
    }
}
