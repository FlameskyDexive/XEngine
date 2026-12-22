// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;

using FairyGUI;

using ModelContextProtocol.Server;

using XEngine.Ai.Server;
using XEngine.Editor.Core;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.FairyGUI.Editor;

/// <summary>
/// In-process MCP tools for inspecting and driving live FairyGUI stages, panels, controllers, and
/// transitions. Automatically discovered by <c>McpToolAssemblyScan</c> when
/// <c>com.xengine.fairygui</c> Editor is loaded.
/// </summary>
[McpServerToolType]
public static class FairyGuiRuntimeTools
{
    [McpServerTool(Name = "runtime_fairygui_state", UseStructuredContent = true)]
    [Description("Live FairyGUI runtime snapshot: Stage dimensions, content scale factor, loaded UIPackages, GRoot child count, and active UIPanel/UIPainter components in the current scene.")]
    public static Task<FairyGuiStateResult> FairyGuiState(MainThreadDispatcher dispatcher)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            List<UIPackage> packages = UIPackage.GetPackages();
            List<FairyPackageSummary> pkgSummaries = new(packages.Count);
            for (int i = 0; i < packages.Count; i++)
            {
                UIPackage pkg = packages[i];
                pkgSummaries.Add(new FairyPackageSummary(pkg.id, pkg.name, pkg.GetItems().Count));
            }

            List<FairyPanelSummary> panels = new();
            Scene? scene = Scene.Current;
            if (scene != null)
            {
                foreach (GameObject go in scene.AllObjects)
                {
                    UIPanel? panel = go.GetComponent<UIPanel>();
                    if (panel != null)
                    {
                        panels.Add(new FairyPanelSummary(
                            go.Name,
                            go.Identifier.ToString(),
                            panel.packageName,
                            panel.componentName,
                            panel.renderMode.ToString(),
                            panel.sortingOrder,
                            panel.ui != null));
                    }
                }
            }

            int stageW = Stage.HasInstance ? Stage.inst.stageWidth : 0;
            int stageH = Stage.HasInstance ? Stage.inst.stageHeight : 0;
            float scaleFactor = UIContentScaler.scaleFactor;
            int grootChildren = Stage.HasInstance ? GRoot.inst.numChildren : 0;

