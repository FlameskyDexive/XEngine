// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime;

namespace FairyGUI
{
    public class InputEvent
    {
        public float x { get; internal set; }
        public float y { get; internal set; }
        public KeyCode keyCode { get; internal set; }
        public char character { get; internal set; }
        public EventModifiers modifiers { get; internal set; }
        public float mouseWheelDelta { get; internal set; }
        public int touchId { get; internal set; }
        public int button { get; internal set; }
        public int clickCount { get; internal set; }
        public float holdTime { get; internal set; }

        public InputEvent()
        {
            touchId = -1;
            button = -1;
            x = 0;
            y = 0;
            clickCount = 0;
            keyCode = KeyCode.Unknown;
            character = '\0';
            modifiers = EventModifiers.None;
            mouseWheelDelta = 0;
        }

        public Vector2 position => new(x, y);
        public bool isDoubleClick => clickCount > 1 && button == 0;
        public bool ctrlOrCmd => ctrl || command;

        public bool ctrl => (modifiers & EventModifiers.Control) != 0
            || Input.GetKey(KeyCode.ControlLeft) || Input.GetKey(KeyCode.ControlRight);

        public bool shift => (modifiers & EventModifiers.Shift) != 0
            || Input.GetKey(KeyCode.ShiftLeft) || Input.GetKey(KeyCode.ShiftRight);

        public bool alt => (modifiers & EventModifiers.Alt) != 0
            || Input.GetKey(KeyCode.AltLeft) || Input.GetKey(KeyCode.AltRight);

        public bool command
        {
            get
            {
                if ((modifiers & EventModifiers.Command) != 0)
                    return true;
                if (Application.RuntimePlatform == ApplicationRuntimePlatform.MacOS)
                    return Input.GetKey(KeyCode.SuperLeft) || Input.GetKey(KeyCode.SuperRight);
                return false;
            }
        }
    }
}
