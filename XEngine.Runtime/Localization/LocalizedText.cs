// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;

namespace XEngine.Runtime.I18n;

/// <summary>
/// Binds a <see cref="TextComponent"/> to an engine localization table entry.
/// Automatically updates displayed text, RTL direction, horizontal alignment flip, and optional
/// per-locale font when <see cref="Localization.SetLocale"/> is called at runtime.
/// </summary>
[AddComponentMenu("UI/Localized Text")]
public sealed class LocalizedText : MonoBehaviour
{
    [SerializeField] public string Table = "Default";
    [SerializeField] public string Key = string.Empty;
    [SerializeField] public bool UsePlural;
    [SerializeField] public int PluralCount;
    [SerializeField] public bool ApplyLocaleFont = true;
    [SerializeField] public bool ApplyDirection = true;
    [SerializeField] public bool FlipHorizontalAlignmentForRtl = true;

    private object? _args;
    private TextComponent? _textComponent;
    private TextAlignment _authoredAlignment = TextAlignment.TopLeft;
    private bool _capturedAlignment;
    private bool _subscribed;

    public override void OnEnable()
    {
        Subscribe();
        Refresh();
    }

    public override void OnDisable() => Unsubscribe();

    public override void OnDispose()
    {
        Unsubscribe();
        base.OnDispose();
    }

    public void SetEntry(string table, string key, object? args = null)
    {
        Table = table;
        Key = key;
        UsePlural = false;
        _args = args;
        Refresh();
    }

    public void SetPlural(string table, string key, int count, object? args = null)
    {
        Table = table;
        Key = key;
        UsePlural = true;
        PluralCount = count;
        _args = args;
        Refresh();
    }

    public void SetArgs(object? args)
    {
        _args = args;
        Refresh();
    }

    public void Refresh()
    {
        if (IsDisposed || GameObject == null) return;
        _textComponent ??= GameObject.GetComponent<TextComponent>();
        if (_textComponent == null || string.IsNullOrEmpty(Key)) return;

        if (!_capturedAlignment)
        {
            _authoredAlignment = _textComponent.Alignment;
            _capturedAlignment = true;
        }

        string formatted = UsePlural
            ? Localization.GetPlural(Table, Key, PluralCount, _args)
            : Localization.Get(Table, Key, _args);

        _textComponent.Text = formatted;

        if (ApplyDirection)
        {
            bool rtl = Localization.IsCurrentRightToLeft;
            _textComponent.RightToLeft = rtl;
            if (FlipHorizontalAlignmentForRtl)
                _textComponent.Alignment = rtl ? FlipHorizontal(_authoredAlignment) : _authoredAlignment;
        }

        if (ApplyLocaleFont)
        {
            FontAsset? localeFont = Localization.GetLocaleFont();
            if (localeFont != null)
                _textComponent.Font = new AssetRef<FontAsset>(localeFont);
        }
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        Localization.LocaleChanged += OnLocaleChanged;
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        Localization.LocaleChanged -= OnLocaleChanged;
        _subscribed = false;
    }

    private void OnLocaleChanged(string oldLocale, string newLocale) => Refresh();

    private static TextAlignment FlipHorizontal(TextAlignment align)
    {
        bool hasLeft = (align & TextAlignment.Left) != 0;
        bool hasRight = (align & TextAlignment.Right) != 0;
        if (hasLeft == hasRight) return align;
        return (align & ~(TextAlignment.Left | TextAlignment.Right))
            | (hasLeft ? TextAlignment.Right : TextAlignment.Left);
    }
}