            return new FairyGuiStateResult(true, stageW, stageH, scaleFactor, grootChildren, pkgSummaries, panels, null);
        });

    [McpServerTool(Name = "runtime_fairygui_tree", UseStructuredContent = true)]
    [Description("Dump the FairyGUI GObject hierarchy for a UIPanel (by GameObject Guid or active selection) or GRoot.inst when omitted.")]
    public static Task<FairyGuiTreeResult> FairyGuiTree(
        MainThreadDispatcher dispatcher,
        [Description("Optional UIPanel GameObject Identifier (Guid). Omit to inspect active selection or GRoot.inst.")] string? identifier = null,
        [Description("Maximum recursion depth (default 6).")] int maxDepth = 6)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            GComponent? root = ResolveRootComponent(identifier, out string? rootLabel, out string? error);
            if (root == null)
                return new FairyGuiTreeResult(false, rootLabel, null, error);

            FairyNodeSummary tree = SnapshotNode(root, 0, Math.Clamp(maxDepth, 1, 16));
            return new FairyGuiTreeResult(true, rootLabel, tree, null);
        });

    [McpServerTool(Name = "runtime_fairygui_set_controller", UseStructuredContent = true)]
    [Description("Set a named FairyGUI Controller to a target page name (or numeric index string) on a live UIPanel or GRoot child.")]
    public static Task<FairyGuiActionResult> SetController(
        MainThreadDispatcher dispatcher,
        [Description("Controller name.")] string controllerName,
        [Description("Target page name (or integer page index).")] string page,
        [Description("Optional UIPanel GameObject Identifier (Guid).")] string? identifier = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            GComponent? root = ResolveRootComponent(identifier, out string? rootLabel, out string? error);
            if (root == null)
                return new FairyGuiActionResult(false, rootLabel, error);

            Controller? ctrl = FindControllerRecursive(root, controllerName);
            if (ctrl == null)
                return new FairyGuiActionResult(false, rootLabel, $"Controller '{controllerName}' not found under '{rootLabel}'.");

            if (int.TryParse(page, out int idx) && idx >= 0 && idx < ctrl.pageCount)
                ctrl.selectedIndex = idx;
            else
                ctrl.selectedPage = page;

            return new FairyGuiActionResult(true, rootLabel, null);
        });

    [McpServerTool(Name = "runtime_fairygui_play_transition", UseStructuredContent = true)]
    [Description("Play a named FairyGUI Transition on a live UIPanel or GRoot component.")]
    public static Task<FairyGuiActionResult> PlayTransition(
        MainThreadDispatcher dispatcher,
        [Description("Transition name.")] string transitionName,
        [Description("Times to play (default 1; -1 for infinite loop).")] int times = 1,
        [Description("Optional UIPanel GameObject Identifier (Guid).")] string? identifier = null)
        => dispatcher.InvokeOnMainThreadAsync(() =>
        {
            GComponent? root = ResolveRootComponent(identifier, out string? rootLabel, out string? error);
            if (root == null)
                return new FairyGuiActionResult(false, rootLabel, error);

            Transition? trans = FindTransitionRecursive(root, transitionName);
            if (trans == null)
                return new FairyGuiActionResult(false, rootLabel, $"Transition '{transitionName}' not found under '{rootLabel}'.");

            trans.Play(times, 0f, null);
            return new FairyGuiActionResult(true, rootLabel, null);
        });

    private static GComponent? ResolveRootComponent(string? identifier, out string? label, out string? error)
    {
        label = null;
        error = null;

        GameObject? go = null;
        if (!string.IsNullOrEmpty(identifier))
        {
            if (!Guid.TryParse(identifier, out Guid guid))
            {
                error = $"Invalid identifier: {identifier}";
                return null;
            }
            go = Scene.Current?.FindObjectByIdentifier<GameObject>(guid);
            if (go == null)
            {
                error = $"GameObject '{identifier}' not found in the current scene.";
                return null;
            }
        }
        else if (Selection.ActiveObject is GameObject selected)
        {
            go = selected;
        }

        if (go != null)
        {
            label = go.Name;
            UIPanel? panel = go.GetComponent<UIPanel>();
            if (panel != null)
            {
                if (panel.ui == null)
                {
                    error = $"UIPanel '{go.Name}' has no created UI component.";
                    return null;
                }
                return panel.ui;
            }

            UIPainter? painter = go.GetComponent<UIPainter>();
            if (painter != null)
            {
                if (painter.ui == null)
                {
                    error = $"UIPainter '{go.Name}' has no created UI component.";
                    return null;
                }
                return painter.ui;
            }

            if (!string.IsNullOrEmpty(identifier))
            {
                error = $"GameObject '{go.Name}' has neither UIPanel nor UIPainter.";
                return null;
            }
        }

        if (!Stage.HasInstance)
        {
            error = "FairyGUI Stage is not initialized.";
            return null;
        }

        label = "GRoot";
        return GRoot.inst;
    }

    private static FairyNodeSummary SnapshotNode(GObject obj, int depth, int maxDepth)
    {
        List<string>? controllers = null;
        List<FairyNodeSummary>? children = null;
        if (obj is GComponent comp)
        {
            if (comp.Controllers.Count > 0)
            {
                controllers = new List<string>(comp.Controllers.Count);
                for (int i = 0; i < comp.Controllers.Count; i++)
                {
                    Controller c = comp.Controllers[i];
                    controllers.Add($"{c.name}={c.selectedPage}({c.selectedIndex})");
                }
            }

            if (depth < maxDepth && comp.numChildren > 0)
            {
                children = new List<FairyNodeSummary>(comp.numChildren);
                for (int i = 0; i < comp.numChildren; i++)
                    children.Add(SnapshotNode(comp.GetChildAt(i), depth + 1, maxDepth));
            }
        }

        return new FairyNodeSummary(
            obj.name ?? string.Empty,
            obj.GetType().Name,
            obj.x,
            obj.y,
            obj.width,
            obj.height,
            obj.visible,
            obj.text,
            controllers,
            children);
    }

    private static Controller? FindControllerRecursive(GComponent comp, string name)
    {
        Controller? direct = comp.GetController(name);
        if (direct != null)
            return direct;

        for (int i = 0; i < comp.numChildren; i++)
        {
            if (comp.GetChildAt(i) is GComponent child)
            {
                Controller? found = FindControllerRecursive(child, name);
                if (found != null)
                    return found;
            }
        }
        return null;
    }

    private static Transition? FindTransitionRecursive(GComponent comp, string name)
    {
        Transition? direct = comp.GetTransition(name);
        if (direct != null)
            return direct;

        for (int i = 0; i < comp.numChildren; i++)
        {
            if (comp.GetChildAt(i) is GComponent child)
            {
                Transition? found = FindTransitionRecursive(child, name);
                if (found != null)
                    return found;
            }
        }
        return null;
    }

    public sealed record FairyPackageSummary(string Id, string Name, int ItemCount);

    public sealed record FairyPanelSummary(
        string ObjectName, string ObjectGuid, string PackageName, string ComponentName,
        string RenderMode, int SortingOrder, bool Loaded);

    public sealed record FairyGuiStateResult(
        bool Succeeded, int StageWidth, int StageHeight, float ScaleFactor, int GRootChildren,
        List<FairyPackageSummary>? Packages, List<FairyPanelSummary>? Panels, string? Error);

    public sealed record FairyNodeSummary(
        string Name, string Type, float X, float Y, float Width, float Height,
        bool Visible, string? Text, List<string>? Controllers, List<FairyNodeSummary>? Children);

    public sealed record FairyGuiTreeResult(
        bool Succeeded, string? RootName, FairyNodeSummary? Root, string? Error);

    public sealed record FairyGuiActionResult(bool Succeeded, string? RootName, string? Error);
}
