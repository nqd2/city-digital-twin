using UnityEngine;
using UnityEngine.InputSystem;

namespace Project.Visualization.Player
{
    /// <summary>
    /// Reads physical movement keys (WASD, Arrow keys, Space, Shift, Ctrl) via Unity's Input System
    /// (<see cref="Keyboard.current"/>) with automatic fallback to <see cref="Input.GetKey(KeyCode)"/>.
    /// </summary>
    public static class RawMovementInput
    {
        public static bool IsKeyHeld(KeyCode key)
        {
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                switch (key)
                {
                    case KeyCode.W: if (kb.wKey.isPressed) return true; break;
                    case KeyCode.A: if (kb.aKey.isPressed) return true; break;
                    case KeyCode.S: if (kb.sKey.isPressed) return true; break;
                    case KeyCode.D: if (kb.dKey.isPressed) return true; break;
                    case KeyCode.UpArrow: if (kb.upArrowKey.isPressed) return true; break;
                    case KeyCode.DownArrow: if (kb.downArrowKey.isPressed) return true; break;
                    case KeyCode.LeftArrow: if (kb.leftArrowKey.isPressed) return true; break;
                    case KeyCode.RightArrow: if (kb.rightArrowKey.isPressed) return true; break;
                    case KeyCode.Space: if (kb.spaceKey.isPressed) return true; break;
                    case KeyCode.LeftShift: if (kb.leftShiftKey.isPressed) return true; break;
                    case KeyCode.RightShift: if (kb.rightShiftKey.isPressed) return true; break;
                    case KeyCode.LeftControl: if (kb.leftCtrlKey.isPressed) return true; break;
                    case KeyCode.RightControl: if (kb.rightCtrlKey.isPressed) return true; break;
                }
            }
            return Input.GetKey(key);
        }

        public static void ReadHorizontalVertical(out float horizontal, out float vertical)
        {
            horizontal = 0f;
            vertical = 0f;
            if (IsKeyHeld(KeyCode.D) || IsKeyHeld(KeyCode.RightArrow)) horizontal += 1f;
            if (IsKeyHeld(KeyCode.A) || IsKeyHeld(KeyCode.LeftArrow)) horizontal -= 1f;
            if (IsKeyHeld(KeyCode.W) || IsKeyHeld(KeyCode.UpArrow)) vertical += 1f;
            if (IsKeyHeld(KeyCode.S) || IsKeyHeld(KeyCode.DownArrow)) vertical -= 1f;
        }
    }
}
