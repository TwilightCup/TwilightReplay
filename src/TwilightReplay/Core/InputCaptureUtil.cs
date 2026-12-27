using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using InControl;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Captures per-frame semantic player inputs and raw mouse deltas (R4.3),
    /// and resolves viewer keybindings back to recorded action bits for
    /// <c>TwilightInputOverlay</c> playback (R6.7).
    /// </summary>
    public static class InputCaptureUtil
    {
        // Matches TwilightInputOverlay.MouseCursorOverlay.AxisToPixels.
        private const float AxisToPixels = 10f;
        private const float MoveAxisThreshold = 0.1f;
        private const float ExtendThreshold = 0.01f;

        private static Dictionary<Key, KeyCode[]> _keyToKeyCodes;
        private static bool _keyMapInitialized;

        /// <summary>
        /// Captures the local player's current controls and raw mouse movement delta.
        /// Mouse delta uses GUI pixel space (Y grows downward).
        /// </summary>
        public static PlayerInputSnapshot CaptureInput(Human human)
        {
            var snap = new PlayerInputSnapshot();
            if (human != null && human.controls != null)
            {
                HumanControls c = human.controls;
                snap.WalkForward = c.walkLocalDirection.z;
                snap.WalkRight = c.walkLocalDirection.x;
                snap.CameraPitch = c.cameraPitchAngle;
                snap.CameraYaw = c.cameraYawAngle;
                snap.LeftExtend = c.leftExtend;
                snap.RightExtend = c.rightExtend;

                ReplayActionBits bits = ReplayActionBits.None;
                if (c.jump) bits |= ReplayActionBits.Jump;
                // Human.FixedUpdate clears controls.leftGrab, controls.rightGrab, and
                // controls.shootingFirework while Spawning, Unconscious, or Dead, even
                // though controls.leftExtend/rightExtend still hold the raw grab input.
                bool suppressedGrabState =
                    human.state == HumanState.Spawning ||
                    human.state == HumanState.Unconscious ||
                    human.state == HumanState.Dead;
                if (c.leftGrab || (suppressedGrabState && c.leftExtend > ExtendThreshold))
                    bits |= ReplayActionBits.LeftGrab;
                if (c.rightGrab || (suppressedGrabState && c.rightExtend > ExtendThreshold))
                    bits |= ReplayActionBits.RightGrab;
                if (c.unconscious) bits |= ReplayActionBits.Unconscious;
                if (c.shootingFirework) bits |= ReplayActionBits.ShootFirework;

                if (c.walkLocalDirection.z > MoveAxisThreshold) bits |= ReplayActionBits.MoveForward;
                else if (c.walkLocalDirection.z < -MoveAxisThreshold) bits |= ReplayActionBits.MoveBack;

                if (c.walkLocalDirection.x > MoveAxisThreshold) bits |= ReplayActionBits.MoveRight;
                else if (c.walkLocalDirection.x < -MoveAxisThreshold) bits |= ReplayActionBits.MoveLeft;

                // Supplement action bits from live keyboard/mouse bindings when controls are active
                // so held inputs are captured even while Human.FixedUpdate suppresses grab/firework
                // actions during Spawning, Unconscious, or Dead states.
                PlayerActions kb = Options.keyboardBindings;
                if (kb != null && MenuSystem.keyboardState == KeyboardState.None)
                {
                    if (kb.Forward != null && kb.Forward.IsPressed) bits |= ReplayActionBits.MoveForward;
                    if (kb.Back != null && kb.Back.IsPressed) bits |= ReplayActionBits.MoveBack;
                    if (kb.Left != null && kb.Left.IsPressed) bits |= ReplayActionBits.MoveLeft;
                    if (kb.Right != null && kb.Right.IsPressed) bits |= ReplayActionBits.MoveRight;
                    if (kb.Jump != null && kb.Jump.IsPressed) bits |= ReplayActionBits.Jump;
                    if (kb.LeftHand != null && kb.LeftHand.IsPressed) bits |= ReplayActionBits.LeftGrab;
                    if (kb.RightHand != null && kb.RightHand.IsPressed) bits |= ReplayActionBits.RightGrab;
                    if (kb.Unconscious != null && kb.Unconscious.IsPressed) bits |= ReplayActionBits.Unconscious;
                    if (kb.ShootFireworks != null && kb.ShootFireworks.IsPressed) bits |= ReplayActionBits.ShootFirework;
                }

                snap.ActionBits = bits;
            }

            try
            {
                float mx = Input.GetAxisRaw("Mouse X");
                float my = Input.GetAxisRaw("Mouse Y");
                snap.MouseDeltaX = mx * AxisToPixels;
                // Unity Mouse Y grows upward; GUI Y grows downward.
                snap.MouseDeltaY = -my * AxisToPixels;
            }
            catch
            {
                snap.MouseDeltaX = 0f;
                snap.MouseDeltaY = 0f;
            }

            return snap;
        }

        /// <summary>
        /// Checks whether <paramref name="key"/> corresponds to an active action bit
        /// in <paramref name="input"/>, inspecting <c>Options.keyboardBindings</c> first
        /// and falling back to default HFF bindings.
        /// </summary>
        public static bool IsKeyHeldForSnapshot(KeyCode key, PlayerInputSnapshot input)
        {
            if (key == KeyCode.None || input == null)
                return false;

            ReplayActionBits bits = input.ActionBits;
            // Backward compatibility for replays recorded before CaptureInput preserved
            // LeftGrab/RightGrab during Spawning/Unconscious/Dead states: LeftExtend and
            // RightExtend were still recorded from HumanControls.
            if (input.LeftExtend > ExtendThreshold)
                bits |= ReplayActionBits.LeftGrab;
            if (input.RightExtend > ExtendThreshold)
                bits |= ReplayActionBits.RightGrab;
            if (bits == ReplayActionBits.None)
                return false;

            PlayerActions kb = Options.keyboardBindings;
            if (kb != null)
            {
                bool matchedAnyBinding = false;
                if (ActionMatchesKey(kb.Forward, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.MoveForward) != 0) return true;
                }
                if (ActionMatchesKey(kb.Back, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.MoveBack) != 0) return true;
                }
                if (ActionMatchesKey(kb.Left, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.MoveLeft) != 0) return true;
                }
                if (ActionMatchesKey(kb.Right, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.MoveRight) != 0) return true;
                }
                if (ActionMatchesKey(kb.Jump, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.Jump) != 0) return true;
                }
                if (ActionMatchesKey(kb.LeftHand, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.LeftGrab) != 0) return true;
                }
                if (ActionMatchesKey(kb.RightHand, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.RightGrab) != 0) return true;
                }
                if (ActionMatchesKey(kb.Unconscious, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.Unconscious) != 0) return true;
                }
                if (ActionMatchesKey(kb.ShootFireworks, key))
                {
                    matchedAnyBinding = true;
                    if ((bits & ReplayActionBits.ShootFirework) != 0) return true;
                }

                if (matchedAnyBinding)
                    return false;
            }

            // Fallback to default HFF bindings when no binding matched.
            switch (key)
            {
                case KeyCode.W: return (bits & ReplayActionBits.MoveForward) != 0;
                case KeyCode.S: return (bits & ReplayActionBits.MoveBack) != 0;
                case KeyCode.A: return (bits & ReplayActionBits.MoveLeft) != 0;
                case KeyCode.D: return (bits & ReplayActionBits.MoveRight) != 0;
                case KeyCode.Space: return (bits & ReplayActionBits.Jump) != 0;
                case KeyCode.Mouse0: return (bits & ReplayActionBits.LeftGrab) != 0;
                case KeyCode.Mouse1: return (bits & ReplayActionBits.RightGrab) != 0;
                case KeyCode.Y: return (bits & ReplayActionBits.Unconscious) != 0;
                case KeyCode.E: return (bits & ReplayActionBits.ShootFirework) != 0;
                default: return false;
            }
        }

        private static bool ActionMatchesKey(PlayerAction action, KeyCode target)
        {
            if (action == null)
                return false;

            ReadOnlyCollection<BindingSource> bindings = action.Bindings;
            if (bindings == null)
                return false;

            for (int i = 0; i < bindings.Count; i++)
            {
                BindingSource src = bindings[i];
                var keySrc = src as KeyBindingSource;
                if (keySrc != null)
                {
                    KeyCombo combo = keySrc.Control;
                    for (int k = 0; k < combo.IncludeCount; k++)
                    {
                        Key inControlKey = combo.GetInclude(k);
                        if (InControlKeyMatchesKeyCode(inControlKey, target))
                            return true;
                    }
                    continue;
                }

                var mouseSrc = src as MouseBindingSource;
                if (mouseSrc != null)
                {
                    if (MouseMatchesKeyCode(mouseSrc.Control, target))
                        return true;
                }
            }

            return false;
        }

        private static bool MouseMatchesKeyCode(Mouse mouse, KeyCode target)
        {
            switch (mouse)
            {
                case Mouse.LeftButton: return target == KeyCode.Mouse0;
                case Mouse.RightButton: return target == KeyCode.Mouse1;
                case Mouse.MiddleButton: return target == KeyCode.Mouse2;
                case Mouse.Button4: return target == KeyCode.Mouse3;
                case Mouse.Button5: return target == KeyCode.Mouse4;
                case Mouse.Button6: return target == KeyCode.Mouse5;
                case Mouse.Button7: return target == KeyCode.Mouse6;
                default: return false;
            }
        }

        private static bool InControlKeyMatchesKeyCode(Key key, KeyCode target)
        {
            EnsureKeyMap();
            if (_keyToKeyCodes == null)
                return false;

            KeyCode[] codes;
            if (_keyToKeyCodes.TryGetValue(key, out codes) && codes != null)
            {
                for (int i = 0; i < codes.Length; i++)
                {
                    if (codes[i] == target)
                        return true;
                }
            }
            return false;
        }

        private static void EnsureKeyMap()
        {
            if (_keyMapInitialized)
                return;
            _keyMapInitialized = true;

            try
            {
                FieldInfo keyCodesField = typeof(KeyInfo).GetField("keyCodes", BindingFlags.Instance | BindingFlags.NonPublic);
                if (keyCodesField == null || KeyInfo.KeyList == null)
                    return;

                var map = new Dictionary<Key, KeyCode[]>(KeyInfo.KeyList.Length);
                for (int i = 0; i < KeyInfo.KeyList.Length; i++)
                {
                    KeyInfo info = KeyInfo.KeyList[i];
                    var codes = keyCodesField.GetValue(info) as KeyCode[];
                    if (codes != null)
                        map[info.Key] = codes;
                }
                _keyToKeyCodes = map;
            }
            catch
            {
                _keyToKeyCodes = null;
            }
        }
    }
}
