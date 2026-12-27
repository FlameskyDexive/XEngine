// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

using XEngine.Runtime;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// Cached member lookup and safe inline expression evaluator used by inspector attributes
/// (<c>[LabelText]</c>, <c>[ShowIf]</c>, <c>[HideIf]</c>, <c>[EnableIf]</c>, <c>[DisableIf]</c>,
/// <c>[InfoBox]</c>, <c>[Title]</c>, <c>[SuffixLabel]</c>, <c>[GUIColor]</c>, <c>[ValueDropdown]</c>,
/// <c>[ValidateInput]</c>, <c>[OnValueChanged]</c>, <c>[ProgressBar]</c>, <c>[MinMaxSlider]</c>).
///
/// <para>Type metadata is cached in <see cref="ConditionalWeakTable{TKey, TValue}"/> so hot-reloaded
/// user script assemblies can unload without being pinned. Parsed expressions are kept in a bounded
/// cache. All hot paths avoid LINQ allocations.</para>
/// </summary>
public static class InspectorExpressionResolver
{
    private const BindingFlags LookupFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

    private static readonly ConditionalWeakTable<Type, MemberLookupTable> s_memberTables = new();
    private static readonly Dictionary<string, ExprNode?> s_exprCache = new(StringComparer.Ordinal);
    private static readonly object s_exprLock = new();
    private const int MaxExprCacheEntries = 2048;

    private sealed class MemberLookupTable
    {
        public readonly Dictionary<string, MemberInfo?> ReadableMembers = new(StringComparer.Ordinal);
        public readonly Dictionary<string, MethodInfo[]> MethodsByName = new(StringComparer.Ordinal);
    }

    // ── Public Resolution API ────────────────────────────────────────────

    /// <summary>True when <paramref name="spec"/> uses dynamic <c>$member</c> or <c>@expr</c> syntax.</summary>
    public static bool IsDynamicString(string? spec)
        => !string.IsNullOrEmpty(spec) && (spec[0] == '$' || spec[0] == '@');

    /// <summary>
    /// Resolves a string specification: plain literals return verbatim; <c>"$Member"</c> reads a
    /// member on <paramref name="target"/>; <c>"@Expr"</c> evaluates an inline expression.
    /// </summary>
    public static string ResolveString(string? spec, object? target, object? currentValue = null)
    {
        if (string.IsNullOrEmpty(spec)) return string.Empty;
        if (target == null) return spec;

        if (spec[0] == '$')
        {
            string name = spec.Length > 1 ? spec[1..].Trim() : string.Empty;
            if (name.Length == 0) return string.Empty;
            if (string.Equals(name, "value", StringComparison.Ordinal))
                return currentValue?.ToString() ?? string.Empty;
            return TryReadMemberPath(target, name, out object? val)
                ? (val?.ToString() ?? string.Empty)
                : spec;
        }

        if (spec[0] == '@')
        {
            string exprText = spec.Length > 1 ? spec[1..] : string.Empty;
            if (TryEvaluateExpression(exprText, target, currentValue, out object? val))
                return val?.ToString() ?? string.Empty;
            return spec;
        }

        return spec;
    }

    /// <summary>
    /// Evaluates a condition attribute (<c>[ShowIf]</c>, <c>[HideIf]</c>, <c>[EnableIf]</c>,
    /// <c>[DisableIf]</c>, <c>[InfoBox(VisibleIf = ...)]</c>).
    /// </summary>
    public static bool EvaluateCondition(
        string? condition,
        bool hasOptionalValue,
        object? optionalValue,
        object? target,
        bool defaultIfMissing = true,
        object? currentValue = null)
    {
        if (string.IsNullOrWhiteSpace(condition) || target == null)
            return defaultIfMissing;

        string trimmed = condition.Trim();

        // Inline expression ("@...")
        if (trimmed[0] == '@')
        {
            string exprText = trimmed.Length > 1 ? trimmed[1..] : string.Empty;
            if (!TryEvaluateExpression(exprText, target, currentValue, out object? result))
                return defaultIfMissing;
            return hasOptionalValue ? AreValuesEquivalent(result, optionalValue) : IsTruthy(result);
        }

        // Optional leading '!' negation for plain member names (e.g. "!isHidden")
        bool negate = false;
        if (trimmed[0] == '!')
        {
            negate = true;
            trimmed = trimmed[1..].Trim();
        }
        else if (trimmed[0] == '$')
        {
            trimmed = trimmed[1..].Trim();
        }

        if (!TryReadMemberPath(target, trimmed, out object? memberValue))
            return defaultIfMissing;

        bool matched = hasOptionalValue
            ? AreValuesEquivalent(memberValue, optionalValue)
            : IsTruthy(memberValue);

        return negate ? !matched : matched;
    }

