// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TerrainPainter
{
    private const int Same = 0, Different = -3;
    private int _peer;
    private bool _explicitDirections;
    private readonly Dictionary<int, string> _peerNumbers = [];
    private readonly Dictionary<int, (string Name, string Label)> _peerLabels = [];
    private static readonly string[] PeerSlots = ["peer0", "peer1", "peer2", "peer3", "peer4", "peer5", "peer6", "peer7"];
    private static readonly Color32[] TerrainColors =
    [
        new(35, 127, 78, 232), new(165, 100, 22, 232), new(48, 82, 184, 232), new(138, 65, 165, 232),
        new(177, 51, 92, 232), new(6, 122, 126, 232), new(158, 67, 40, 232), new(109, 122, 27, 232)
    ];

    private string PeerNumber(int id)
    {
        if (!_peerNumbers.TryGetValue(id, out var number)) _peerNumbers[id] = number = id.ToString();
        return number;
    }

    private string PeerLabel(TerrainBrush brush)
    {
        if (!_peerLabels.TryGetValue(brush.Id, out var cached) || cached.Name != brush.Name)
            _peerLabels[brush.Id] = cached = (brush.Name, $"{brush.Id} · {brush.Name}");
        return cached.Label;
    }

    private static Color32 PeerColor(int id) => id switch
    {
        Same => new(19, 148, 210, 210),
        Different => new(48, 52, 65, 195),
        TerrainNeighbours.Any => new(102, 113, 131, 57),
        TerrainNeighbours.Empty => new(28, 26, 41, 225),
        > 0 => TerrainColors[(id - 1) % TerrainColors.Length],
        _ => new(189, 50, 67, 222)
    };

    private void SelectPeer(int id)
    {
        _peer = id == _ruleTerrain ? Same : id;
        _eraseRules = false;
        // An artist naming another terrain can start on a corner immediately.
        // Respect an explicit choice made in the directions menu.
        if (!_explicitDirections && id is not (Same or Different)) _ruleDirections = All;
    }

    private void PeerMenu()
    {
        if (_map is not { IsDisposed: false } map) return;
        ContextMenu.ShowAtPointer(menu =>
        {
            foreach (var brush in map.ActiveBrushes)
                if (brush is { Id: > 0 } && brush.Id != _ruleTerrain)
                    menu.Item($"{brush.Id}  ·  {brush.Name}", () => SelectPeer(brush.Id), on: brush.Id == _peer);
        });
    }

    private void PeerButton(Paper paper, string key, int target, string label, string tip, float width)
    {
        bool active = !_eraseRules && target == _peer;
        paper.Box(key).Size(width, 25).Rounded(4).Clip()
            .BackgroundColor(PeerColor(target)).BorderWidth(active ? 2 : 0).BorderColor(White)
            .Text(label, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(White).Alignment(TextAlignment.MiddleCenter).Tooltip(tip)
            .OnClick((this, target), static (s, _) => s.Item1.SelectPeer(s.target));
    }

    private void DrawPeerTools(Paper paper, Tilemap map, float width)
    {
        var brushes = map.ActiveBrushes;
        var selected = FindTerrain(brushes, _peer);
        if (_peer > 0 && selected == null) SelectPeer(Same);
        using var row = paper.Row("tile_peers").Width(width).Height(31).ChildLeft(7).RowBetween(5).Enter();
        Caption(paper, "peer_label", Ui("接边", "Edges"), 48);
        PeerButton(paper, "peer_same", Same, Ui("同类", "Same"), Ui("连接中心地形", "Match the center terrain"), 50);
        PeerButton(paper, "peer_other", Different, Ui("不同", "Other"), Ui("非中心地形，包含空格", "Anything except the center terrain"), 50);
        PeerButton(paper, "peer_empty", TerrainNeighbours.Empty, Ui("空格", "Empty"), Ui("只匹配没有图块的格子", "Match only an empty cell"), 52);
        PeerButton(paper, "peer_any", TerrainNeighbours.Any, Ui("任意", "Any"), Ui("忽略这个方向", "Ignore this direction"), 44);

        int count = 0;
        for (int i = 0; i < brushes.Count; i++)
            if (brushes[i] is { Id: > 0 } brush && brush.Id != _ruleTerrain) count++;
        float chip = width < 464 ? 63 : 86;
        int capacity = Math.Clamp((int)((width - 282) / (chip + 5)), 1, PeerSlots.Length);
        bool overflow = count > capacity;
        int limit = overflow ? capacity - 1 : count;
        int slot = 0;
        bool visible = false;
        for (int i = 0; i < brushes.Count && slot < limit; i++)
        {
            if (brushes[i] is not { Id: > 0 } brush || brush.Id == _ruleTerrain) continue;
            PeerButton(paper, PeerSlots[slot++], brush.Id, PeerLabel(brush), PeerLabel(brush), chip);
            if (brush.Id == _peer) visible = true;
        }
        if (overflow)
        {
            bool active = selected != null && !visible;
            Button(paper, "peer_more", active ? PeerLabel(selected!) : Ui("更多…", "More..."), chip,
                Ui("按名称和编号选择相邻地形", "Choose a neighbor by name and ID"), PeerMenu, active);
        }
    }
}
