// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.OrigamiUI;

/// <summary>
/// Describes a tooltip's content. Supports plain text, title + description,
/// icon, shortcut hint, and fully custom draw callbacks.
/// </summary>
public sealed class TooltipContent
{
    public string Text = "";
    public string? Title;
    public string? Icon;
    public string? Shortcut;
    public Action<Paper>? CustomDraw;
    public float MaxWidth = 200f;

    public TooltipContent() { }
    public TooltipContent(string text) => Text = text;
}

/// <summary>
/// Static tooltip system for Origami. One tooltip visible at a time.
/// Hover delay, smart positioning, rich content support.
/// Call <see cref="Draw"/> once per frame at the end of your UI pass.
/// </summary>
public static class TooltipSystem
{
    private enum WakeKind : byte { None, Immediate, Deadline }

    private readonly struct Candidate
    {
        public readonly int ElementId;
        public readonly int ElementIndex;
        public readonly int Depth;
        public readonly bool Hooked;
        public readonly bool RequiresHoveredTarget;
        public readonly TooltipContent? Content;
        public readonly string? Title;
        public readonly string? Text;

        public Candidate(int elementId, int elementIndex, int depth, bool hooked,
            bool requiresHoveredTarget, TooltipContent content)
        {
            ElementId = elementId;
            ElementIndex = elementIndex;
            Depth = depth;
            Hooked = hooked;
            RequiresHoveredTarget = requiresHoveredTarget;
            Content = content;
            Title = null;
            Text = null;
        }

        public Candidate(int elementId, int elementIndex, int depth, bool hooked,
            bool requiresHoveredTarget, string? title, string? text)
        {
            ElementId = elementId;
            ElementIndex = elementIndex;
            Depth = depth;
            Hooked = hooked;
            RequiresHoveredTarget = requiresHoveredTarget;
            Content = null;
            Title = title;
            Text = text;
        }
    }

    private readonly struct ContentSnapshot
    {
        public readonly string? Title;
        public readonly string? Text;
        public readonly string? Icon;
        public readonly string? Shortcut;
        public readonly float MaxWidth;
        public readonly bool HasCustomDraw;
        public readonly bool CanCompareCustomDraw;
        public readonly Action<Paper>? CustomDraw;
        public readonly object? CustomDrawIdentity;

        public ContentSnapshot(TooltipContent content)
        {
            Title = content.Title;
            Text = content.Text;
            Icon = content.Icon;
            Shortcut = content.Shortcut;
            MaxWidth = content.MaxWidth;
            Action<Paper>? customDraw = content.CustomDraw;
            HasCustomDraw = customDraw != null;
            CanCompareCustomDraw = true;
            CustomDraw = customDraw;
            CustomDrawIdentity = GetCustomDrawIdentity(customDraw);
        }

        private ContentSnapshot(string? title, string? text, string? icon, string? shortcut,
            float maxWidth, bool hasCustomDraw, bool canCompareCustomDraw, Action<Paper>? customDraw,
            object? customDrawIdentity)
        {
            Title = title;
            Text = text;
            Icon = icon;
            Shortcut = shortcut;
            MaxWidth = maxWidth;
            HasCustomDraw = hasCustomDraw;
            CanCompareCustomDraw = canCompareCustomDraw;
            CustomDraw = customDraw;
            CustomDrawIdentity = customDrawIdentity;
        }

        public ContentSnapshot WithoutCustomDrawReference()
            => CustomDraw == null ? this
                : new ContentSnapshot(Title, Text, Icon, Shortcut, MaxWidth,
                    HasCustomDraw, canCompareCustomDraw: false, customDraw: null,
                    customDrawIdentity: CustomDrawIdentity);

        public bool Matches(Candidate candidate)
        {
            if (candidate.Content is { } content)
                return string.Equals(Title, content.Title, StringComparison.Ordinal)
                    && string.Equals(Text, content.Text, StringComparison.Ordinal)
                    && string.Equals(Icon, content.Icon, StringComparison.Ordinal)
                    && string.Equals(Shortcut, content.Shortcut, StringComparison.Ordinal)
                    && MaxWidth.Equals(content.MaxWidth)
                    && HasCustomDraw == (content.CustomDraw != null)
                    && (CanCompareCustomDraw
                        ? Equals(CustomDraw, content.CustomDraw)
                        : ReferenceEquals(CustomDrawIdentity, GetCustomDrawIdentity(content.CustomDraw)));

            return string.Equals(Title, candidate.Title, StringComparison.Ordinal)
                && string.Equals(Text, candidate.Text ?? string.Empty, StringComparison.Ordinal)
                && Icon == null && Shortcut == null
                && MaxWidth.Equals(200f) && !HasCustomDraw;
        }
    }