    /// <summary>Resolves a numeric bound from a member name or <c>@expr</c>.</summary>
    public static double ResolveDouble(string? memberOrExpr, object? target, double fallback, object? currentValue = null)
    {
        if (string.IsNullOrWhiteSpace(memberOrExpr) || target == null)
            return fallback;

        string trimmed = memberOrExpr.Trim();
        object? raw;
        if (trimmed[0] == '@')
        {
            if (!TryEvaluateExpression(trimmed[1..], target, currentValue, out raw))
                return fallback;
        }
        else
        {
            string path = trimmed[0] == '$' ? trimmed[1..].Trim() : trimmed;
            if (!TryReadMemberPath(target, path, out raw))
                return fallback;
        }

        return TryConvertToDouble(raw, out double d) ? d : fallback;
    }

    /// <summary>Resolves a <see cref="GUIColorAttribute"/> to a <see cref="Color"/> (or null on failure).</summary>
    public static Color? ResolveColor(GUIColorAttribute attr, object? target)
    {
        if (string.IsNullOrEmpty(attr.ColorExpression))
            return ColorFromNormalized(attr.R, attr.G, attr.B, attr.A);

        return ResolveColorSpec(attr.ColorExpression, target);
    }

    /// <summary>Resolves a color from a hex literal, named color, member name, or <c>@expr</c>.</summary>
    public static Color? ResolveColorSpec(string? spec, object? target, object? currentValue = null)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        string trimmed = spec.Trim();

        if (TryParseColorLiteral(trimmed, out Color literal))
            return literal;

        if (target == null) return null;

        object? raw = null;
        bool ok = trimmed[0] == '@'
            ? TryEvaluateExpression(trimmed[1..], target, currentValue, out raw)
            : TryReadMemberPath(target, trimmed[0] == '$' ? trimmed[1..].Trim() : trimmed, out raw);

        if (!ok || raw == null) return null;

        if (raw is Color sysCol) return sysCol;
        if (raw is XEngine.Vector.Color vecCol)
            return ColorFromNormalized(vecCol.R, vecCol.G, vecCol.B, vecCol.A);
        if (raw is string s && TryParseColorLiteral(s.Trim(), out Color parsed))
            return parsed;

