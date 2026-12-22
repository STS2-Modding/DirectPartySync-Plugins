using Godot;

namespace DirectPartySync.Plugins;

/// <summary>The look of the appearance screen, for the parts plugins put on it. Compiled into each of them.</summary>
internal static class Paint
{
    internal static readonly Color Back = new("0d1318"), Panel = new("162129"), Lit = new("24414b"),
        Gold = new("efc66a"), Dim = new("8b989f"),
        Viewed = new("6fb6d8"), Used = new("8fd18a");

    internal static Label Text(string text, int size, Color color)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    internal static StyleBoxFlat Card(Color color, int padding)
    {
        var style = new StyleBoxFlat { BgColor = color };
        style.SetCornerRadiusAll(10);
        style.SetContentMarginAll(padding);
        return style;
    }

    internal static Button Flat(string text, bool lit, Action pressed, int size = 24)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 52) };
        foreach (string state in new[] { "normal", "hover", "pressed", "disabled", "focus" })
            button.AddThemeStyleboxOverride(state, Card(state == "hover" ? Lit.Lightened(0.1f) : lit ? Lit : Panel, 10));
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += pressed;
        return button;
    }

    internal static void Clear(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }

    internal static (string Text, Color Color) State(bool applied) => applied ? (Tr.T("common.applied"), Used) : (Tr.T("common.notApplied"), Dim);
}