    private sealed class SurfaceState
    {
        public bool Enabled = true;
        public bool HasActive;
        public Candidate Active;
        public long HoverStartedAt;
        public long FrameTimestamp;
        public bool FrameOpen;
        public bool FrameBegun;
        public bool FrameDrewTooltip;
        public bool LastPresentedTooltip;
        public Candidate DrawCandidate;
        public bool HasDrawCandidate;
        public Candidate EventCandidate;
        public bool HasEventCandidate;
        public WakeKind PendingWake;
        public WakeKind FrameWake;
        public bool WakeDelivered;
        public int FailedDeadlineAttempts;
        public int FailedImmediateAttempts;
        public bool HasLastHoveredId;
        public int LastHoveredId;
        public TooltipContent? TextContent;
        public ContentSnapshot LastDrawnContent;
        public bool HasLastDrawnContent;
    }

    private const int MaxWakeAttempts = 2;
    private static readonly ConditionalWeakTable<Paper, SurfaceState> s_surfaces = new();
    private static readonly ConditionalWeakTable<Action<Paper>, object> s_customDrawIdentities = new();
    private static Candidate s_legacyPending;
    private static bool s_hasLegacyPending;
    private static long s_legacyStartedAt;
    private static float _showDelay = 0.5f;

    public static float ShowDelay
    {
        get => _showDelay;
        set => _showDelay = float.IsFinite(value) ? MathF.Max(0f, value) : 0f;
    }