        return null;
    }

    /// <summary>Resolved dropdown entry for <see cref="ValueDropdownAttribute"/>.</summary>
    public readonly struct DropdownOption
    {
        public readonly string Label;
        public readonly object? Value;
        public DropdownOption(string label, object? value) { Label = label; Value = value; }
    }

    /// <summary>Resolves dropdown items from a named member or <c>@expr</c>.</summary>
    public static List<DropdownOption>? ResolveDropdownItems(string? valuesGetter, object? target)
    {
        if (string.IsNullOrWhiteSpace(valuesGetter) || target == null)
            return null;

        string trimmed = valuesGetter.Trim();
        object? raw;
        bool ok = trimmed[0] == '@'
            ? TryEvaluateExpression(trimmed[1..], target, null, out raw)
            : TryReadMemberPath(target, trimmed[0] == '$' ? trimmed[1..].Trim() : trimmed, out raw);

        if (!ok || raw is not IEnumerable enumerable || raw is string)
            return null;

        var list = new List<DropdownOption>();
        foreach (object? item in enumerable)
        {
            if (item is IValueDropdownItem vdi)
            {
                list.Add(new DropdownOption(vdi.GetText() ?? string.Empty, vdi.GetValue()));
            }
            else if (item != null && TryReadKeyValuePair(item, out string kvLabel, out object? kvVal))
            {
                list.Add(new DropdownOption(kvLabel, kvVal));
            }
            else
            {
                list.Add(new DropdownOption(item?.ToString() ?? "(null)", item));
            }
        }
        return list;
    }

    /// <summary>
    /// Evaluates a <see cref="ValidateInputAttribute"/> against <paramref name="fieldValue"/>.
    /// Returns true if valid, false if invalid (populating <paramref name="message"/> and <paramref name="severity"/>).
    /// </summary>
    public static bool EvaluateValidation(
        ValidateInputAttribute attr,
        object? target,
        object? fieldValue,
        Type fieldType,
        string fallbackFieldLabel,
        out string message,
        out InfoMessageType severity)
    {
        severity = attr.MessageType;
        message = !string.IsNullOrEmpty(attr.DefaultMessage)
            ? ResolveString(attr.DefaultMessage, target, fieldValue)
            : $"{fallbackFieldLabel} is not valid.";

        if (target == null || string.IsNullOrWhiteSpace(attr.Condition))
            return true;

        string trimmed = attr.Condition.Trim();
        if (trimmed[0] == '@')
        {
            if (TryEvaluateExpression(trimmed[1..], target, fieldValue, out object? res))
                return IsTruthy(res);
            return true;
        }

        string methodName = trimmed[0] == '$' ? trimmed[1..].Trim() : trimmed;
        var table = GetMemberTable(target.GetType());
        var methods = GetMethods(target.GetType(), table, methodName);

        for (int i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            if (m.ReturnType != typeof(bool)) continue;
            var ps = m.GetParameters();
            object? invokeTarget = m.IsStatic ? null : target;

            try
            {
                if (ps.Length == 0)
                    return (bool)(m.Invoke(invokeTarget, null) ?? true);

                if (ps.Length == 1 && !ps[0].IsOut && IsParameterCompatible(ps[0].ParameterType, fieldType, fieldValue))
                    return (bool)(m.Invoke(invokeTarget, new[] { fieldValue }) ?? true);

                if (ps.Length == 2
                    && IsParameterCompatible(ps[0].ParameterType, fieldType, fieldValue)
                    && ps[1].ParameterType == typeof(string).MakeByRefType())
                {
                    object?[] args = { fieldValue, message };
                    bool valid = (bool)(m.Invoke(invokeTarget, args) ?? true);
                    if (args[1] is string customMsg && customMsg.Length > 0)
                        message = customMsg;
                    return valid;
                }

                if (ps.Length == 3
                    && IsParameterCompatible(ps[0].ParameterType, fieldType, fieldValue)
                    && ps[1].ParameterType == typeof(string).MakeByRefType()
                    && ps[2].ParameterType == typeof(InfoMessageType).MakeByRefType())
                {
                    object?[] args = { fieldValue, message, severity };
                    bool valid = (bool)(m.Invoke(invokeTarget, args) ?? true);
                    if (args[1] is string customMsg && customMsg.Length > 0)
                        message = customMsg;
                    if (args[2] is InfoMessageType customSev)
                        severity = customSev;
                    return valid;
                }
            }
            catch (Exception ex)
            {
                message = $"Validation '{methodName}' threw: {ex.InnerException?.Message ?? ex.Message}";
                severity = InfoMessageType.Error;
                return false;
            }
        }

        // Fall back to bool field/property lookup
        if (TryReadMemberPath(target, methodName, out object? memberVal))
            return IsTruthy(memberVal);

        return true;
    }

    /// <summary>Invokes an <see cref="OnValueChangedAttribute"/> callback method or expression.</summary>
    public static void InvokeValueChanged(string? action, object? target, object? newValue, Type valueType)
    {
        if (string.IsNullOrWhiteSpace(action) || target == null) return;
        string trimmed = action.Trim();

        if (trimmed[0] == '@')
        {
            TryEvaluateExpression(trimmed[1..], target, newValue, out _);
            return;
        }

        string methodName = trimmed[0] == '$' ? trimmed[1..].Trim() : trimmed;
        var table = GetMemberTable(target.GetType());
        var methods = GetMethods(target.GetType(), table, methodName);

        // Prefer 1-arg matching overload first, then parameterless.
        MethodInfo? zeroArg = null;
        for (int i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            var ps = m.GetParameters();
            if (ps.Length == 1 && IsParameterCompatible(ps[0].ParameterType, valueType, newValue))
            {
                try { m.Invoke(m.IsStatic ? null : target, new[] { newValue }); }
                catch (Exception ex) { Runtime.Debug.LogWarning($"[Inspector] OnValueChanged '{methodName}' threw: {ex.InnerException?.Message ?? ex.Message}"); }
                return;
            }
            if (ps.Length == 0 && zeroArg == null)
                zeroArg = m;
        }

        if (zeroArg != null)
        {
            try { zeroArg.Invoke(zeroArg.IsStatic ? null : target, null); }
            catch (Exception ex) { Runtime.Debug.LogWarning($"[Inspector] OnValueChanged '{methodName}' threw: {ex.InnerException?.Message ?? ex.Message}"); }
        }
    }

    /// <summary>Invokes a custom add function for <see cref="ListDrawerSettingsAttribute.CustomAddFunction"/>.</summary>
    public static bool TryInvokeCustomAdd(string? methodName, object? target, out object? createdValue)
    {
        createdValue = null;
        if (string.IsNullOrWhiteSpace(methodName) || target == null) return false;

        string name = methodName.Trim();
        if (name[0] == '$') name = name[1..].Trim();
        var table = GetMemberTable(target.GetType());
        var methods = GetMethods(target.GetType(), table, name);

        for (int i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            if (m.GetParameters().Length != 0) continue;
            try
            {
                createdValue = m.Invoke(m.IsStatic ? null : target, null);
                return m.ReturnType != typeof(void);
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogWarning($"[Inspector] CustomAddFunction '{name}' threw: {ex.InnerException?.Message ?? ex.Message}");
                return false;
            }
        }
        return false;
    }

    /// <summary>Invokes a custom remove-at-index function for <see cref="ListDrawerSettingsAttribute.CustomRemoveIndexFunction"/>.</summary>
    public static bool TryInvokeCustomRemoveIndex(string? methodName, object? target, int index)
    {
        if (string.IsNullOrWhiteSpace(methodName) || target == null) return false;

        string name = methodName.Trim();
        if (name[0] == '$') name = name[1..].Trim();
        var table = GetMemberTable(target.GetType());
        var methods = GetMethods(target.GetType(), table, name);

        for (int i = 0; i < methods.Length; i++)
        {
            var m = methods[i];
            var ps = m.GetParameters();
            if (ps.Length != 1 || ps[0].ParameterType != typeof(int)) continue;
            try
            {
                m.Invoke(m.IsStatic ? null : target, new object[] { index });
                return true;
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogWarning($"[Inspector] CustomRemoveIndexFunction '{name}' threw: {ex.InnerException?.Message ?? ex.Message}");
                return false;
            }
        }
        return false;
    }

    /// <summary>Resolves a list element's card title using <see cref="ListDrawerSettingsAttribute.ListElementLabelName"/>.</summary>
    public static string? ResolveElementLabel(string? memberOrExpr, object? element)
    {
        if (string.IsNullOrWhiteSpace(memberOrExpr) || element == null) return null;
        string trimmed = memberOrExpr.Trim();

        if (trimmed[0] == '@' || trimmed[0] == '$')
        {
            string resolved = ResolveString(trimmed, element);
            return string.IsNullOrEmpty(resolved) ? null : resolved;
        }

        if (TryReadMemberPath(element, trimmed, out object? val) && val != null)
        {
            string s = val.ToString() ?? string.Empty;
            return s.Length > 0 ? s : null;
        }
        return null;
    }

    // ── Member Reflection Cache ──────────────────────────────────────────

    private static MemberLookupTable GetMemberTable(Type type)
        => s_memberTables.GetValue(type, static _ => new MemberLookupTable());

    private static MemberInfo? FindReadableMember(Type type, string name)
    {
        var table = GetMemberTable(type);
        lock (table.ReadableMembers)
        {
            if (table.ReadableMembers.TryGetValue(name, out MemberInfo? cached))
                return cached;
        }

        MemberInfo? found = null;
        for (Type? cur = type; cur != null && cur != typeof(object); cur = cur.BaseType)
        {
            const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            FieldInfo? f = cur.GetField(name, declared);
            if (f != null) { found = f; break; }

            PropertyInfo? p = cur.GetProperty(name, declared);
            if (p != null && p.GetMethod != null && p.GetIndexParameters().Length == 0) { found = p; break; }

            MethodInfo[] ms = cur.GetMethods(declared);
            for (int i = 0; i < ms.Length; i++)
            {
                if (ms[i].Name == name && ms[i].GetParameters().Length == 0 && ms[i].ReturnType != typeof(void))
                {
                    found = ms[i];
                    break;
                }
            }
            if (found != null) break;
        }

        lock (table.ReadableMembers)
            table.ReadableMembers[name] = found;
        return found;
    }

    private static MethodInfo[] GetMethods(Type type, MemberLookupTable table, string name)
    {
        lock (table.MethodsByName)
        {
            if (table.MethodsByName.TryGetValue(name, out MethodInfo[]? cached))
                return cached;
        }

        var list = new List<MethodInfo>();
        for (Type? cur = type; cur != null && cur != typeof(object); cur = cur.BaseType)
        {
            const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            MethodInfo[] ms = cur.GetMethods(declared);
            for (int i = 0; i < ms.Length; i++)
                if (ms[i].Name == name) list.Add(ms[i]);
        }

        MethodInfo[] result = list.Count == 0 ? Array.Empty<MethodInfo>() : list.ToArray();
        lock (table.MethodsByName)
            table.MethodsByName[name] = result;
        return result;
    }

    private static bool TryReadSingleMember(object instance, string name, out object? value)
    {
        value = null;
        if (instance == null) return false;
        MemberInfo? member = FindReadableMember(instance.GetType(), name);
        if (member == null) return false;

        try
        {
            if (member is FieldInfo f)
            {
                value = f.GetValue(f.IsStatic ? null : instance);
                return true;
            }
            if (member is PropertyInfo p)
            {
                value = p.GetValue(p.GetMethod!.IsStatic ? null : instance);
                return true;
            }
            if (member is MethodInfo m)
            {
                value = m.Invoke(m.IsStatic ? null : instance, null);
                return true;
            }
        }
        catch
        {
            return false;
        }
        return false;
    }

    private static bool TryReadMemberPath(object root, string path, out object? value)
    {
        value = root;
        if (string.IsNullOrEmpty(path)) return false;

        int start = 0;
        while (start < path.Length)
        {
            int dot = path.IndexOf('.', start);
            string segment = dot < 0 ? path[start..] : path[start..dot];
            segment = segment.Trim();
            if (segment.EndsWith("()", StringComparison.Ordinal))
                segment = segment[..^2].Trim();

            if (segment.Length == 0) return false;
            if (string.Equals(segment, "this", StringComparison.Ordinal))
            {
                // keep current value
            }
            else
            {
                if (value == null) return false;
                if (!TryReadSingleMember(value, segment, out value))
                    return false;
            }

            if (dot < 0) break;
            start = dot + 1;
        }

        return true;
    }

    // ── Safe Lightweight Expression Engine ("@...") ──────────────────────

    private static bool TryEvaluateExpression(string exprText, object target, object? currentValue, out object? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(exprText)) return false;

        ExprNode? ast = GetOrParseExpression(exprText);
        if (ast == null) return false;

        return ast.TryEval(target, currentValue, out result);
    }

    private static ExprNode? GetOrParseExpression(string exprText)
    {
        lock (s_exprLock)
        {
            if (s_exprCache.TryGetValue(exprText, out ExprNode? cached))
                return cached;
        }

        ExprNode? parsed = ExprParser.TryParse(exprText);

        lock (s_exprLock)
        {
            if (s_exprCache.Count >= MaxExprCacheEntries)
                s_exprCache.Clear();
            s_exprCache[exprText] = parsed;
        }
        return parsed;
    }

    private abstract class ExprNode
    {
        public abstract bool TryEval(object target, object? currentValue, out object? result);
    }

    private sealed class LiteralNode(object? value) : ExprNode
    {
        public readonly object? Value = value;
        public override bool TryEval(object target, object? currentValue, out object? result)
        {
            result = Value;
            return true;
        }
    }

    private sealed class CurrentValueNode : ExprNode
    {
        public static readonly CurrentValueNode Instance = new();
        public override bool TryEval(object target, object? currentValue, out object? result)
        {
            result = currentValue;
            return true;
        }
    }

    private sealed class IdentifierChainNode(string[] segments) : ExprNode
    {
        public readonly string[] Segments = segments;

        public override bool TryEval(object target, object? currentValue, out object? result)
        {
            result = null;
            object? cur = target;
            int idx = 0;

            if (Segments.Length > 0 && string.Equals(Segments[0], "this", StringComparison.Ordinal))
                idx = 1;
            else if (Segments.Length > 0 && string.Equals(Segments[0], "$value", StringComparison.Ordinal))
            {
                cur = currentValue;
                idx = 1;
            }

            for (; idx < Segments.Length; idx++)
            {
                if (cur == null) return false;
                if (!TryReadSingleMember(cur, Segments[idx], out cur))
                    return false;
            }
            result = cur;
            return true;
        }

        /// <summary>Attempts to interpret <c>EnumType.Member</c> or <c>Member</c> against a known enum type.</summary>
        public bool TryResolveAsEnum(Type enumType, out object? enumValue)
        {
            enumValue = null;
            if (!enumType.IsEnum || Segments.Length == 0) return false;

            string candidateName;
            if (Segments.Length == 1)
                candidateName = Segments[0];
            else if (Segments.Length >= 2 && string.Equals(Segments[^2], enumType.Name, StringComparison.Ordinal))
                candidateName = Segments[^1];
            else
                return false;

            return Enum.TryParse(enumType, candidateName, ignoreCase: false, out enumValue);
        }
    }

    private sealed class UnaryNode(string op, ExprNode operand) : ExprNode
    {
        public override bool TryEval(object target, object? currentValue, out object? result)
        {
            result = null;
            if (!operand.TryEval(target, currentValue, out object? v)) return false;
            if (op == "!")
            {
                result = !IsTruthy(v);
                return true;
            }
            if (op == "-" && TryConvertToDouble(v, out double d))
            {
                result = -d;
                return true;
            }
            return false;
        }
    }

    private sealed class BinaryNode(string op, ExprNode left, ExprNode right) : ExprNode
    {
        public override bool TryEval(object target, object? currentValue, out object? result)
        {
            result = null;

            // Short-circuit logical operators
            if (op == "&&")
            {
                if (!left.TryEval(target, currentValue, out object? lv)) return false;
                if (!IsTruthy(lv)) { result = false; return true; }
                if (!right.TryEval(target, currentValue, out object? rv)) return false;
                result = IsTruthy(rv);
                return true;
            }
            if (op == "||")
            {
                if (!left.TryEval(target, currentValue, out object? lv)) return false;
                if (IsTruthy(lv)) { result = true; return true; }
                if (!right.TryEval(target, currentValue, out object? rv)) return false;
                result = IsTruthy(rv);
                return true;
            }

            bool leftOk = left.TryEval(target, currentValue, out object? lVal);
            bool rightOk = right.TryEval(target, currentValue, out object? rVal);

            // Allow enum literal on either side: e.g. @Mode == AttackMode.Ranged or @AttackMode.Ranged == Mode
            if (leftOk && !rightOk && lVal != null && lVal.GetType().IsEnum && right is IdentifierChainNode rChain
                && rChain.TryResolveAsEnum(lVal.GetType(), out object? rEnum))
            {
                rVal = rEnum;
                rightOk = true;
            }
            else if (rightOk && !leftOk && rVal != null && rVal.GetType().IsEnum && left is IdentifierChainNode lChain
                && lChain.TryResolveAsEnum(rVal.GetType(), out object? lEnum))
            {
                lVal = lEnum;
                leftOk = true;
            }

            if (!leftOk || !rightOk) return false;

            switch (op)
            {
                case "==":
                    result = AreValuesEquivalent(lVal, rVal);
                    return true;
                case "!=":
                    result = !AreValuesEquivalent(lVal, rVal);
                    return true;
                case "<":
                case "<=":
                case ">":
                case ">=":
                    if (!TryConvertToDouble(lVal, out double ld) || !TryConvertToDouble(rVal, out double rd))
                        return false;
                    result = op switch
                    {
                        "<" => ld < rd,
                        "<=" => ld <= rd,
                        ">" => ld > rd,
                        _ => ld >= rd,
                    };
                    return true;
                case "+":
                    if (lVal is string || rVal is string)
                    {
                        result = (lVal?.ToString() ?? "") + (rVal?.ToString() ?? "");
                        return true;
                    }
                    if (TryConvertToDouble(lVal, out double a1) && TryConvertToDouble(rVal, out double b1))
                    {
                        result = a1 + b1;
                        return true;
                    }
                    return false;
                case "-":
                    if (TryConvertToDouble(lVal, out double a2) && TryConvertToDouble(rVal, out double b2))
                    {
                        result = a2 - b2;
                        return true;
                    }
                    return false;
                case "*":
                    if (TryConvertToDouble(lVal, out double a3) && TryConvertToDouble(rVal, out double b3))
                    {
                        result = a3 * b3;
                        return true;
                    }
                    return false;
                case "/":
                    if (TryConvertToDouble(lVal, out double a4) && TryConvertToDouble(rVal, out double b4) && Math.Abs(b4) > double.Epsilon)
                    {
                        result = a4 / b4;
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }
    }

    private sealed class ConditionalNode(ExprNode cond, ExprNode whenTrue, ExprNode whenFalse) : ExprNode
    {
        public override bool TryEval(object target, object? currentValue, out object? result)
        {
            result = null;
            if (!cond.TryEval(target, currentValue, out object? cv)) return false;
            return IsTruthy(cv)
                ? whenTrue.TryEval(target, currentValue, out result)
                : whenFalse.TryEval(target, currentValue, out result);
        }
    }

    private struct ExprParser
    {
        private readonly string _src;
        private int _pos;

        private ExprParser(string src) { _src = src; _pos = 0; }

        public static ExprNode? TryParse(string src)
        {
            var p = new ExprParser(src);
            ExprNode? node = p.ParseTernary();
            p.SkipWs();
            return (node != null && p._pos == p._src.Length) ? node : null;
        }

        private void SkipWs()
        {
            while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++;
        }

        private bool Match(string token)
        {
            SkipWs();
            if (_pos + token.Length > _src.Length) return false;
            for (int i = 0; i < token.Length; i++)
                if (_src[_pos + i] != token[i]) return false;
            // Avoid matching '=' when '==' is present, or '&' when '&&' is present.
            if (token.Length == 1 && (token[0] == '<' || token[0] == '>' || token[0] == '!')
                && _pos + 1 < _src.Length && _src[_pos + 1] == '=')
                return false;
            _pos += token.Length;
            return true;
        }

        private ExprNode? ParseTernary()
        {
            ExprNode? cond = ParseOr();
            if (cond == null) return null;
            if (!Match("?")) return cond;
            ExprNode? t = ParseTernary();
            if (t == null || !Match(":")) return null;
            ExprNode? f = ParseTernary();
            return f == null ? null : new ConditionalNode(cond, t, f);
        }

        private ExprNode? ParseOr()
        {
            ExprNode? left = ParseAnd();
            while (left != null && Match("||"))
            {
                ExprNode? right = ParseAnd();
                if (right == null) return null;
                left = new BinaryNode("||", left, right);
            }
            return left;
        }

        private ExprNode? ParseAnd()
        {
            ExprNode? left = ParseEquality();
            while (left != null && Match("&&"))
            {
                ExprNode? right = ParseEquality();
                if (right == null) return null;
                left = new BinaryNode("&&", left, right);
            }
            return left;
        }

        private ExprNode? ParseEquality()
        {
            ExprNode? left = ParseRelational();
            while (left != null)
            {
                if (Match("=="))
                {
                    ExprNode? right = ParseRelational();
                    if (right == null) return null;
                    left = new BinaryNode("==", left, right);
                }
                else if (Match("!="))
                {
                    ExprNode? right = ParseRelational();
                    if (right == null) return null;
                    left = new BinaryNode("!=", left, right);
                }
                else break;
            }
            return left;
        }

        private ExprNode? ParseRelational()
        {
            ExprNode? left = ParseAdditive();
            while (left != null)
            {
                string? op = Match("<=") ? "<=" : Match(">=") ? ">=" : Match("<") ? "<" : Match(">") ? ">" : null;
                if (op == null) break;
                ExprNode? right = ParseAdditive();
                if (right == null) return null;
                left = new BinaryNode(op, left, right);
            }
            return left;
        }

        private ExprNode? ParseAdditive()
        {
            ExprNode? left = ParseMultiplicative();
            while (left != null)
            {
                string? op = Match("+") ? "+" : Match("-") ? "-" : null;
                if (op == null) break;
                ExprNode? right = ParseMultiplicative();
                if (right == null) return null;
                left = new BinaryNode(op, left, right);
            }
            return left;
        }

        private ExprNode? ParseMultiplicative()
        {
            ExprNode? left = ParseUnary();
            while (left != null)
            {
                string? op = Match("*") ? "*" : Match("/") ? "/" : null;
                if (op == null) break;
                ExprNode? right = ParseUnary();
                if (right == null) return null;
                left = new BinaryNode(op, left, right);
            }
            return left;
        }

        private ExprNode? ParseUnary()
        {
            if (Match("!"))
            {
                ExprNode? inner = ParseUnary();
                return inner == null ? null : new UnaryNode("!", inner);
            }
            if (Match("-"))
            {
                ExprNode? inner = ParseUnary();
                return inner == null ? null : new UnaryNode("-", inner);
            }
            return ParsePrimary();
        }

        private ExprNode? ParsePrimary()
        {
            SkipWs();
            if (_pos >= _src.Length) return null;

            char c = _src[_pos];

            // Parenthesized sub-expression
            if (c == '(')
            {
                _pos++;
                ExprNode? inner = ParseTernary();
                return (inner != null && Match(")")) ? inner : null;
            }

            // String literal ("..." or '...')
            if (c == '"' || c == '\'')
                return ParseStringLiteral(c);

            // Number literal
            if (char.IsDigit(c))
                return ParseNumberLiteral();

            // Identifier / $value / dotted member chain
            if (c == '$' || c == '_' || char.IsLetter(c))
                return ParseIdentifierOrKeyword();

            return null;
        }

        private ExprNode? ParseStringLiteral(char quote)
        {
            _pos++; // opening quote
            var sb = new System.Text.StringBuilder();
            while (_pos < _src.Length)
            {
                char ch = _src[_pos++];
                if (ch == '\\' && _pos < _src.Length)
                {
                    char esc = _src[_pos++];
                    sb.Append(esc switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => esc });
                    continue;
                }
                if (ch == quote)
                    return new LiteralNode(sb.ToString());
                sb.Append(ch);
            }
            return null;
        }

        private ExprNode? ParseNumberLiteral()
        {
            int start = _pos;
            bool hasDot = false;
            while (_pos < _src.Length)
            {
                char ch = _src[_pos];
                if (char.IsDigit(ch)) _pos++;
                else if (ch == '.' && !hasDot && _pos + 1 < _src.Length && char.IsDigit(_src[_pos + 1]))
                {
                    hasDot = true;
                    _pos++;
                }
                else break;
            }
            string numText = _src[start.._pos];
            // Optional trailing numeric suffix (f/d/m/l)
            if (_pos < _src.Length && (_src[_pos] == 'f' || _src[_pos] == 'F' || _src[_pos] == 'd' || _src[_pos] == 'D' || _src[_pos] == 'm' || _src[_pos] == 'M'))
                _pos++;

            return double.TryParse(numText, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                ? new LiteralNode(d)
                : null;
        }

        private ExprNode? ParseIdentifierOrKeyword()
        {
            var segments = new List<string>(2);
            while (true)
            {
                int start = _pos;
                if (_pos < _src.Length && _src[_pos] == '$' && segments.Count == 0)
                    _pos++;
                while (_pos < _src.Length && (char.IsLetterOrDigit(_src[_pos]) || _src[_pos] == '_'))
                    _pos++;

                if (_pos == start) return null;
                string seg = _src[start.._pos];

                // Consume optional zero-argument call parentheses "()"
                int save = _pos;
                SkipWs();
                if (_pos + 1 < _src.Length && _src[_pos] == '(' && _src[_pos + 1] == ')')
                    _pos += 2;
                else
                    _pos = save;

                segments.Add(seg);

                save = _pos;
                SkipWs();
                if (_pos < _src.Length && _src[_pos] == '.')
                {
                    _pos++;
                    SkipWs();
                    continue;
                }
                _pos = save;
                break;
            }

            if (segments.Count == 1)
            {
                string only = segments[0];
                if (string.Equals(only, "null", StringComparison.Ordinal)) return new LiteralNode(null);
                if (string.Equals(only, "true", StringComparison.Ordinal)) return new LiteralNode(true);
                if (string.Equals(only, "false", StringComparison.Ordinal)) return new LiteralNode(false);
                if (string.Equals(only, "$value", StringComparison.Ordinal)) return CurrentValueNode.Instance;
            }

            return new IdentifierChainNode(segments.ToArray());
        }
    }

    // ── Value & Color Helpers ────────────────────────────────────────────

    internal static bool IsTruthy(object? value)
    {
        if (value == null) return false;
        if (value is bool b) return b;
        if (value is string s) return s.Length > 0;
        if (value is IAssetRef assetRef) return assetRef.AssetID != Guid.Empty || assetRef.GetInstance() != null;
        if (value is Enum e) return Convert.ToInt64(e) != 0;
        if (TryConvertToDouble(value, out double d)) return Math.Abs(d) > double.Epsilon;
        return true;
    }

    internal static bool AreValuesEquivalent(object? a, object? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        if (Equals(a, b)) return true;

        // Enum comparisons (enum vs enum, enum vs string, enum vs integer)
        if (a.GetType().IsEnum || b.GetType().IsEnum)
        {
            if (a.GetType().IsEnum && b is string bs && Enum.TryParse(a.GetType(), bs, ignoreCase: true, out object? parsedB))
                return Equals(a, parsedB);
            if (b.GetType().IsEnum && a is string aStr && Enum.TryParse(b.GetType(), aStr, ignoreCase: true, out object? parsedA))
                return Equals(parsedA, b);
            if (TryConvertToDouble(a, out double ea) && TryConvertToDouble(b, out double eb))
                return Math.Abs(ea - eb) <= 1e-6;
        }

        // Numeric cross-type equality (e.g. int 5 vs double 5.0 from parser)
        if (TryConvertToDouble(a, out double da) && TryConvertToDouble(b, out double db))
            return Math.Abs(da - db) <= 1e-6;

        return false;
    }

    internal static bool TryConvertToDouble(object? value, out double result)
    {
        result = 0;
        if (value == null) return false;
        switch (value)
        {
            case double d: result = d; return true;
            case float f: result = f; return true;
            case int i: result = i; return true;
            case long l: result = l; return true;
            case short s: result = s; return true;
            case byte b: result = b; return true;
            case sbyte sb: result = sb; return true;
            case uint ui: result = ui; return true;
            case ulong ul: result = ul; return true;
            case ushort us: result = us; return true;
            case decimal dec: result = (double)dec; return true;
            case Enum e: result = Convert.ToDouble(e); return true;
            default: return false;
        }
    }

    private static bool IsParameterCompatible(Type paramType, Type fieldType, object? value)
    {
        if (paramType == typeof(object) || paramType.IsAssignableFrom(fieldType))
            return true;
        return value != null && paramType.IsInstanceOfType(value);
    }

    private static bool TryReadKeyValuePair(object item, out string label, out object? value)
    {
        label = string.Empty;
        value = null;
        Type t = item.GetType();
        if (!t.IsGenericType || t.GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
            return false;
        PropertyInfo? kp = t.GetProperty("Key");
        PropertyInfo? vp = t.GetProperty("Value");
        if (kp == null || vp == null) return false;
        label = kp.GetValue(item)?.ToString() ?? string.Empty;
        value = vp.GetValue(item);
        return true;
    }

    private static Color ColorFromNormalized(float r, float g, float b, float a)
        => Color.FromArgb(
            (int)Math.Clamp(MathF.Round(a * 255f), 0f, 255f),
            (int)Math.Clamp(MathF.Round(r * 255f), 0f, 255f),
            (int)Math.Clamp(MathF.Round(g * 255f), 0f, 255f),
            (int)Math.Clamp(MathF.Round(b * 255f), 0f, 255f));

    private static bool TryParseColorLiteral(string text, out Color color)
    {
        color = default;
        if (text.Length == 0) return false;

        if (text[0] == '#')
        {
            string hex = text[1..];
            if (hex.Length == 6
                && byte.TryParse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r6)
                && byte.TryParse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g6)
                && byte.TryParse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b6))
            {
                color = Color.FromArgb(255, r6, g6, b6);
                return true;
            }
            if (hex.Length == 8
                && byte.TryParse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r8)
                && byte.TryParse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g8)
                && byte.TryParse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b8)
                && byte.TryParse(hex.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a8))
            {
                color = Color.FromArgb(a8, r8, g8, b8);
                return true;
            }
            return false;
        }

        switch (text.ToLowerInvariant())
        {
            case "red": color = Color.FromArgb(255, 239, 68, 68); return true;
            case "green": color = Color.FromArgb(255, 34, 197, 94); return true;
            case "blue": color = Color.FromArgb(255, 59, 130, 246); return true;
            case "yellow": color = Color.FromArgb(255, 234, 179, 8); return true;
            case "orange": color = Color.FromArgb(255, 249, 115, 22); return true;
            case "purple": color = Color.FromArgb(255, 168, 85, 247); return true;
            case "cyan": color = Color.FromArgb(255, 6, 182, 212); return true;
            case "white": color = Color.White; return true;
            case "gray":
            case "grey": color = Color.FromArgb(255, 156, 163, 175); return true;
            default: return false;
        }
    }
}
