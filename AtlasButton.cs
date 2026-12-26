using System;
using System.Numerics;
using Hexa.NET.ImGui;

namespace ConquerorsGuide;

/// <summary>A button on the atlas that shows and hides the guide window. It stands beside the button of ExileMaps until it is dragged away.</summary>
public sealed class AtlasButton(WindowSettings settings)
{
    private const string Label = "Conquerors";
    private const float Gap = 8;
    private static readonly Vector2 Padding = new(14, 8);
    private bool _dragged;

    /// <summary>Where the player put the button, null for its place beside ExileMaps.</summary>
    public Vector2? Place;

    /// <returns>Whether the button was moved or put back, so that its place has to be saved.</returns>
    public bool Draw()
    {
        var size = ImGui.CalcTextSize(Label) + Padding * 2;
        var screen = ImGui.GetMainViewport();
        var at = Vector2.Clamp(Place ?? Beside(size, screen), screen.Pos, Vector2.Max(screen.Pos, screen.Pos + screen.Size - size));
        var moved = false;
        ImGui.SetNextWindowPos(at, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (ImGui.Begin("##conquerors_guide_button", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav))
        {
            ImGui.InvisibleButton(Label, size);
            var (hover, held) = (ImGui.IsItemHovered(), ImGui.IsItemActive());
            GameFocus.Over |= hover || held;
            if (held && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                _dragged = true;
                Place = at + ImGui.GetIO().MouseDelta;
            }
            if (ImGui.IsItemDeactivated())
            {
                // The end of a drag is not a click.
                if (_dragged) moved = true;
                else settings.Show.Value = !settings.Show.Value;
                _dragged = false;
            }
            if (hover && Place != null && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) { Place = null; moved = true; }
            Paint(hover, held);
            if (hover && !held) ImGui.SetTooltip((settings.Show.Value ? "Hide" : "Show") + " the guide window\nDrag to move" + (Place != null ? ", right click to put it back" : ""));
        }
        ImGui.End();
        ImGui.PopStyleVar();
        return moved;
    }

    private void Paint(bool hover, bool held)
    {
        var (a, b) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var draw = ImGui.GetWindowDrawList();
        var round = ImGui.GetStyle().FrameRounding;
        draw.AddRectFilled(a, b, ImGui.GetColorU32(held ? ImGuiCol.ButtonActive : hover ? ImGuiCol.ButtonHovered : ImGuiCol.Button), round);
        draw.AddRect(a, b, ImGui.GetColorU32(ImGuiCol.Border), round);
        var text = ImGui.GetColorU32(ImGuiCol.Text);
        draw.AddText(a + Padding, text, Label);
        // A line under the name while the window is open.
        if (settings.Show.Value) draw.AddRectFilled(new Vector2(a.X + Padding.X, b.Y - 5), new Vector2(b.X - Padding.X, b.Y - 3), text);
    }

    private static Vector2 Beside(Vector2 size, ImGuiViewportPtr screen)
    {
        // Without ExileMaps: the free place left of the search box of the atlas, which scales with the height of the screen.
        if (Window("##float_exilemaps") is not { } maps) return screen.Pos + new Vector2(0.45f * screen.Size.Y - size.X, 0.02f * screen.Size.Y);
        var at = maps.Pos with { X = maps.Pos.X - size.X - Gap };
        // ExileMaps opens its search in the same place.
        if (Window("##exilemaps_search") is { } search && search.Pos.X < at.X + size.X && at.X < search.Pos.X + search.Size.X
            && search.Pos.Y < at.Y + size.Y && at.Y < search.Pos.Y + search.Size.Y) at.X = search.Pos.X - size.X - Gap;
        return at.X >= screen.Pos.X ? at : maps.Pos + new Vector2(0, maps.Size.Y + Gap);
    }

    private static (Vector2 Pos, Vector2 Size)? Window(string name)
    {
        var window = ImGuiP.FindWindowByName(name);
        // Either plugin may be drawn first.
        return !window.IsNull && (window.Active || window.WasActive) ? (window.Pos, window.Size) : null;
    }
}
