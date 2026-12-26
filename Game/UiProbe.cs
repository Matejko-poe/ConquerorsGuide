using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ExileCore2;
using ExileCore2.PoEMemory;

namespace ConquerorsGuide;

/// <summary>
/// Notes which texts appear in the atlas windows, with their place in the element tree. The commander windows are not in the HUD's API,
/// so this is how their layout gets known. Reads only, and only while the atlas is open.
/// </summary>
public sealed class UiProbe(GameController game, string file)
{
    private const int MaxElements = 900, MaxFile = 3_000_000;
    // Atlas parts that are drawn all the time: canvas, title, quests, search, passive tree, pins.
    private static readonly HashSet<int> Constant = [0, 1, 2, 3, 4, 5, 6, 7, 11, 13, 14];
    private readonly HashSet<string> _seen = []; // texts already noted
    private HashSet<int>? _usual;
    private long _next;
    private int _left;

    public void Tick(long now, bool atlasOpen)
    {
        if (now < _next) return;
        _next = now + 400;
        var top = game.IngameState.IngameUi.Children;
        if (!atlasOpen)
        {
            _usual = [.. Enumerable.Range(0, top.Count).Where(i => top[i] is { IsVisible: true })];
            return;
        }
        var map = game.IngameState.IngameUi.WorldMap;
        var text = new StringBuilder();
        _left = MaxElements;
        for (var i = 0; i < map.Children.Count; i++)
            if (!Constant.Contains(i)) Walk(map.Children[i], $"WorldMap.{i}", text, 11);
        // Windows of their own that opened over the atlas.
        for (var i = 0; _usual != null && i < top.Count; i++)
            if (!_usual.Contains(i) && top[i] is { IsVisible: true } window && window.Address != map.Address) Walk(window, $"Ui.{i}", text, 11);
        if (text.Length == 0 || !_seen.Add(text.ToString())) return;
        if (File.Exists(file) && new FileInfo(file).Length > MaxFile) File.Move(file, file + ".old", true);
        File.AppendAllText(file, $"=== {DateTime.Now:HH:mm:ss}\n{text}");
    }

    private void Walk(Element? e, string path, StringBuilder text, int depth)
    {
        if (e is not { IsVisible: true } || depth < 0 || _left-- <= 0) return;
        var label = e.ChildCount == 0 ? e.Text : null;
        var picture = e.TextureName;
        if (!string.IsNullOrWhiteSpace(label) || !string.IsNullOrEmpty(picture))
            text.Append(path).Append(" | ").Append(label).Append(" | ").Append(Path.GetFileNameWithoutExtension(picture ?? "")).Append('\n');
        if (e.ChildCount is 0 or > 200) return;
        for (var i = 0; i < e.Children.Count; i++) Walk(e.Children[i], $"{path}.{i}", text, depth - 1);
    }
}
