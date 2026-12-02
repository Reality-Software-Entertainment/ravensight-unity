#if ENABLE_INPUT_SYSTEM
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace RealitySE
{
    /// <summary>
    /// The playtest's input as the game's own Input System devices: a virtual
    /// mouse, keyboard, gamepad and touch screen, added with
    /// <c>InputSystem.AddDevice</c> when the playtest link starts and fed with
    /// <c>InputSystem.QueueStateEvent</c>, so actions, <c>Mouse.current</c>
    /// and the UI input module read them as any other device. They are
    /// removed when the link ends. Compiled only when the project has the
    /// Input System package and runs only with the Input System turned on in
    /// the player settings (Active Input Handling: Input System or Both).
    ///
    /// While the link runs, the Input System keeps devices on when the game's
    /// window loses focus (<c>BackgroundBehavior.IgnoreFocus</c>), so input
    /// reaches a game playing beside the terminal; the game's own setting comes
    /// back when the link ends.
    /// </summary>
    public sealed class RavensightPlaytestInputSystem : IRavensightPlaytestInput
    {
        private Mouse _mouse;
        private Keyboard _keyboard;
        private Gamepad _gamepad;
        private Touchscreen _touch;
        private readonly HashSet<Key> _held = new HashSet<Key>();
        private Vector2 _position;
        private int _buttons;
        private InputSettings.BackgroundBehavior? _initialBackground;

        [UnityEngine.Scripting.Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            if (RavensightPlaytestFrames.InputBackend == null) RavensightPlaytestFrames.InputBackend = new RavensightPlaytestInputSystem();
        }

        public bool Start()
        {
            _mouse = InputSystem.AddDevice<Mouse>("RavensightPlaytestMouse");
            _keyboard = InputSystem.AddDevice<Keyboard>("RavensightPlaytestKeyboard");
            _gamepad = InputSystem.AddDevice<Gamepad>("RavensightPlaytestGamepad");
            _touch = InputSystem.AddDevice<Touchscreen>("RavensightPlaytestTouchscreen");
            if (InputSystem.settings != null)
            {
                _initialBackground = InputSystem.settings.backgroundBehavior;
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            }
            _position = new Vector2(Screen.width / 2f, Screen.height / 2f);
            return true;
        }

        private void QueueMouse(Vector2 delta, Vector2 scroll)
        {
            MouseState state = new MouseState { position = _position, delta = delta, scroll = scroll, buttons = (ushort)_buttons };
            InputSystem.QueueStateEvent(_mouse, state);
        }

        public void Pointer(Vector2 screen, int button, bool? down)
        {
            // A locked cursor stays put: a click there presses a button and never turns a first person view.
            if (Cursor.lockState != CursorLockMode.None)
            {
                if (down.HasValue)
                {
                    if (down.Value) _buttons |= 1 << button;
                    else _buttons &= ~(1 << button);
                }
                QueueMouse(Vector2.zero, Vector2.zero);
                return;
            }
            Vector2 delta = screen - _position;
            _position = screen;
            if (down.HasValue)
            {
                if (down.Value) _buttons |= 1 << button;
                else _buttons &= ~(1 << button);
            }
            QueueMouse(delta, Vector2.zero);
        }

        public void Look(Vector2 delta)
        {
            QueueMouse(delta, Vector2.zero);
        }

        public void Wheel(Vector2 screen, float notches)
        {
            Vector2 delta = Cursor.lockState != CursorLockMode.None ? Vector2.zero : screen - _position;
            if (Cursor.lockState == CursorLockMode.None) _position = screen;
            // With the Input System's default uniform scroll range a wheel notch reads as 1.
            float scale = InputSystem.settings != null && InputSystem.settings.scrollDeltaBehavior == InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange ? 120f : 1f;
            QueueMouse(delta, new Vector2(0f, notches * scale));
        }

        public bool Key(string inputSystemKey, bool down)
        {
            Key key;
            if (string.IsNullOrEmpty(inputSystemKey) || !Enum.TryParse(inputSystemKey, false, out key) || key == UnityEngine.InputSystem.Key.None) return false;
            if (down) _held.Add(key);
            else _held.Remove(key);
            Key[] keys = new Key[_held.Count];
            _held.CopyTo(keys);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(keys));
            return true;
        }

        public void Text(string text)
        {
            foreach (char c in text) InputSystem.QueueTextEvent(_keyboard, c);
        }

        public void Pad(uint buttons, Vector2 left, Vector2 right, float leftTrigger, float rightTrigger)
        {
            GamepadState state = new GamepadState { buttons = buttons, leftStick = left, rightStick = right, leftTrigger = leftTrigger, rightTrigger = rightTrigger };
            InputSystem.QueueStateEvent(_gamepad, state);
        }

        public void Touch(int finger, Vector2 screen, int phase)
        {
            UnityEngine.InputSystem.TouchPhase p = phase == 0 ? UnityEngine.InputSystem.TouchPhase.Began : phase == 1 ? UnityEngine.InputSystem.TouchPhase.Moved : UnityEngine.InputSystem.TouchPhase.Ended;
            InputSystem.QueueStateEvent(_touch, new TouchState { touchId = finger + 1, phase = p, position = screen });
        }

        public void Stop()
        {
            foreach (InputDevice device in new InputDevice[] { _mouse, _keyboard, _gamepad, _touch })
            {
                if (device != null && device.added) InputSystem.RemoveDevice(device);
            }
            _mouse = null;
            _keyboard = null;
            _gamepad = null;
            _touch = null;
            _held.Clear();
            _buttons = 0;
            if (_initialBackground.HasValue && InputSystem.settings != null) InputSystem.settings.backgroundBehavior = _initialBackground.Value;
        }
    }
}
#endif