    public static void Hover(int elementId, TooltipContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (Origami.ActivePaper is { } paper)
        {
            Hover(paper, elementId, content);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (!s_hasLegacyPending || s_legacyPending.ElementId != elementId)
            s_legacyStartedAt = now;
        s_legacyPending = new Candidate(elementId, -1, 0, false, requiresHoveredTarget: false, content);
        s_hasLegacyPending = true;
    }

    public static void Hover(int elementId, string text)
    {
        if (Origami.ActivePaper is { } paper)
        {
            Hover(paper, elementId, text);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (!s_hasLegacyPending || s_legacyPending.ElementId != elementId)
            s_legacyStartedAt = now;
        s_legacyPending = new Candidate(elementId, -1, 0, false, requiresHoveredTarget: false,
            title: null, text: text);
        s_hasLegacyPending = true;
    }

    /// <summary>Register a draw-time tooltip on the currently active Paper surface.</summary>
    public static void Hover(Paper paper, int elementId, TooltipContent content)
    {
        ArgumentNullException.ThrowIfNull(paper);
        ArgumentNullException.ThrowIfNull(content);
        OfferDrawCandidate(paper, CreateManualCandidate(paper, elementId, content));
    }

    public static void Hover(Paper paper, int elementId, string text)
    {
        ArgumentNullException.ThrowIfNull(paper);
        OfferDrawCandidate(paper, CreateManualTextCandidate(paper, elementId, title: null, text));
    }

    /// <summary>Register a manual tooltip for an exact element handle.</summary>
    public static void Hover(ElementHandle target, TooltipContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!target.IsValid) return;
        OfferDrawCandidate(target.Owner, CreateCandidate(target, content, requiresHoveredTarget: false));
    }

    internal static void HoverAt(ElementHandle target, TooltipContent content, long nowTicks)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!target.IsValid) return;
        Paper paper = target.Owner;
        Candidate candidate = CreateCandidate(target, content, requiresHoveredTarget: true);
        OfferEventCandidate(paper, candidate, nowTicks);
    }

    internal static void HoverText(ElementHandle target, string? title, string text)
        => HoverTextAt(target, title, text, Stopwatch.GetTimestamp());

    internal static void HoverTextAt(ElementHandle target, string? title, string text, long nowTicks)
    {
        if (!target.IsValid) return;
        Paper paper = target.Owner;
        Candidate candidate = CreateTextCandidate(target, title, text, requiresHoveredTarget: true);
        OfferEventCandidate(paper, candidate, nowTicks);
    }

    private static void OfferEventCandidate(Paper paper, Candidate candidate, long nowTicks)
    {
        SurfaceState state = GetState(paper);
        if (!state.Enabled) return;
        if (state.FrameOpen)
        {
            if (!state.HasEventCandidate || IsPreferred(paper, candidate, state.EventCandidate))
            {
                state.EventCandidate = candidate;
                state.HasEventCandidate = true;
            }
        }
        else
            SetActive(state, candidate, nowTicks);
    }

    internal static void HoverFromDraw(ElementHandle target, string text)
    {
        if (!target.IsValid) return;
        OfferDrawCandidate(target.Owner,
            CreateTextCandidate(target, title: null, text, requiresHoveredTarget: false));
    }

    internal static void BeginFrame(Paper paper)
        => BeginFrameAt(paper, Stopwatch.GetTimestamp());

    internal static void BeginFrameAt(Paper paper, long nowTicks)
    {
        SurfaceState state = GetState(paper);
        if (state.FrameOpen)
            CompletePaperFrameAt(paper, nowTicks);

        if (s_hasLegacyPending)
        {
            SetActive(state, s_legacyPending, s_legacyStartedAt);
            s_legacyPending = default;
            s_hasLegacyPending = false;
        }

        state.FrameTimestamp = nowTicks;
        state.FrameOpen = true;
        state.FrameBegun = true;
        state.FrameDrewTooltip = false;
        state.FrameWake = state.PendingWake;
        state.PendingWake = WakeKind.None;
        state.WakeDelivered = false;
        ClearFrameCandidates(state);
    }

    internal static bool CompletePaperFrame(Paper paper, bool allowContentFollowUp = false)
        => CompletePaperFrameAt(paper, Stopwatch.GetTimestamp(), allowContentFollowUp);

    internal static bool CompletePaperFrameAt(Paper paper, long nowTicks, bool allowContentFollowUp = false)
    {
        if (!s_surfaces.TryGetValue(paper, out SurfaceState? state) || !state.FrameOpen)
            return false;

        state.FrameOpen = false;
        bool hasCandidate = state.HasDrawCandidate;
        Candidate selected = state.DrawCandidate;
        if (state.HasEventCandidate && (!hasCandidate || IsPreferred(paper, state.EventCandidate, selected)))
        {
            selected = state.EventCandidate;
            hasCandidate = true;
        }

        bool selectedIsValid = hasCandidate
            && (!selected.RequiresHoveredTarget || paper.IsElementHovered(selected.ElementId));
        bool activeChanged;
        if (state.Enabled && selectedIsValid)
            activeChanged = SetActive(state, selected, nowTicks);
        else if (state.Enabled && state.HasActive && !state.Active.RequiresHoveredTarget
            && state.Active.ElementIndex >= 0 && paper.IsElementHovered(state.Active.ElementId))
            activeChanged = false;
        else
            activeChanged = ClearActive(state);

        int hoveredId = paper.HoveredElementId;
        bool hoverChanged = !state.HasLastHoveredId
            ? hoveredId != 0
            : hoveredId != state.LastHoveredId;
        state.HasLastHoveredId = true;
        state.LastHoveredId = hoveredId;

        bool wasVisible = state.LastPresentedTooltip || state.FrameDrewTooltip;
        bool contentChanged = wasVisible && state.HasActive && state.HasLastDrawnContent
            && !state.LastDrawnContent.Matches(state.Active);
        if (hoverChanged || (activeChanged && wasVisible) || (contentChanged && allowContentFollowUp))
            QueueWake(state, WakeKind.Immediate);

        // Keep the callback identity only across drawing and this frame's candidate comparison.
        // Captured objects must not stay rooted on an idle surface after a same-target content
        // replacement whose settle frame was intentionally deferred.
        if (state.HasLastDrawnContent)
            state.LastDrawnContent = state.LastDrawnContent.WithoutCustomDrawReference();

        // Candidate structs own references to TooltipContent callbacks and assets. The selected
        // candidate has already been copied into Active when appropriate; do not retain candidates
        // that lost arbitration or belonged to a completed frame on a long-lived Paper surface.
        ClearFrameCandidates(state);
        return DispatchWake(state, nowTicks);
    }

    /// <summary>Checks a Paper's on-demand tooltip timer and queues at most one presentation request.</summary>
    internal static bool TryRequestFrame(Paper paper)
        => TryRequestFrameAt(paper, Stopwatch.GetTimestamp());

    internal static bool TryRequestFrameAt(Paper paper, long nowTicks)
    {
        if (!s_surfaces.TryGetValue(paper, out SurfaceState? state)) return false;
        if (state.Enabled && state.HasActive && !state.LastPresentedTooltip
            && state.FailedDeadlineAttempts < MaxWakeAttempts
            && DelayElapsed(state.HoverStartedAt, nowTicks))
            QueueWake(state, WakeKind.Deadline);

        return DispatchWake(state, nowTicks);
    }

    /// <summary>Reports whether the frame containing this Paper reached its presentation surface.</summary>
    internal static void NotifyPresentation(Paper paper, bool presented)
    {
        if (!s_surfaces.TryGetValue(paper, out SurfaceState? state)) return;
        WakeKind frameWake = state.FrameWake;
        state.FrameWake = WakeKind.None;
        if (!state.FrameBegun && frameWake == WakeKind.None
            && state.PendingWake != WakeKind.None && state.WakeDelivered)
        {
            frameWake = state.PendingWake;
            state.PendingWake = WakeKind.None;
            state.WakeDelivered = false;
        }
        state.FrameBegun = false;

        if (presented)
        {
            state.LastPresentedTooltip = state.FrameDrewTooltip;
            if (frameWake == WakeKind.Deadline)
            {
                if (state.FrameDrewTooltip)
                    state.FailedDeadlineAttempts = 0;
                else
                    RecordFailedWake(state, frameWake);
            }
            if (frameWake == WakeKind.Immediate)
                state.FailedImmediateAttempts = 0;
        }
        else if (frameWake != WakeKind.None)
            RecordFailedWake(state, frameWake);

        state.FrameDrewTooltip = false;
    }

    internal static bool SetSurfaceFocused(Paper paper, bool focused)
    {
        SurfaceState state = GetState(paper);
        if (state.Enabled == focused) return false;
        state.Enabled = focused;
        if (focused) return false;

        bool needsRepaint = state.LastPresentedTooltip || state.FrameDrewTooltip;
        ClearActive(state);
        ClearFrameCandidates(state);
        state.FrameOpen = false;
        if (needsRepaint)
            QueueWake(state, WakeKind.Immediate);
        return needsRepaint;
    }

    internal static void ReleaseSurface(Paper paper)
    {
        s_surfaces.Remove(paper);
        Origami.NotifySurfaceReleased(paper);
    }

    private static SurfaceState GetState(Paper paper)
        => s_surfaces.GetValue(paper, static _ => new SurfaceState());

    private static object? GetCustomDrawIdentity(Action<Paper>? customDraw)
        => customDraw == null ? null
            : s_customDrawIdentities.GetValue(customDraw, static _ => new object());

    private static void ClearFrameCandidates(SurfaceState state)
    {
        state.DrawCandidate = default;
        state.HasDrawCandidate = false;
        state.EventCandidate = default;
        state.HasEventCandidate = false;
    }

    private static Candidate CreateManualCandidate(Paper paper, int elementId, TooltipContent content)
    {
        ElementHandle target = default;
        if (ReferenceEquals(Origami.ActivePaper, paper))
        {
            ElementHandle current = paper.CurrentParent;
            if (current.IsValid && current.Data.ID == elementId)
                target = current;
        }
        if (!target.IsValid)
            target = paper.FindElementByID(elementId);
        return target.IsValid && target.Data.ID == elementId
            ? CreateCandidate(target, content, requiresHoveredTarget: false)
            : new Candidate(elementId, -1, 0, false, requiresHoveredTarget: false, content);
    }

    private static Candidate CreateManualTextCandidate(Paper paper, int elementId, string? title, string? text)
    {
        ElementHandle target = default;
        if (ReferenceEquals(Origami.ActivePaper, paper))
        {
            ElementHandle current = paper.CurrentParent;
            if (current.IsValid && current.Data.ID == elementId)
                target = current;
        }
        if (!target.IsValid)
            target = paper.FindElementByID(elementId);
        return target.IsValid && target.Data.ID == elementId
            ? CreateTextCandidate(target, title, text, requiresHoveredTarget: false)
            : new Candidate(elementId, -1, 0, false, requiresHoveredTarget: false, title, text);
    }

    private static Candidate CreateCandidate(ElementHandle target, TooltipContent content, bool requiresHoveredTarget)
    {
        int depth = 0;
        for (ElementHandle current = target; current.IsValid && depth < 1024; current = current.GetParentHandle())
            depth++;
        return new Candidate(target.Data.ID, target.Index, depth, target.Data.IsHookedToParent,
            requiresHoveredTarget, content);
    }

    private static Candidate CreateTextCandidate(ElementHandle target, string? title, string? text,
        bool requiresHoveredTarget)
    {
        int depth = 0;
        for (ElementHandle current = target; current.IsValid && depth < 1024; current = current.GetParentHandle())
            depth++;
        return new Candidate(target.Data.ID, target.Index, depth, target.Data.IsHookedToParent,
            requiresHoveredTarget, title, text);
    }

    private static void OfferDrawCandidate(Paper paper, Candidate candidate)
    {
        SurfaceState state = GetState(paper);
        if (!state.Enabled) return;
        if (state.FrameOpen)
        {
            if (!state.HasDrawCandidate || IsPreferred(paper, candidate, state.DrawCandidate))
            {
                state.DrawCandidate = candidate;
                state.HasDrawCandidate = true;
            }
        }
        else
            SetActive(state, candidate, Stopwatch.GetTimestamp());
    }

    private static bool IsPreferred(Paper paper, Candidate candidate, Candidate current)
    {
        bool candidateDirect = candidate.ElementId == paper.HoveredElementId;
        bool currentDirect = current.ElementId == paper.HoveredElementId;
        if (candidateDirect != currentDirect) return candidateDirect;
        if (candidate.Depth != current.Depth) return candidate.Depth > current.Depth;
        if (candidate.Hooked != current.Hooked) return candidate.Hooked;
        if (candidate.ElementIndex != current.ElementIndex)
            return candidate.ElementIndex >= 0 && (current.ElementIndex < 0 || candidate.ElementIndex < current.ElementIndex);
        return false;
    }

    private static bool SetActive(SurfaceState state, Candidate candidate, long nowTicks)
    {
        if (state.HasActive && SameTarget(state.Active, candidate))
        {
            bool contentRepresentationChanged = (state.Active.Content == null) != (candidate.Content == null);
            state.Active = candidate;
            if (contentRepresentationChanged)
                ClearCachedText(state);
            return false;
        }

        bool wasVisible = state.LastPresentedTooltip || state.FrameDrewTooltip;
        ClearCachedText(state);
        ClearDrawnContent(state);
        state.Active = candidate;
        state.HasActive = true;
        state.HoverStartedAt = nowTicks;
        state.FailedDeadlineAttempts = 0;
        state.FailedImmediateAttempts = 0;
        if (state.PendingWake == WakeKind.Deadline)
        {
            state.PendingWake = WakeKind.None;
            state.WakeDelivered = false;
        }
        if (wasVisible) QueueWake(state, WakeKind.Immediate);
        return true;
    }

    private static bool SameTarget(Candidate left, Candidate right)
        => left.ElementIndex >= 0 && right.ElementIndex >= 0
            ? left.ElementIndex == right.ElementIndex && left.ElementId == right.ElementId
            : left.ElementId == right.ElementId;

    private static bool ClearActive(SurfaceState state)
    {
        if (!state.HasActive) return false;
        state.HasActive = false;
        state.Active = default;
        state.HoverStartedAt = 0;
        ClearCachedText(state);
        ClearDrawnContent(state);
        state.FailedDeadlineAttempts = 0;
        if (state.PendingWake == WakeKind.Deadline)
        {
            state.PendingWake = WakeKind.None;
            state.WakeDelivered = false;
        }
        return true;
    }

    private static void ClearCachedText(SurfaceState state)
    {
        if (state.TextContent == null) return;
        state.TextContent.Title = null;
        state.TextContent.Text = string.Empty;
        state.TextContent.Icon = null;
        state.TextContent.Shortcut = null;
        state.TextContent.CustomDraw = null;
        state.TextContent.MaxWidth = 200f;
    }

    private static void ClearDrawnContent(SurfaceState state)
    {
        state.LastDrawnContent = default;
        state.HasLastDrawnContent = false;
    }

    private static void QueueWake(SurfaceState state, WakeKind kind)
    {
        if (state.PendingWake == WakeKind.Immediate) return;
        if (kind == WakeKind.Immediate || state.PendingWake == WakeKind.None)
        {
            state.PendingWake = kind;
            state.WakeDelivered = false;
        }
    }

    private static void RecordFailedWake(SurfaceState state, WakeKind kind)
    {
        if (kind == WakeKind.Deadline)
        {
            state.FailedDeadlineAttempts++;
            if (state.FailedDeadlineAttempts < MaxWakeAttempts && state.Enabled && state.HasActive
                && DelayElapsed(state.HoverStartedAt, Stopwatch.GetTimestamp()))
                QueueWake(state, WakeKind.Deadline);
        }
        else if (kind == WakeKind.Immediate)
        {
            state.FailedImmediateAttempts++;
            if (state.FailedImmediateAttempts < MaxWakeAttempts)
                QueueWake(state, WakeKind.Immediate);
        }
    }

    private static bool DispatchWake(SurfaceState state, long nowTicks)
    {
        if (state.PendingWake == WakeKind.None && !state.FrameBegun && state.FrameWake != WakeKind.Deadline
            && state.Enabled && state.HasActive
            && !state.LastPresentedTooltip && state.FailedDeadlineAttempts < MaxWakeAttempts
            && DelayElapsed(state.HoverStartedAt, nowTicks))
            QueueWake(state, WakeKind.Deadline);

        if (state.PendingWake == WakeKind.None || state.WakeDelivered) return false;
        state.WakeDelivered = true;
        return true;
    }

    private static bool DelayElapsed(long startedAt, long nowTicks)
    {
        long delayTicks = DelayTicks(_showDelay);
        return delayTicks == 0 || (nowTicks >= startedAt && nowTicks - startedAt >= delayTicks);
    }

    private static long DelayTicks(float seconds)
    {
        if (seconds <= 0f) return 0;
        double ticks = Math.Ceiling((double)seconds * Stopwatch.Frequency);
        return ticks >= long.MaxValue ? long.MaxValue : (long)ticks;
    }

    public static void Draw(Paper paper)
    {
        SurfaceState state = GetState(paper);
        if (state.FrameOpen && state.HasDrawCandidate
            && (!state.DrawCandidate.RequiresHoveredTarget
                || paper.IsElementHovered(state.DrawCandidate.ElementId)))
            SetActive(state, state.DrawCandidate, state.FrameTimestamp);

        if (!state.Enabled || !state.HasActive || !DelayElapsed(state.HoverStartedAt, state.FrameTimestamp))
            return;

        var theme = Origami.Current;
        var font = theme.Font;
        if (font == null) return;

        TooltipContent? content = state.Active.Content;
        if (content == null)
        {
            content = state.TextContent ??= new TooltipContent();
            content.Title = state.Active.Title;
            content.Text = state.Active.Text ?? string.Empty;
        }
        ContentSnapshot drawnContent = new(content);

        var ink = theme.Ink;
        var m = theme.Metrics;
        float fontSize = m.FontSize - 1;        // ~11.5px
        float titleFontSize = m.FontSize;

        bool hasTitle = !string.IsNullOrEmpty(content.Title);
        bool hasIcon = !string.IsNullOrEmpty(content.Icon);
        bool hasShortcut = !string.IsNullOrEmpty(content.Shortcut);
        bool hasText = !string.IsNullOrEmpty(content.Text);

        // .w2tip padding: 6px 11px
        const float padX = 11f, padY = 6f;

        // Estimate width - cap at MaxWidth so long text wraps instead of stretching
        float textW = 0;
        if (hasTitle) textW = MathF.Max(textW, (float)paper.MeasureText(content.Title!, titleFontSize, font).X);
        if (hasText) textW = MathF.Max(textW, (float)paper.MeasureText(content.Text, fontSize, font).X);
        if (hasShortcut) textW += (float)paper.MeasureText(content.Shortcut!, fontSize, font).X + m.PaddingLarge;

        float naturalW = textW + padX * 2 + (hasIcon ? m.HeaderHeight : 0f);
        float tooltipW = MathF.Min(content.MaxWidth, naturalW);
        if (tooltipW < 40) tooltipW = 40;
        bool needsWrap = naturalW > content.MaxWidth;

        // Position below cursor
        var pos = paper.PointerPos;
        float tooltipX = (float)pos.X + 14;
        float tooltipY = (float)pos.Y + 18;

        // Clamp to screen
        float screenW = (float)paper.ScreenRect.Size.X;
        if (tooltipX + tooltipW > screenW - 4) tooltipX = screenW - tooltipW - 4;
        if (tooltipX < 4) tooltipX = 4;

        Color bgColor = theme.Popover;

        float arrowPx = (float)pos.X;
        float arrowPy = (float)pos.Y;

        using (paper.Column("tt_root")
            .PositionType(PositionType.SelfDirected)
            .Position(tooltipX, tooltipY)
            .Width(tooltipW).Height(UnitValue.Auto)
            .BackgroundColor(bgColor)
            .Rounded(7f)
            .DropShadow(0, 6, 20, 0, Color.FromArgb(128, 0, 0, 0))
            .Padding(padX, padX, padY, padY)
            .ColBetween(m.SpacingSmall)
            .Layer(Layer.Topmost + 1000)
            .ClampToScreen()
            .IsNotInteractable()
            .OnPostLayout((handle, rect) => paper.Draw(ref handle,
                (canvas, r) => DrawArrow(canvas, r, arrowPx, arrowPy, bgColor)))
            .Enter())
        {
            var tooltipRoot = paper.CurrentParent;
            if (hasTitle || hasIcon)
            {
                using (paper.Row("tt_hdr").Height(UnitValue.Auto).RowBetween(m.Spacing).Enter())
                {
                    if (hasIcon)
                        paper.Box("tt_ico").Width(m.IconWidth).Height(18)
                            .Text(content.Icon!, font).TextColor(ink.C300)
                            .FontSize(fontSize).Alignment(TextAlignment.MiddleCenter);

                    if (hasTitle)
                        paper.Box("tt_title").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                            .Text(content.Title!, font).TextColor(ink.C500)
                            .FontSize(titleFontSize).Alignment(TextAlignment.MiddleLeft);

                    if (hasShortcut)
                        paper.Box("tt_sc").Width(UnitValue.Auto).Height(UnitValue.Auto)
                            .Text(content.Shortcut!, font).TextColor(ink.C300)
                            .FontSize(fontSize - 1).Alignment(TextAlignment.MiddleRight);
                }
            }

            if (hasText)
            {
                var textBox = paper.Box("tt_text").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Text(content.Text, font)
                    .TextColor(hasTitle ? ink.C300 : ink.C500)
                    .FontSize(fontSize).Alignment(TextAlignment.Left);
                if (needsWrap)
                    textBox.Wrap(Scribe.TextWrapMode.Wrap);
            }

            if (hasShortcut && !hasTitle && !hasIcon)
                paper.Box("tt_sc2").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                    .Text(content.Shortcut!, font).TextColor(ink.C300)
                    .FontSize(fontSize - 1).Alignment(TextAlignment.MiddleRight);

            content.CustomDraw?.Invoke(paper);
            // ClampToScreen can place the bubble over its hover source. Paper permits
            // interactive children of passive parents, so make this entire tooltip passive.
            MakeTooltipPassive(tooltipRoot);
        }
        state.LastDrawnContent = drawnContent;
        state.HasLastDrawnContent = true;
        state.FrameDrewTooltip = true;
    }

    private static void MakeTooltipPassive(ElementHandle element)
    {
        element.Data.IsNotInteractable = true;
        var children = element.Data.ChildIndices;
        for (int i = 0; i < children.Count; i++)
            MakeTooltipPassive(new ElementHandle(element.Owner, children[i]));
    }

    /// <summary>
    /// Draw the little 8px arrow (an 45deg-rotated square) on the bubble edge that faces the
    /// anchor. Placed on the top edge when the bubble sits below the pointer, on the bottom edge
    /// when it was flipped above.
    /// </summary>
    private static void DrawArrow(Canvas canvas, Rect rect, float pointerX, float pointerY, Color color)
    {
        const float half = 5.6f;   // half-diagonal of an 8px square rotated 45deg
        float left = (float)rect.Min.X;
        float top = (float)rect.Min.Y;
        float right = (float)(rect.Min.X + rect.Size.X);
        float bottom = (float)(rect.Min.Y + rect.Size.Y);

        float edgeY = pointerY >= bottom ? bottom : top;   // opposite edge points at the anchor
        float ax = Math.Clamp(pointerX, left + 7f + half, right - 7f - half);

        canvas.SaveState();
        canvas.BeginPath();
        canvas.MoveTo(ax, edgeY - half);
        canvas.LineTo(ax + half, edgeY);
        canvas.LineTo(ax, edgeY + half);
        canvas.LineTo(ax - half, edgeY);
        canvas.ClosePath();
        canvas.SetFillColor(color);
        canvas.Fill();
        canvas.RestoreState();
    }
}

/// <summary>
/// Extension methods to attach tooltips to any Paper ElementBuilder.
/// </summary>
public static class TooltipExtensions
{
    private readonly struct TextCapture
    {
        public readonly string Title;
        public readonly string Text;

        public TextCapture(string title, string text)
        {
            Title = title;
            Text = text;
        }
    }

    public static ElementBuilder Tooltip(this ElementBuilder builder, string text)
    {
        builder.OnHover(text, static (captured, e) => TooltipSystem.HoverText(e.Source, title: null, captured));
        return builder;
    }

    public static ElementBuilder Tooltip(this ElementBuilder builder, string title, string description)
    {
        builder.OnHover(new TextCapture(title, description), static (captured, e)
            => TooltipSystem.HoverText(e.Source, captured.Title, captured.Text));
        return builder;
    }

    public static ElementBuilder Tooltip(this ElementBuilder builder, TooltipContent content)
    {
        builder.OnHover(content, static (captured, e)
            => TooltipSystem.HoverAt(e.Source, captured, Stopwatch.GetTimestamp()));
        return builder;
    }
}
