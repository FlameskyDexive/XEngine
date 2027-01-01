// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.GAS.Editor;

/// <summary>
/// Live runtime GAS inspector &amp; combat debugger.
/// Automatically attaches a fixed-capacity ring-buffer telemetry sink only while open (zero cost
/// when closed) and inspects Tags, Attributes + Modifiers, Active GameplayEffects, Granted
/// Abilities, and timestamped Combat Event Logs on any live ASC.
/// </summary>
public sealed class GasRuntimeDebuggerWindow : DockPanel, IScriptReloadCleanup
{
    private readonly GasDebugLogRingBuffer _logBuffer = new(512);
    private readonly List<ActiveTagDebugInfo> _tagScratch = new(32);
    private readonly List<string> _sourceScratch = new(8);
    private readonly List<ActiveModifierDebugInfo> _modScratch = new(8);

    private IAbilitySystemComponent? _pinnedTarget;
    private bool _followSelection = true;
    private int _activeTab; // 0=Overview, 1=Tags, 2=Attributes, 3=Effects, 4=Abilities, 5=EventLog
    private string _looseTagInput = "";
    private string _logFilter = "";
    private bool _sinkAttached;

    public override string Title => "GAS Runtime Debugger";

    [MenuItem("Window/GAS/Runtime Debugger", priority: 33)]
    private static void Open() => GasEditorUtil.OpenDebugger();

    public void PinTarget(IAbilitySystemComponent? target)
    {
        _pinnedTarget = target;
        _followSelection = target == null;
    }

    public void OnScriptReloadCleanup()
    {
        DetachSink();
        _pinnedTarget = null;
        _logBuffer.Clear();
    }

    public override void OnClosed()
    {
        DetachSink();
        base.OnClosed();
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        EnsureSinkAttached();

        IAbilitySystemComponent? target = ResolveTarget();

        using (paper.Column("gas_dbg_root").Size(width, height).Padding(8, 8, 6, 6).Enter())
        {
            DrawHeaderBar(paper, target, width);
            DrawTabStrip(paper);

            if (_activeTab == 5)
            {
                DrawEventLogTab(paper);
                return;
            }

            if (target == null)
            {
                Origami.Label(paper, "gas_dbg_none",
                    "No active AbilitySystemComponent found. Enter Play Mode or select a GameObject with AbilitySystemComponent.").Show();
                return;
            }

            switch (_activeTab)
            {
                case 0: DrawOverviewTab(paper, target); break;
                case 1: DrawTagsTab(paper, target); break;
                case 2: DrawAttributesTab(paper, target); break;
                case 3: DrawEffectsTab(paper, target); break;
                case 4: DrawAbilitiesTab(paper, target); break;
            }
        }
    }

    private void DrawHeaderBar(Paper paper, IAbilitySystemComponent? target, float width)
    {
        string label = target != null
            ? $"Target: {target.DisplayName} (Lv.{target.Level})  |  World ASCs: {GasWorld.Current.RegisteredCount}"
            : $"Target: (None)  |  World ASCs: {GasWorld.Current.RegisteredCount}";

        if (width < 580f)
        {
            Origami.Label(paper, "gas_dbg_tgt", label).Show();
            using (paper.Row("gas_dbg_hdr_b").Height(26).RowBetween(6).Enter())
            {
                DrawHeaderButtons(paper);
            }
        }
        else
        {
            using (paper.Row("gas_dbg_hdr").Height(26).RowBetween(6).Enter())
            {
                Origami.Label(paper, "gas_dbg_tgt", label).Show();
                DrawHeaderButtons(paper);
            }
        }
    }

    private void DrawHeaderButtons(Paper paper)
    {
        Origami.Button(paper, "gas_dbg_fol", _followSelection ? "Follow: ON" : "Follow: OFF", () =>
        {
            _followSelection = !_followSelection;
            if (_followSelection) _pinnedTarget = null;
        }).Show();

        Origami.Button(paper, "gas_dbg_next", "Cycle ASC", CycleTarget).Show();

        Origami.Button(paper, "gas_dbg_pause", GasWorld.Current.IsPaused ? "Resume GAS" : "Pause GAS", () =>
        {
            if (GasWorld.Current.IsPaused) GasWorld.Current.Resume();
            else GasWorld.Current.Pause();
        }).Show();
    }

