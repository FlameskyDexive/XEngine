using System;
using System.Collections.Generic;

using XEngine.Editor.GUI.Panels;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Core;

/// <summary>Owns only presentation changes introduced by the current Play transition.</summary>
internal sealed class EditorPlayViewState
{
    private DockPanel? _gamePanel;
    private DockPanel? _appliedGamePanel;
    private DockPanel? _previousTab;
    private DockPanel? _previousFocus;
    private int? _previousFrontHostId;
    private readonly List<GameViewPanel> _gameViews = new();
    private readonly Dictionary<DockPanel, DockPanel?> _previousTabs = new();
    private DockSpace? _playMaximum;
    private long _playVersion;
    private bool _manualMaximum;
    private bool _applied;

    internal void Capture(EditorWorkspace workspace, Type gamePanelType)
    {
        _gamePanel = _previousTab = null;
        _appliedGamePanel = null;
        _gameViews.Clear();
        _previousTabs.Clear();
        _playMaximum = null;
        _applied = false;
        _previousFocus = DockSpace.FocusedPanel;
        _previousFrontHostId = workspace.Hosts.Count == 0 ? null : workspace.Hosts[^1].Id;
        _manualMaximum = HasAnyMaximizedHost(workspace);
        for (int i = 0; i < workspace.Hosts.Count; i++)
        {
            DockSpace dock = workspace.Hosts[i].DockSpace;
            CaptureNode(dock.Root, gamePanelType);
            for (int j = 0; j < dock.FloatingWindows.Count; j++)
                CaptureNode(dock.FloatingWindows[j].Node, gamePanelType);
        }
    }

    private void CaptureNode(DockNode? node, Type type)
    {
        if (node == null) return;
        if (node.IsLeaf)
        {
            if (node.Tabs is not { Count: > 0 } tabs) return;
            DockPanel previousTab = tabs[Math.Clamp(node.ActiveTabIndex, 0, tabs.Count - 1)];
            for (int i = 0; i < tabs.Count; i++)
            {
                DockPanel panel = tabs[i];
                if (panel.GetType() != type) continue;
                _gamePanel ??= panel;
                _previousTabs[panel] = previousTab;
                if (panel is GameViewPanel gameView) _gameViews.Add(gameView);
            }
        }
        else { CaptureNode(node.ChildA, type); CaptureNode(node.ChildB, type); }
    }

    internal void Apply(EditorWorkspace workspace, bool focus, bool maximize)
        => ApplyTarget(workspace, _gamePanel, focus, maximize);

    internal void ApplyForGameViews(EditorWorkspace workspace, bool captureRequested)
    {
        GameViewPanel? target = null;
        for (int i = 0; i < _gameViews.Count; i++)
        {
            if (_gameViews[i].PlayFocus != PlayFocusMode.Maximized) continue;
            target = _gameViews[i];
            break;
        }

        if (target == null && DockSpace.FocusedPanel is GameViewPanel focused
            && IsCapturedGameView(focused) && focused.PlayFocus == PlayFocusMode.Focused)
            target = focused;

        if (target == null)
        {
            for (int i = 0; i < _gameViews.Count; i++)
            {
                if (_gameViews[i].PlayFocus != PlayFocusMode.Focused) continue;
                target = _gameViews[i];
                break;
            }
        }

        if (captureRequested && target == null)
        {
            GameViewPanel? active = GameViewPanel.ActiveInstance;
            target = active != null && IsCapturedGameView(active)
                ? active
                : _gameViews.Count > 0 ? _gameViews[0] : null;
        }

        bool maximize = !captureRequested && target?.PlayFocus == PlayFocusMode.Maximized;
        bool focus = target != null && (captureRequested || target.PlayFocus != PlayFocusMode.Unfocused);
        ApplyTarget(workspace, target, focus, maximize);
    }

    private bool IsCapturedGameView(GameViewPanel panel)
    {
        for (int i = 0; i < _gameViews.Count; i++)
            if (ReferenceEquals(_gameViews[i], panel)) return true;
        return false;
    }

    private static bool HasAnyMaximizedHost(EditorWorkspace workspace)
    {
        for (int i = 0; i < workspace.Hosts.Count; i++)
            if (workspace.Hosts[i].DockSpace.MaximizedPanel != null) return true;
        return false;
    }

    private void ApplyTarget(EditorWorkspace workspace, DockPanel? target, bool focus, bool maximize)
    {
        // Scene-load callbacks can establish a manual maximum after Capture.
        if (HasAnyMaximizedHost(workspace)) _manualMaximum = true;
        if (_manualMaximum || (!focus && !maximize) || target == null) return;
        EditorSurfaceHost? host = workspace.FindOwner(target);
        DockNode? leaf = workspace.FindPanelLeaf(target);
        if (host == null || leaf?.Tabs == null) return;
        _applied = true;
        _appliedGamePanel = target;
        _previousTabs.TryGetValue(target, out _previousTab);
        leaf.ActiveTabIndex = leaf.Tabs.IndexOf(target);
        DockSpace.SetFocusedPanel(target);
        workspace.BringToFront(host.Id);
        if (maximize && host.DockSpace.TryMaximizePanel(target))
        {
            _playMaximum = host.DockSpace;
            _playVersion = _playMaximum.PresentationVersion;
        }
    }

    internal void Restore(EditorWorkspace workspace)
    {
        bool unchanged = _playMaximum == null || (_playMaximum.PresentationVersion == _playVersion
            && ReferenceEquals(_playMaximum.MaximizedPanel, _appliedGamePanel));
        if (_playMaximum != null && unchanged) _playMaximum.RestoreMaximizedPanel();
        if (_applied && !_manualMaximum && unchanged && !HasAnyMaximizedHost(workspace))
        {
            DockNode? leaf = _previousTab == null ? null : workspace.FindPanelLeaf(_previousTab);
            if (leaf?.Tabs != null) leaf.ActiveTabIndex = leaf.Tabs.IndexOf(_previousTab!);
            if (_previousFocus != null && workspace.FindOwner(_previousFocus) != null)
                DockSpace.SetFocusedPanel(_previousFocus);
            if (_previousFrontHostId is int hostId && workspace.FindHost(hostId) != null)
                workspace.BringToFront(hostId);
        }
        _gamePanel = _appliedGamePanel = _previousTab = _previousFocus = null;
        _previousFrontHostId = null;
        _gameViews.Clear();
        _previousTabs.Clear();
        _playMaximum = null;
        _manualMaximum = false;
        _applied = false;
    }
}
