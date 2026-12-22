// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime;

namespace FairyGUI
{
    /// <summary>
    /// Bridges FairyGUI's <see cref="IKeyboard"/> abstraction to XEngine's
    /// <see cref="Input.SetTextInputEnabled"/> / <see cref="Input.TextInputState"/> text-input service.
    /// </summary>
    public class TouchScreenKeyboard : IKeyboard
    {
        private bool _opened;
        private string? _lastText;

        public bool done => !_opened || (Input.HasTextInputSupport && !Input.TextInputState.IsActive);

        public bool supportsCaret => false;

        public string? GetInput()
        {
            if (!_opened)
                return null;

            if (!Input.HasTextInputSupport)
                return null;

            TextInputState state = Input.TextInputState;
            string current = state.Text ?? string.Empty;
            if (!state.IsActive)
                _opened = false;

            if (current != _lastText)
            {
                _lastText = current;
                return current;
            }

            return null;
        }

        public void Open(string text, bool autocorrection, bool multiline, bool secure, bool alert, string? textPlaceholder, int keyboardType, bool hideInput)
        {
            _opened = true;
            _lastText = text ?? string.Empty;
            Input.SetTextInputOptions((XEngine.Runtime.UI.TouchScreenKeyboardType)keyboardType, secure);
            Input.SetTextInputState(_lastText, _lastText.Length, 0);
            Input.SetTextInputEnabled(true);
        }

        public void Close()
        {
            if (!_opened)
                return;

            _opened = false;
            Input.SetTextInputEnabled(false);
        }
    }
}