    private void DrawTabStrip(Paper paper)
    {
        using (paper.Row("gas_dbg_tabs").Height(26).RowBetween(4).Enter())
        {
            Origami.Button(paper, "gas_dbg_t0", _activeTab == 0 ? "[Live]" : "Live", () => _activeTab = 0).Show();
            Origami.Button(paper, "gas_dbg_t1", _activeTab == 1 ? "[Tags]" : "Tags", () => _activeTab = 1).Show();
            Origami.Button(paper, "gas_dbg_t2", _activeTab == 2 ? "[Attrs]" : "Attrs", () => _activeTab = 2).Show();
            Origami.Button(paper, "gas_dbg_t3", _activeTab == 3 ? "[GE]" : "GE", () => _activeTab = 3).Show();
            Origami.Button(paper, "gas_dbg_t4", _activeTab == 4 ? "[GA]" : "GA", () => _activeTab = 4).Show();
            Origami.Button(paper, "gas_dbg_t5", _activeTab == 5 ? $"[Log({_logBuffer.Count})]" : $"Log({_logBuffer.Count})", () => _activeTab = 5).Show();
        }
    }

    private void DrawOverviewTab(Paper paper, IAbilitySystemComponent target)
    {
        // 1. Key Attributes
        IReadOnlyList<AttributeSet> sets = target.Attributes.Sets;
        Origami.Header(paper, "gas_ov_ah", $"Attributes ({sets.Count} Set)").Underline().Show();
        int attrRows = 0;
        for (int s = 0; s < sets.Count && attrRows < 7; s++)
        {
            IReadOnlyList<GameplayAttribute> attrs = sets[s].Attributes;
            for (int a = 0; a < attrs.Count && attrRows < 7; a++)
            {
                GameplayAttribute attr = attrs[a];
                if (attr.IsMetaAttribute) continue;
                float delta = attr.CurrentValue - attr.BaseValue;
                string deltaStr = MathF.Abs(delta) > 1e-4f ? $" ({(delta > 0 ? "+" : "")}{delta:0.#})" : "";
                Origami.Label(paper, $"gas_ov_a{attrRows++}",
                    $"{attr.ShortName,-10} {attr.CurrentValue,6:0.#} / Base {attr.BaseValue:0.#}{deltaStr}").Show();
            }
        }

        // 2. Active Tags
        target.Tags.FillDebugInfo(_tagScratch);
        Origami.Header(paper, "gas_ov_th", $"Active Tags ({_tagScratch.Count})").Underline().Show();
        int tagRows = Math.Min(_tagScratch.Count, 5);
        for (int i = 0; i < tagRows; i++)
        {
            ActiveTagDebugInfo info = _tagScratch[i];
            Origami.Label(paper, $"gas_ov_t{i}", $"• {info.Tag.Name} (x{info.ExplicitCount})").Show();
        }

        // 3. Active Effects
        IReadOnlyList<GameplayEffectSpec> active = target.Effects.ActiveEffects;
        Origami.Header(paper, "gas_ov_eh", $"Active Effects ({active.Count})").Underline().Show();
        int effRows = Math.Min(active.Count, 5);
        for (int i = 0; i < effRows; i++)
        {
            GameplayEffectSpec spec = active[i];
            string dur = spec.DurationPolicy == EffectsDurationPolicy.Infinite ? "Inf" : $"{spec.TimeRemaining:0.0}s";
            string st = spec.Effect.Stacking.StackingType != StackingType.None ? $" x{spec.StackCount}" : "";
            Origami.Label(paper, $"gas_ov_e{i}", $"• {spec.Effect.Name}{st} ({dur})").Show();
        }

        // 4. Granted Abilities
        IReadOnlyList<AbilitySpec> specs = target.Abilities.Specs;
        Origami.Header(paper, "gas_ov_gh", $"Abilities ({specs.Count})").Underline().Show();
        int abRows = Math.Min(specs.Count, 5);
        for (int i = 0; i < abRows; i++)
        {
            AbilitySpec spec = specs[i];
            CooldownTimer cd = spec.CheckCooldown();
            string status = spec.IsActive ? "RUNNING" : cd.IsOnCooldown ? $"CD {cd.TimeRemaining:0.0}s" : "READY";
            Origami.Label(paper, $"gas_ov_g{i}", $"• {spec.Ability.Name,-16} [{status}]").Show();
        }

        // 5. Recent Events
        int logCount = _logBuffer.Count;
        Origami.Header(paper, "gas_ov_lh", $"Recent Events ({logCount})").Underline().Show();
        int shown = 0;
        for (int i = logCount - 1; i >= 0 && shown < 4; i--)
        {
            ref readonly GasDebugEvent ev = ref _logBuffer.GetAt(i);
            Origami.Label(paper, $"gas_ov_l{shown++}", $"[{ev.Timestamp:0.0}s] {ev.OwnerName}: {ev.Subject}").Show();
        }
    }

