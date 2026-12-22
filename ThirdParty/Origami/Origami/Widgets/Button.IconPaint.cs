using System;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.OrigamiUI;

public sealed partial class ButtonBuilder
{
    private const string IconPaintStateKey = "origami.button.icon-paint";

    private object IconPaintSource(ref ElementHandle handle, in ButtonRenderSnapshot snapshot, out bool volatileIcon)
    {
        // Only icons actually consumed by PaintDefault participate. Loading replaces the
        // leading icon with a spinner; IconOnly suppresses the trailing slot.
        var leading = snapshot.Loading ? null : snapshot.LeadingIconObj;
        var trailing = snapshot.IconOnly ? null : snapshot.TrailingIconObj;
        volatileIcon = leading != null && leading is not IStableOrigamiIcon
            || trailing != null && trailing is not IStableOrigamiIcon;
        var state = _paper.GetElementStorage<IconPaintState?>(handle, IconPaintStateKey, null);
        if (volatileIcon || leading == null && trailing == null)
        {
            state?.Clear();
            return s_buttonPaintSource;
        }
        if (state == null)
        {
            state = new IconPaintState();
            _paper.SetElementStorage(handle, IconPaintStateKey, state);
        }
        return state.Bind(leading, (leading as IStableOrigamiIcon)?.PaintDependency,
            trailing, (trailing as IStableOrigamiIcon)?.PaintDependency);
    }

    // One state per Paper element; only the current icon/resource references are retained.
    // Changing a resource replaces the identity stamp. Unchanged frames reuse it without
    // hashing, boxing or allocation; an old retained snapshot owns only an empty stamp.
    private sealed class IconPaintState
    {
        private object? _leading, _leadingDependency, _trailing, _trailingDependency, _stamp;

        internal object Bind(object? leading, object? leadingDependency, object? trailing, object? trailingDependency)
        {
            if (_stamp == null || !ReferenceEquals(leading, _leading) || !ReferenceEquals(leadingDependency, _leadingDependency)
                || !ReferenceEquals(trailing, _trailing) || !ReferenceEquals(trailingDependency, _trailingDependency))
            {
                _leading = leading; _leadingDependency = leadingDependency;
                _trailing = trailing; _trailingDependency = trailingDependency;
                _stamp = new object();
            }
            return _stamp;
        }

        internal void Clear()
            => (_leading, _leadingDependency, _trailing, _trailingDependency, _stamp) = (null, null, null, null, null);
    }
}
