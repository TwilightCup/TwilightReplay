using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace TwilightReplay
{
    /// <summary>
    /// Pooled row instance managed by <see cref="VirtualListView"/>.
    /// </summary>
    internal sealed class VirtualRowSlot
    {
        public GameObject Root;
        public RectTransform SlotRt;
        public RectTransform VisualRt;
        public CanvasGroup VisualCg;
        public object View;
        public int BoundIndex = -1;
    }

    /// <summary>
    /// Fixed-height virtualized vertical list driver backed by a <see cref="ScrollRect"/>.
    /// Recycles a small pool of <see cref="VirtualRowSlot"/> objects with zero per-scroll
    /// allocations and coordinates staggered reveal animations on visible rows only.
    /// </summary>
    internal sealed class VirtualListView : MonoBehaviour
    {
        private static readonly Comparison<VirtualRowSlot> SlotIndexComparison = CompareSlotByBoundIndex;

        private ScrollRect _scrollRect;
        private RectTransform _content;
        private float _rowHeight;
        private float _rowSpacing;
        private float _padLeft;
        private float _padRight;
        private float _padTop;
        private float _padBottom;
        private int _bufferRows = 2;
        private int _fallbackVisibleRows = 12;
        private Func<Transform, int, VirtualRowSlot> _createRow;
        private Action<VirtualRowSlot, int> _bindRow;

        private int _itemCount;
        private readonly List<VirtualRowSlot> _pool = new List<VirtualRowSlot>();
        private readonly List<VirtualRowSlot> _freeSlots = new List<VirtualRowSlot>();
        private readonly List<VirtualRowSlot> _revealScratch = new List<VirtualRowSlot>();
        private bool[] _boundFlags = new bool[32];

        private ListRevealAnimator _revealAnimator;
        private float _lastRevealScrollY;
        private float _lastViewportHeight = -1f;
        private bool _lastScrollbarVisible;
        private bool _initialized;
        private int _pendingEnsureIndex = -1;
        private bool _pendingEnsureSmooth;
        private bool _hasPendingRestoreScrollY;
        private float _pendingRestoreScrollY;

        public int ItemCount { get { return _itemCount; } }

        public float CurrentScrollY { get { return GetEffectiveScrollY(); } }

        public int FirstVisibleIndex
        {
            get
            {
                if (_itemCount <= 0 || _content == null)
                    return 0;

                float stride = GetStride();
                float scrollY = Mathf.Max(0f, _content.anchoredPosition.y - _padTop);
                int idx = Mathf.FloorToInt(scrollY / stride);
                return Mathf.Clamp(idx, 0, _itemCount - 1);
            }
        }

        /// <summary>
        /// Binds the virtual list view to a scroll container and row lifecycle callbacks.
        /// </summary>
        public void Initialize(
            ScrollRect scrollRect,
            RectTransform content,
            float rowHeight,
            float rowSpacing,
            float padLeft,
            float padRight,
            float padTop,
            float padBottom,
            Func<Transform, int, VirtualRowSlot> createRow,
            Action<VirtualRowSlot, int> bindRow,
            int bufferRows = 2,
            int fallbackVisibleRows = 12)
        {
            UnsubscribeScroll();

            _scrollRect = scrollRect;
            _content = content;
            _rowHeight = rowHeight;
            _rowSpacing = rowSpacing;
            _padLeft = padLeft;
            _padRight = padRight;
            _padTop = padTop;
            _padBottom = padBottom;
            _createRow = createRow;
            _bindRow = bindRow;
            _bufferRows = Mathf.Max(0, bufferRows);
            _fallbackVisibleRows = Mathf.Max(1, fallbackVisibleRows);

            if (_scrollRect != null)
                _scrollRect.onValueChanged.AddListener(OnScrollValueChanged);

            _initialized = true;
            _lastViewportHeight = GetViewportHeight();
            UpdateContentHeight();
            NotifyScrollbarLayoutIfChanged();
        }

        /// <summary>
        /// Updates row sizing and content padding, resizing pooled slots and reclamping scroll.
        /// </summary>
        public void ConfigureMetrics(
            float rowHeight,
            float rowSpacing,
            float padLeft,
            float padRight,
            float padTop,
            float padBottom)
        {
            _rowHeight = rowHeight;
            _rowSpacing = rowSpacing;
            _padLeft = padLeft;
            _padRight = padRight;
            _padTop = padTop;
            _padBottom = padBottom;

            UpdateContentHeight();
            ClampScrollY();

            for (int i = 0; i < _pool.Count; i++)
            {
                VirtualRowSlot slot = _pool[i];
                if (slot == null || slot.SlotRt == null)
                    continue;
                ApplySlotHorizontalMetrics(slot.SlotRt);
                if (slot.BoundIndex >= 0)
                    PositionSlot(slot.SlotRt, slot.BoundIndex);
            }

            UpdateVisibleRows(false);
            NotifyScrollbarLayoutIfChanged();
        }

        /// <summary>
        /// Sets the logical item count, resizes content, optionally resets scroll, and refreshes slots.
        /// </summary>
        public void SetItemCount(int itemCount, bool resetScroll, bool rebindAllVisible = true)
        {
            _itemCount = Mathf.Max(0, itemCount);
            _pendingEnsureIndex = -1;
            UpdateContentHeight();

            if (resetScroll)
            {
                _hasPendingRestoreScrollY = false;
                SmoothScrollRect smooth = _scrollRect as SmoothScrollRect;
                if (smooth != null)
                    smooth.ResetToTop();
                else
                    SetScrollYImmediate(0f);
            }
            else
            {
                ClampScrollY();
            }

            UpdateVisibleRows(rebindAllVisible);
            NotifyScrollbarLayoutIfChanged();
        }

        /// <summary>
        /// Rebinds the active slot currently displaying <paramref name="dataIndex"/>, if any.
        /// </summary>
        public void RefreshItem(int dataIndex)
        {
            if (_bindRow == null || dataIndex < 0)
                return;

            VirtualRowSlot slot = FindSlotForIndex(dataIndex);
            if (slot != null)
                _bindRow(slot, dataIndex);
        }

        /// <summary>
        /// Rebinds every currently active pooled slot.
        /// </summary>
        public void RefreshAllVisible()
        {
            if (_bindRow == null)
                return;

            for (int i = 0; i < _pool.Count; i++)
            {
                VirtualRowSlot slot = _pool[i];
                if (slot != null && slot.BoundIndex >= 0 && slot.Root != null && slot.Root.activeSelf)
                    _bindRow(slot, slot.BoundIndex);
            }
        }

        /// <summary>
        /// Finds the active pooled slot currently bound to <paramref name="dataIndex"/>.
        /// </summary>
        public VirtualRowSlot FindSlotForIndex(int dataIndex)
        {
            for (int i = 0; i < _pool.Count; i++)
            {
                VirtualRowSlot slot = _pool[i];
                if (slot != null && slot.BoundIndex == dataIndex && slot.Root != null && slot.Root.activeSelf)
                    return slot;
            }
            return null;
        }

        /// <summary>
        /// Iterates every active pooled slot and invokes <paramref name="action"/> with its bound index.
        /// </summary>
        public void ForEachActiveSlot(Action<VirtualRowSlot, int> action)
        {
            if (action == null)
                return;

            for (int i = 0; i < _pool.Count; i++)
            {
                VirtualRowSlot slot = _pool[i];
                if (slot != null && slot.BoundIndex >= 0 && slot.Root != null && slot.Root.activeSelf)
                    action(slot, slot.BoundIndex);
            }
        }

        /// <summary>
        /// Ensures the row at <paramref name="index"/> is fully visible within the viewport,
        /// scrolling smoothly when <paramref name="smooth"/> is true or snapping immediately otherwise.
        /// Defers until the first valid viewport layout pass if viewport height is not yet resolved.
        /// </summary>
        public void EnsureItemVisible(int index, bool smooth = true)
        {
            if (!_initialized || _content == null || _itemCount <= 0)
                return;

            int clampedIndex = Mathf.Clamp(index, 0, _itemCount - 1);
            float vpHeight = GetViewportHeight();
            if (vpHeight <= 1f)
            {
                _pendingEnsureIndex = clampedIndex;
                _pendingEnsureSmooth = smooth;
                return;
            }

            _pendingEnsureIndex = -1;

            float contentHeight = ComputeContentHeight();
            float maxY = Mathf.Max(0f, contentHeight - vpHeight);
            if (maxY <= 0.5f)
            {
                ScrollToYInternal(0f, smooth);
                return;
            }

            float stride = GetStride();
            float itemTop = _padTop + clampedIndex * stride;
            float itemBottom = itemTop + _rowHeight;

            float currentY = GetEffectiveScrollY();
            float visibleTop = currentY + _padTop;
            float visibleBottom = currentY + vpHeight - _padBottom;

            float targetY;
            if (itemTop < visibleTop)
                targetY = itemTop - _padTop;
            else if (itemBottom > visibleBottom)
                targetY = itemBottom + _padBottom - vpHeight;
            else
                return;

            targetY = Mathf.Clamp(targetY, 0f, maxY);
            ScrollToYInternal(targetY, smooth);
        }

        /// <summary>
        /// Restores the vertical scroll offset to <paramref name="y"/> (clamped to content bounds).
        /// Defers until the first valid viewport layout pass if viewport height is not yet resolved.
        /// </summary>
        public void RestoreScrollY(float y)
        {
            if (!_initialized || _content == null)
                return;

            float clampedTarget = Mathf.Max(0f, y);
            float vpHeight = GetViewportHeight();
            if (vpHeight <= 1f)
            {
                _pendingRestoreScrollY = clampedTarget;
                _hasPendingRestoreScrollY = true;
                return;
            }

            _hasPendingRestoreScrollY = false;
            float maxY = Mathf.Max(0f, ComputeContentHeight() - vpHeight);
            SetScrollYImmediate(Mathf.Clamp(clampedTarget, 0f, maxY));
            UpdateVisibleRows(false);
        }

        /// <summary>
        /// Runs a staggered reveal animation over the currently visible viewport range only.
        /// Buffer rows outside the visible range are snapped to rest immediately.
        /// </summary>
        public void PlayReveal(
            ListRevealAnimator animator,
            float slideOffsetX,
            float itemDuration,
            float staggerDelay,
            int maxStaggerSteps,
            float initialDelay)
        {
            _revealAnimator = animator;
            if (animator == null)
                return;

            animator.Clear();
            if (_itemCount <= 0 || _content == null)
                return;

            _lastRevealScrollY = _content.anchoredPosition.y;

            float stride = GetStride();
            float vpHeight = GetViewportHeight();
            int visFirst = FirstVisibleIndex;
            int visibleCount = vpHeight <= 1f
                ? _fallbackVisibleRows
                : Mathf.CeilToInt(vpHeight / stride) + 1;
            int visLast = Mathf.Min(_itemCount - 1, visFirst + visibleCount - 1);

            _revealScratch.Clear();
            for (int i = 0; i < _pool.Count; i++)
            {
                VirtualRowSlot slot = _pool[i];
                if (slot == null || slot.BoundIndex < 0 || slot.Root == null || !slot.Root.activeSelf)
                    continue;

                if (slot.BoundIndex >= visFirst && slot.BoundIndex <= visLast)
                {
                    _revealScratch.Add(slot);
                }
                else
                {
                    if (slot.VisualRt != null && slot.VisualRt)
                        slot.VisualRt.anchoredPosition = Vector2.zero;
                    if (slot.VisualCg != null && slot.VisualCg)
                        slot.VisualCg.alpha = 1f;
                }
            }

            _revealScratch.Sort(SlotIndexComparison);

            animator.Begin(slideOffsetX, itemDuration, staggerDelay, maxStaggerSteps, initialDelay, visFirst);
            for (int i = 0; i < _revealScratch.Count; i++)
            {
                VirtualRowSlot slot = _revealScratch[i];
                animator.AddItem(slot.VisualRt, slot.VisualCg, slot.BoundIndex);
            }
            _revealScratch.Clear();
        }

        private void LateUpdate()
        {
            if (!_initialized)
                return;

            float vpHeight = GetViewportHeight();
            if (Mathf.Abs(vpHeight - _lastViewportHeight) > 0.5f)
            {
                ClampScrollY();
                UpdateVisibleRows(false);
                NotifyScrollbarLayoutIfChanged();
            }

            if (_hasPendingRestoreScrollY && vpHeight > 1f)
            {
                float restoreY = _pendingRestoreScrollY;
                _hasPendingRestoreScrollY = false;
                RestoreScrollY(restoreY);
            }

            if (_pendingEnsureIndex >= 0 && vpHeight > 1f)
            {
                int idx = _pendingEnsureIndex;
                bool smooth = _pendingEnsureSmooth;
                _pendingEnsureIndex = -1;
                EnsureItemVisible(idx, smooth);
            }
        }

        private void OnDestroy()
        {
            UnsubscribeScroll();
        }

        private void UnsubscribeScroll()
        {
            if (_scrollRect != null)
                _scrollRect.onValueChanged.RemoveListener(OnScrollValueChanged);
        }

        private void OnScrollValueChanged(Vector2 _)
        {
            if (!_initialized || _content == null)
                return;

            if (_revealAnimator != null && _revealAnimator.IsActive &&
                Mathf.Abs(_content.anchoredPosition.y - _lastRevealScrollY) > 1.5f)
            {
                _revealAnimator.FinishImmediately();
            }

            UpdateVisibleRows(false);
        }

        private void UpdateVisibleRows(bool forceRebind)
        {
            if (!_initialized || _content == null || _createRow == null || _bindRow == null)
                return;

            if (_itemCount <= 0)
            {
                if (_revealAnimator != null && _revealAnimator.IsActive)
                    _revealAnimator.FinishImmediately();

                for (int i = 0; i < _pool.Count; i++)
                {
                    VirtualRowSlot slot = _pool[i];
                    if (slot == null)
                        continue;
                    slot.BoundIndex = -1;
                    if (slot.Root != null && slot.Root.activeSelf)
                        slot.Root.SetActive(false);
                }
                return;
            }

            float stride = GetStride();
            float vpHeight = GetViewportHeight();
            _lastViewportHeight = vpHeight;

            int firstVisible = FirstVisibleIndex;
            int visibleCount = vpHeight <= 1f
                ? _fallbackVisibleRows
                : Mathf.CeilToInt(vpHeight / stride) + 1;

            int first = Mathf.Max(0, firstVisible - _bufferRows);
            int last = Mathf.Min(_itemCount - 1, firstVisible + visibleCount - 1 + _bufferRows);
            int neededCount = last - first + 1;

            while (_pool.Count < neededCount)
            {
                VirtualRowSlot created = _createRow(_content, _pool.Count);
                if (created == null)
                    break;
                ConfigureSlotAnchors(created.SlotRt);
                ApplySlotHorizontalMetrics(created.SlotRt);
                created.BoundIndex = -1;
                _pool.Add(created);
            }

            if (_boundFlags.Length < neededCount)
            {
                int newSize = _boundFlags.Length > 0 ? _boundFlags.Length : 32;
                while (newSize < neededCount)
                    newSize *= 2;
                _boundFlags = new bool[newSize];
            }
            Array.Clear(_boundFlags, 0, neededCount);

            _freeSlots.Clear();
            for (int i = 0; i < _pool.Count; i++)
            {
                VirtualRowSlot slot = _pool[i];
                if (slot == null)
                    continue;

                int idx = slot.BoundIndex;
                if (idx >= first && idx <= last)
                {
                    _boundFlags[idx - first] = true;
                    if (slot.Root != null && !slot.Root.activeSelf)
                        slot.Root.SetActive(true);
                    if (forceRebind)
                    {
                        // Reset visual state so retained rows never stay stuck mid-reveal if SetItemCount is called without PlayReveal.
                        if (slot.VisualRt != null && slot.VisualRt)
                            slot.VisualRt.anchoredPosition = Vector2.zero;
                        if (slot.VisualCg != null && slot.VisualCg)
                            slot.VisualCg.alpha = 1f;
                        _bindRow(slot, idx);
                    }
                }
                else
                {
                    _freeSlots.Add(slot);
                }
            }

            int freeCursor = 0;
            for (int idx = first; idx <= last; idx++)
            {
                if (_boundFlags[idx - first])
                    continue;
                if (freeCursor >= _freeSlots.Count)
                    break;

                VirtualRowSlot slot = _freeSlots[freeCursor++];
                bool wasActive = slot.BoundIndex >= 0 && slot.Root != null && slot.Root.activeSelf;
                slot.BoundIndex = idx;
                if (wasActive)
                {
                    // Toggle off/on so Unity's Selectable.OnDisable() clears stale pointer Highlighted/Pressed state.
                    slot.Root.SetActive(false);
                    slot.Root.SetActive(true);
                }
                else if (slot.Root != null && !slot.Root.activeSelf)
                {
                    slot.Root.SetActive(true);
                }
                PositionSlot(slot.SlotRt, idx);

                // Reset visual state so recycled rows never inherit mid-reveal offsets or alpha.
                if (slot.VisualRt != null && slot.VisualRt)
                    slot.VisualRt.anchoredPosition = Vector2.zero;
                if (slot.VisualCg != null && slot.VisualCg)
                    slot.VisualCg.alpha = 1f;

                _bindRow(slot, idx);
            }

            for (int i = freeCursor; i < _freeSlots.Count; i++)
            {
                VirtualRowSlot slot = _freeSlots[i];
                slot.BoundIndex = -1;
                if (slot.Root != null && slot.Root.activeSelf)
                    slot.Root.SetActive(false);
            }

            _freeSlots.Clear();
        }

        private void UpdateContentHeight()
        {
            if (_content == null)
                return;
            Vector2 size = _content.sizeDelta;
            size.x = 0f;
            size.y = ComputeContentHeight();
            _content.sizeDelta = size;
        }

        private float ComputeContentHeight()
        {
            if (_itemCount <= 0)
                return 0f;
            return _padTop + _padBottom + _itemCount * _rowHeight + Mathf.Max(0, _itemCount - 1) * _rowSpacing;
        }

        private float GetStride()
        {
            return Mathf.Max(1f, _rowHeight + _rowSpacing);
        }

        private float GetViewportHeight()
        {
            if (_scrollRect == null)
                return 0f;
            RectTransform vp = _scrollRect.viewport != null
                ? _scrollRect.viewport
                : _scrollRect.GetComponent<RectTransform>();
            if (vp == null)
                return 0f;
            return vp.rect.height;
        }

        private void ClampScrollY()
        {
            if (_content == null)
                return;

            if (_itemCount <= 0)
            {
                SetScrollYImmediate(0f);
                return;
            }

            // Avoid discarding a restored scroll offset before the viewport completes its first layout pass.
            float vpHeight = GetViewportHeight();
            if (vpHeight <= 1f)
                return;

            float maxY = Mathf.Max(0f, ComputeContentHeight() - vpHeight);
            Vector2 pos = _content.anchoredPosition;
            float clampedY = Mathf.Clamp(pos.y, 0f, maxY);
            if (Mathf.Abs(clampedY - pos.y) > 0.01f)
                SetScrollYImmediate(clampedY);
        }

        private float GetEffectiveScrollY()
        {
            SmoothScrollRect smooth = _scrollRect as SmoothScrollRect;
            if (smooth != null)
                return smooth.EffectiveScrollY;
            return _content != null ? _content.anchoredPosition.y : 0f;
        }

        private void ScrollToYInternal(float y, bool smooth)
        {
            if (smooth)
            {
                SmoothScrollRect smoothScroll = _scrollRect as SmoothScrollRect;
                if (smoothScroll != null)
                {
                    smoothScroll.SmoothScrollToY(y);
                    return;
                }
            }

            SetScrollYImmediate(y);
            UpdateVisibleRows(false);
        }

        private void SetScrollYImmediate(float y)
        {
            SmoothScrollRect smooth = _scrollRect as SmoothScrollRect;
            if (smooth != null)
            {
                smooth.ScrollToY(y);
                return;
            }

            if (_scrollRect != null)
                _scrollRect.StopMovement();
            if (_content != null)
            {
                Vector2 pos = _content.anchoredPosition;
                pos.y = y;
                _content.anchoredPosition = pos;
            }
        }

        private void NotifyScrollbarLayoutIfChanged()
        {
            if (_scrollRect == null || _scrollRect.verticalScrollbar == null)
                return;

            float vpHeight = GetViewportHeight();
            bool needBar = vpHeight > 1f && (ComputeContentHeight() - vpHeight) > 0.5f;
            if (needBar != _lastScrollbarVisible)
            {
                _lastScrollbarVisible = needBar;
                RectTransform scrollRt = _scrollRect.transform as RectTransform;
                if (scrollRt != null)
                    LayoutRebuilder.MarkLayoutForRebuild(scrollRt);
            }
        }

        private static void ConfigureSlotAnchors(RectTransform slotRt)
        {
            if (slotRt == null)
                return;
            slotRt.anchorMin = new Vector2(0f, 1f);
            slotRt.anchorMax = new Vector2(1f, 1f);
            slotRt.pivot = new Vector2(0.5f, 1f);
        }

        private void ApplySlotHorizontalMetrics(RectTransform slotRt)
        {
            if (slotRt == null)
                return;
            Vector2 size = slotRt.sizeDelta;
            size.x = -(_padLeft + _padRight);
            slotRt.sizeDelta = size;

            Vector2 pos = slotRt.anchoredPosition;
            pos.x = (_padLeft - _padRight) * 0.5f;
            slotRt.anchoredPosition = pos;
        }

        private void PositionSlot(RectTransform slotRt, int index)
        {
            if (slotRt == null)
                return;
            Vector2 size = slotRt.sizeDelta;
            size.y = _rowHeight;
            slotRt.sizeDelta = size;

            Vector2 pos = slotRt.anchoredPosition;
            pos.y = -(_padTop + index * (_rowHeight + _rowSpacing));
            slotRt.anchoredPosition = pos;
        }

        private static int CompareSlotByBoundIndex(VirtualRowSlot a, VirtualRowSlot b)
        {
            return a.BoundIndex.CompareTo(b.BoundIndex);
        }
    }
}