    private void DrawTagsTab(Paper paper, IAbilitySystemComponent target)
    {
        using (paper.Row("gas_dbg_lt").Height(26).RowBetween(6).Enter())
        {
            Origami.TextField(paper, "gas_dbg_lt_in", _looseTagInput, v => _looseTagInput = v ?? "").Show();
            Origami.Button(paper, "gas_dbg_lt_add", "+ Loose Tag", () =>
            {
                if (!string.IsNullOrWhiteSpace(_looseTagInput))
                    target.Tags.AddLooseTag(new GameplayTag(_looseTagInput));
            }).Show();
            Origami.Button(paper, "gas_dbg_lt_rem", "- Loose Tag", () =>
            {
                if (!string.IsNullOrWhiteSpace(_looseTagInput))
                    target.Tags.RemoveLooseTag(new GameplayTag(_looseTagInput));
            }).Show();
        }

        target.Tags.FillDebugInfo(_tagScratch);
        Origami.Header(paper, "gas_dbg_tag_h", $"Active Explicit Tags ({_tagScratch.Count})").Underline().Show();

        int limit = Math.Min(_tagScratch.Count, 30);
        for (int i = 0; i < limit; i++)
        {
            ActiveTagDebugInfo info = _tagScratch[i];
            target.Tags.FillSourceLabelsForTag(info.Tag, _sourceScratch);
            string sources = _sourceScratch.Count > 0 ? string.Join(", ", _sourceScratch) : "";
            Origami.Label(paper, $"gas_dbg_tg{i}",
                $"{info.Tag.Name}   [explicit={info.ExplicitCount}, rolled={info.RolledUpCount}]   {sources}").Show();
        }
    }

    private void DrawAttributesTab(Paper paper, IAbilitySystemComponent target)
    {
        IReadOnlyList<AttributeSet> sets = target.Attributes.Sets;
        if (sets.Count == 0)
        {
            Origami.Label(paper, "gas_dbg_no_attr", "No AttributeSets registered on this ASC.").Show();
            return;
        }

        int row = 0;
        for (int s = 0; s < sets.Count; s++)
        {
            AttributeSet set = sets[s];
            Origami.Header(paper, $"gas_dbg_as_{s}", $"AttributeSet: {set.SetName}").Underline().Show();
            IReadOnlyList<GameplayAttribute> attrs = set.Attributes;
            for (int a = 0; a < attrs.Count && row < 40; a++)
            {
                GameplayAttribute attr = attrs[a];
                float delta = attr.CurrentValue - attr.BaseValue;
                string deltaStr = MathF.Abs(delta) > 1e-4f ? $" ({(delta > 0 ? "+" : "")}{delta:0.##})" : "";
                string metaTag = attr.IsMetaAttribute ? " [Meta]" : "";
                Origami.Label(paper, $"gas_dbg_a{row++}",
                    $"{attr.ShortName,-18} Base={attr.BaseValue,8:0.##}   Current={attr.CurrentValue,8:0.##}{deltaStr}{metaTag}").Show();

                AttributeAggregator? agg = target.Attributes.GetAggregator(attr);
                if (agg != null && agg.ActiveModifierCount > 0)
                {
                    agg.FillActiveModifiersDebug(_modScratch);
                    for (int m = 0; m < _modScratch.Count; m++)
                    {
                        ActiveModifierDebugInfo mod = _modScratch[m];
                        Origami.Label(paper, $"gas_dbg_am{row}_{m}",
                            $"    └ {mod.SourceLabel}: {mod.Operation} {mod.EvaluatedMagnitude:0.###}").Show();
                    }
                }
            }
        }
    }

    private void DrawEffectsTab(Paper paper, IAbilitySystemComponent target)
    {
        IReadOnlyList<GameplayEffectSpec> active = target.Effects.ActiveEffects;
        Origami.Header(paper, "gas_dbg_ge_h", $"Active GameplayEffects ({active.Count})").Underline().Show();

        int limit = Math.Min(active.Count, 24);
        for (int i = 0; i < limit; i++)
        {
            GameplayEffectSpec spec = active[i];
            string state = spec.IsActive ? "ACTIVE" : "SUSPENDED";
            string dur = spec.DurationPolicy == EffectsDurationPolicy.Infinite
                ? "Infinite"
                : $"{spec.TimeRemaining:0.0}s / {spec.Duration:0.0}s";
            string stackStr = spec.Effect.Stacking.StackingType != StackingType.None
                ? $"  Stack {spec.StackCount}/{spec.Effect.Stacking.LimitCount}"
                : "";
            ActiveGameplayEffectHandle handle = spec.Handle;

            using (paper.Row($"gas_dbg_ger{i}").Height(24).RowBetween(6).Enter())
            {
                Origami.Label(paper, $"gas_dbg_gel{i}", $"[{state}] {spec.Effect.Name}  ({dur}){stackStr}").Show();
                Origami.Button(paper, $"gas_dbg_gex{i}", "Remove", () => target.Effects.RemoveActiveEffect(handle)).Show();
            }
        }
    }

