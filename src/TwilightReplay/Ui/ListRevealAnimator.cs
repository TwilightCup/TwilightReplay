using System.Collections.Generic;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Animates replay list entries sequentially from top to bottom on list load,
    /// fading each entry in while sliding it left from a slight rightward offset
    /// into its resting layout slot.
    /// </summary>
    internal sealed class ListRevealAnimator : MonoBehaviour
    {
        public const float DefaultSlideOffsetX = 28f;
        public const float DefaultItemDuration = 0.24f;
        public const float DefaultStaggerDelay = 0.032f;
        public const int DefaultMaxStaggerSteps = 16;
        private const float MaxStepDelta = 0.033f;

        private struct Entry
        {
            public RectTransform Target;
            public CanvasGroup Group;
            public float StartOffsetX;
            public float Delay;
            public bool Done;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        private float _slideOffsetX = DefaultSlideOffsetX;
        private float _itemDuration = DefaultItemDuration;
        private float _staggerDelay = DefaultStaggerDelay;
        private int _maxStaggerSteps = DefaultMaxStaggerSteps;
        private float _initialDelay;
        private int _firstVisibleIndex;
        private float _elapsed;
        private int _startFrame = -1;
        private bool _active;

        /// <summary>
        /// Gets whether a staggered reveal animation is currently running.
        /// </summary>
        public bool IsActive { get { return _active; } }

        /// <summary>
        /// Resets any in-flight reveal pass and prepares a fresh staggered animation.
        /// </summary>
        public void Begin(
            float slideOffsetX = DefaultSlideOffsetX,
            float itemDuration = DefaultItemDuration,
            float staggerDelay = DefaultStaggerDelay,
            int maxStaggerSteps = DefaultMaxStaggerSteps,
            float initialDelay = 0f,
            int firstVisibleIndex = 0)
        {
            _entries.Clear();
            _slideOffsetX = Mathf.Max(0f, slideOffsetX);
            _itemDuration = Mathf.Max(0.01f, itemDuration);
            _staggerDelay = Mathf.Max(0f, staggerDelay);
            _maxStaggerSteps = Mathf.Max(0, maxStaggerSteps);
            _initialDelay = Mathf.Max(0f, initialDelay);
            _firstVisibleIndex = Mathf.Max(0, firstVisibleIndex);
            _elapsed = 0f;
            _startFrame = Time.frameCount;
            _active = false;
        }

        /// <summary>
        /// Stops any active animation and clears tracked entries.
        /// </summary>
        public void Clear()
        {
            _entries.Clear();
            _active = false;
        }

        /// <summary>
        /// Registers a row's visual container (stretched inside its layout slot) and
        /// places it in its initial transparent state. Single-item lists fade in place
        /// without horizontal translation; multi-item lists slide every entry (including
        /// the first) left from the configured rightward offset.
        /// </summary>
        public void AddItem(RectTransform target, CanvasGroup group, int index)
        {
            if (target == null || group == null)
                return;

            int relativeIndex = Mathf.Clamp(index - _firstVisibleIndex, 0, _maxStaggerSteps);
            float delay = _initialDelay + relativeIndex * _staggerDelay;

            float startOffsetX;
            if (_entries.Count == 0)
            {
                // Keep the first item stationary until a second item confirms a multi-item list.
                startOffsetX = 0f;
            }
            else
            {
                if (_entries.Count == 1 && _slideOffsetX > 0f)
                {
                    Entry first = _entries[0];
                    first.StartOffsetX = _slideOffsetX;
                    if (first.Target != null && first.Target)
                        first.Target.anchoredPosition = new Vector2(_slideOffsetX, 0f);
                    _entries[0] = first;
                }
                startOffsetX = _slideOffsetX;
            }

            target.anchorMin = Vector2.zero;
            target.anchorMax = Vector2.one;
            target.sizeDelta = Vector2.zero;
            target.anchoredPosition = new Vector2(startOffsetX, 0f);
            group.alpha = 0f;

            _entries.Add(new Entry
            {
                Target = target,
                Group = group,
                StartOffsetX = startOffsetX,
                Delay = delay,
                Done = false
            });
            _active = true;
        }

        private void Update()
        {
            if (!_active)
                return;

            // Keep frame 0 strictly at the initial offset/alpha even if Update runs on the creation frame.
            if (Time.frameCount == _startFrame)
                return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, MaxStepDelta);
            if (dt <= 0f)
                return;

            _elapsed += dt;

            bool anyRemaining = false;
            int count = _entries.Count;
            for (int i = 0; i < count; i++)
            {
                Entry entry = _entries[i];
                if (entry.Done)
                    continue;

                if (entry.Target == null || !entry.Target || entry.Group == null || !entry.Group)
                {
                    entry.Done = true;
                    _entries[i] = entry;
                    continue;
                }

                float localTime = _elapsed - entry.Delay;
                if (localTime <= 0f)
                {
                    anyRemaining = true;
                    continue;
                }

                float t = localTime / _itemDuration;
                if (t >= 1f)
                {
                    entry.Target.anchoredPosition = Vector2.zero;
                    entry.Group.alpha = 1f;
                    entry.Done = true;
                    _entries[i] = entry;
                    continue;
                }

                float inv = 1f - t;
                float fadeEase = 1f - (inv * inv);
                entry.Group.alpha = fadeEase;

                if (entry.StartOffsetX > 0f)
                {
                    float slideEase = 1f - (inv * inv * inv);
                    entry.Target.anchoredPosition = new Vector2(entry.StartOffsetX * (1f - slideEase), 0f);
                }
                anyRemaining = true;
            }

            if (!anyRemaining)
                _active = false;
        }

        /// <summary>
        /// Immediately snaps all unfinished entries to their final resting position
        /// and full opacity, stopping the active reveal pass.
        /// </summary>
        public void FinishImmediately()
        {
            if (!_active)
                return;

            int count = _entries.Count;
            for (int i = 0; i < count; i++)
            {
                Entry entry = _entries[i];
                if (entry.Done)
                    continue;

                if (entry.Target != null && entry.Target)
                    entry.Target.anchoredPosition = Vector2.zero;
                if (entry.Group != null && entry.Group)
                    entry.Group.alpha = 1f;

                entry.Done = true;
                _entries[i] = entry;
            }
            _active = false;
        }

        private void OnDisable()
        {
            FinishImmediately();
        }
    }
}