    private void DrawAbilitiesTab(Paper paper, IAbilitySystemComponent target)
    {
        IReadOnlyList<AbilitySpec> specs = target.Abilities.Specs;
        Origami.Header(paper, "gas_dbg_ab_h", $"Granted Abilities ({specs.Count})").Underline().Show();

        int limit = Math.Min(specs.Count, 24);
        for (int i = 0; i < limit; i++)
        {
            AbilitySpec spec = specs[i];
            CooldownTimer cd = spec.CheckCooldown();
            string status = spec.IsActive ? "RUNNING" : spec.CanActivate().ToString();
            string cdStr = cd.IsOnCooldown ? $"  CD {cd.TimeRemaining:0.0}s" : "";
            AbilitySpecHandle handle = spec.Handle;

            using (paper.Row($"gas_dbg_abr{i}").Height(24).RowBetween(6).Enter())
            {
                Origami.Label(paper, $"gas_dbg_abl{i}", $"{spec.Ability.Name} (Lv.{spec.Level})  [{status}]{cdStr}").Show();
                if (spec.IsActive)
                    Origami.Button(paper, $"gas_dbg_abc{i}", "Cancel", () => target.Abilities.FindByHandle(handle)?.CancelAbility()).Show();
                else
                    Origami.Button(paper, $"gas_dbg_aba{i}", "Activate", () => target.Abilities.TryActivateAbility(handle)).Show();
            }
        }
    }

    private void DrawEventLogTab(Paper paper)
    {
        using (paper.Row("gas_dbg_log_tb").Height(26).RowBetween(6).Enter())
        {
            Origami.TextField(paper, "gas_dbg_lf", _logFilter, v => _logFilter = v ?? "").Show();
            Origami.Button(paper, "gas_dbg_lclr", "Clear Log", () => _logBuffer.Clear()).Show();
        }

        int shown = 0;
        for (int i = _logBuffer.Count - 1; i >= 0 && shown < 30; i--)
        {
            ref readonly GasDebugEvent e = ref _logBuffer.GetAt(i);
            if (!string.IsNullOrWhiteSpace(_logFilter)
                && !e.Subject.Contains(_logFilter, StringComparison.OrdinalIgnoreCase)
                && !e.OwnerName.Contains(_logFilter, StringComparison.OrdinalIgnoreCase)
                && !e.Kind.ToString().Contains(_logFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            Origami.Label(paper, $"gas_dbg_le{shown++}",
                $"[{e.Timestamp:0.00}s] {e.Kind,-18} {e.OwnerName} :: {e.Subject}  {e.Detail}").Show();
        }
    }

    private IAbilitySystemComponent? ResolveTarget()
    {
        if (_followSelection)
        {
            if (Selection.ActiveObject is GameObject go && !go.IsDisposed)
            {
                IAbilitySystemComponent? fromSel = GasComponentLookup.FindAsc(go);
                if (fromSel != null)
                    return fromSel;
            }
        }

        if (_pinnedTarget != null)
            return _pinnedTarget;

        IReadOnlyList<IGasTickable> list = GasWorld.Current.RegisteredComponents;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is IAbilitySystemComponent asc)
                return asc;
        }
        return null;
    }

    private void CycleTarget()
    {
        IReadOnlyList<IGasTickable> list = GasWorld.Current.RegisteredComponents;
        if (list.Count == 0) return;
        _followSelection = false;

        int curIdx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], _pinnedTarget))
            {
                curIdx = i;
                break;
            }
        }

        for (int step = 1; step <= list.Count; step++)
        {
            if (list[(curIdx + step) % list.Count] is IAbilitySystemComponent next)
            {
                _pinnedTarget = next;
                return;
            }
        }
    }

    private void EnsureSinkAttached()
    {
        if (_sinkAttached) return;
        if (GasWorld.Current.DebugSink == null)
        {
            GasWorld.Current.DebugSink = _logBuffer;
            _sinkAttached = true;
        }
    }

    private void DetachSink()
    {
        if (_sinkAttached && ReferenceEquals(GasWorld.Current.DebugSink, _logBuffer))
            GasWorld.Current.DebugSink = null;
        _sinkAttached = false;
    }
}
