using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HSRTimer;
using HumanAPI;
using I2.Loc;
using Multiplayer;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TwilightReplay
{
    /// <summary>
    /// Marks a level boundary along the global playback frame axis (R6.3).
    /// </summary>
    public sealed class LevelBoundaryMarker
    {
        public int SegmentIndex;
        public int GlobalFrame;
        public string LevelDisplayName;
        public long CumulativeMs;
    }

    /// <summary>
    /// Full-scene replay playback theater engine, managing level launching,
    /// multi-level chaining, simulation isolation, frame stepping/seeking,
    /// camera takeover, and clean state restoration (R6.1–R6.6).
    /// </summary>
    public sealed class ReplayPlaybackManager : MonoBehaviour
    {
        public const string SuppressionSourceId = "TwilightReplay.Playback";

        public const float BaseSeekStepSeconds = 5f;
        public const float MinPlaybackSpeed = 0.1f;
        public const float MaxPlaybackSpeed = 4f;
        public const float DefaultPlaybackSpeed = 1f;
        public const float FineSpeedStep = 0.1f;
        public static readonly float[] SpeedPresets = { 0.25f, 0.5f, 1f, 2f, 4f };

        public static ReplayPlaybackManager Instance { get; private set; }

        /// <summary>
        /// Fast static flag read by Harmony patches across the engine.
        /// </summary>
        public static bool IsPlaying { get; private set; }

        private sealed class PlaybackSegmentSlot
        {
            public int OriginalSegmentIndex;
            public SegmentManifest Manifest;
            public int FrameCount;
            public int PlayableFrameCount;
            public int GlobalStartFrame;
            public long StartCumulativeMs;
            public long EndCumulativeMs;
            public long StartCumulativeTicks;
            public double StartCumulativePauseSec;
            public double SegmentDurationSec;
            public double StartCumulativeSec;
            public double EndCumulativeSec;
            public string[] AccumulatedInvalidReasons;
        }

        private enum TransitionPreloadState
        {
            None = 0,
            Loading = 1,
            ReadyToActivate = 2,
            Activating = 3
        }

        private sealed class PayloadReadJob
        {
            public string FilePath;
            public SegmentManifest Segment;
            public volatile bool Done;
            public SegmentPayload Result;
            public string Error;
            public double ReadMs;
        }

        private sealed class PlaybackReturnContext
        {
            public MenuTransition TargetMenu;
            public ReplaysMenu.PlaybackReturnState ReplaysMenuState;
            public bool HasLevelSelectState;
            public LevelSelectMenuMode LevelSelectDisplayMode;
            public bool LevelSelectHasBoundLevel;
            public string LevelSelectFolder;
            public string LevelSelectLevelKey;
            public ulong LevelSelectWorkshopId;
            public WorkshopItemSource LevelSelectLevelType;
            public float LevelSelectOverlayScrollY;
        }

        private static readonly string[] EmptyStrings = new string[0];

        private readonly List<PlaybackSegmentSlot> _playbackSegments = new List<PlaybackSegmentSlot>();
        private readonly List<LevelBoundaryMarker> _levelMarkers = new List<LevelBoundaryMarker>();
        private readonly ReplayCameraController _cameraController = new ReplayCameraController();
        private readonly HudDisplaySnapshot _hudSnapshot = new HudDisplaySnapshot();

        private ReplayFileEntry _activeEntry;
        private ReplayManifest _activeManifest;
        private bool _isMultiLevel;
        private int _playbackPosIndex;

        private SegmentPayload _activePayload;
        private NetFrames _playerFrames;
        private readonly Dictionary<uint, NetFrames> _sceneFrames = new Dictionary<uint, NetFrames>();

        private const int PerfWindowFrames = 300;

        private double _localFrameCursor;
        private int _localFrameInt;
        private float _localFrameFrac;
        private int _lastPlayedFrameInt = -1;
        private float _playbackSpeed = 1f;
        private bool _isPaused;
        private bool _hudVisible = true;
        private bool _exitConfirmOpen;
        private bool _loadingSegment;
        private string _lastLoadError;
        private int _pendingStartLocalFrame;
        private bool _playerScopeMatchedThisTick;
        private bool _forceApplyStateNextTick;
        private float _fixedDeltaTime = 1f / 60f;
        private bool _suppressionRegistered;
        private string[] _displayEnabledTags = EmptyStrings;
        private bool _reachedPlaybackEnd;

        // Inter-level vanilla CompleteLevel/DisableOnExit transition and background preload state (R6.1).
        private bool _inLevelTransition;
        private bool _transitionFramesCompleted;
        private bool _waitingAtTransitionTail;
        private bool _skipNextDeltaAdvance;
        private TransitionPreloadState _preloadState;
        private Coroutine _preloadCoroutine;
        private AsyncOperation _activePreloadOp;
        private SwitchAssetBundle.LoadingCurrentScene _activeSwitchLoader;
        private bool _preloadAbortToExit;
        private bool _pendingAbortReturnToMenu;
        private bool _drainingPreloadForExit;
        private bool _preloadWorkshopFallback;
        private bool _showedSubtitleLoading;

        // Captured origin UI screen to restore when exiting playback (R6.6).
        private PlaybackReturnContext _returnContext;
        private bool _customPauseLeaveActive;
        private bool _customPauseLeaveHandled;
        private PlaybackReturnContext _pendingCustomExitReturn;

        // Playback performance diagnostics (only populated when ReplayLog.IsDebugEnabled).
        private long _perfSceneLoadStartTs;
        private long _perfWindowStartTs;
        private int _perfWindowFrames;
        private long _perfPreLateTicksSum;
        private long _perfPreLateTicksMax;
        private long _perfPlayScopeFrameTicks;
        private int _perfPlayScopeFrameCount;
        private long _perfPlayScopeTicksSum;
        private long _perfPlayScopeTicksMax;
        private int _perfPlayScopeCountSum;
        private int _perfPlayScopeCountMax;
        private long _perfLateTicksSum;
        private long _perfLateTicksMax;
        private int _perfPlayerMissFrames;
        private int _perfGc0Start;
        private int _perfGc1Start;
        private int _perfGc2Start;

        public ReplayFileEntry ActiveEntry
        {
            get { return _activeEntry; }
        }

        public ReplayManifest ActiveManifest
        {
            get { return _activeManifest; }
        }

        public bool IsMultiLevelPlayback
        {
            get { return _isMultiLevel; }
        }

        public int CurrentSegmentIndex
        {
            get
            {
                if (_playbackPosIndex >= 0 && _playbackPosIndex < _playbackSegments.Count)
                    return _playbackSegments[_playbackPosIndex].OriginalSegmentIndex;
                return -1;
            }
        }

        public int CurrentSegmentLocalFrame
        {
            get { return _localFrameInt; }
        }

        public double GlobalFrameCursor
        {
            get
            {
                if (_playbackPosIndex >= 0 && _playbackPosIndex < _playbackSegments.Count)
                    return _playbackSegments[_playbackPosIndex].GlobalStartFrame + _localFrameCursor;
                return 0d;
            }
        }

        public int GlobalFrameInt
        {
            get
            {
                if (_playbackPosIndex >= 0 && _playbackPosIndex < _playbackSegments.Count)
                    return _playbackSegments[_playbackPosIndex].GlobalStartFrame + _localFrameInt;
                return 0;
            }
        }

        public int TotalGlobalFrames { get; private set; }

        public float PlaybackSpeed
        {
            get { return _playbackSpeed; }
        }

        /// <summary>
        /// Rewind / fast-forward jump duration in replay seconds, scaled proportionally
        /// with <see cref="PlaybackSpeed"/> (5s at 1x).
        /// </summary>
        public float SeekStepSeconds
        {
            get { return BaseSeekStepSeconds * _playbackSpeed; }
        }

        public bool IsPaused
        {
            get { return _isPaused; }
            set { _isPaused = value; }
        }

        public ReplayCameraMode CameraMode
        {
            get { return _cameraController.Mode; }
        }

        public float FreecamSpeed
        {
            get { return _cameraController.FreecamSpeed; }
        }

        public bool HudVisible
        {
            get { return _hudVisible; }
            set { _hudVisible = value; }
        }

        public bool ExitConfirmOpen
        {
            get { return _exitConfirmOpen; }
        }

        public bool IsLoadingSegment
        {
            get { return _loadingSegment; }
        }

        /// <summary>
        /// True while displaying inter-level transition frames inside the completed level scene
        /// (after vanilla <c>Level.CompleteLevel()</c> / <c>DisableOnExit</c>).
        /// </summary>
        public bool IsInLevelTransition
        {
            get { return _inLevelTransition; }
        }

        /// <summary>
        /// True while a background next-level preload or activation is in flight during transition.
        /// </summary>
        public bool IsTransitionLoading
        {
            get { return _preloadState != TransitionPreloadState.None; }
        }

        /// <summary>
        /// True when playback reached the tail end of the recorded transition frames and is
        /// paused waiting for the next level to finish loading.
        /// </summary>
        public bool IsWaitingAtTransitionTail
        {
            get { return _inLevelTransition && _waitingAtTransitionTail; }
        }

        /// <summary>
        /// True when timeline scrubbing and single-frame stepping must be locked because
        /// a scene load or background transition preload is in flight.
        /// </summary>
        public bool IsSeekLocked
        {
            get { return _loadingSegment || _preloadState != TransitionPreloadState.None; }
        }

        /// <summary>
        /// Set by <c>PlaybackHud</c> while the user is actively dragging the timeline scrubber
        /// so unpaused drags through transition frames do not launch an uncancellable preload mid-drag.
        /// </summary>
        public bool IsTimelineScrubbing { get; set; }

        public string LastLoadError
        {
            get { return _lastLoadError; }
        }

        /// <summary>
        /// Set by <c>PlaybackHud</c> each frame so orbit/freecam drags and wheel
        /// zooms do not fight with HUD interactions.
        /// </summary>
        public bool PointerOverHud { get; set; }

        /// <summary>
        /// True when <c>MenuSystem.BindCursor</c> should release and show the OS cursor.
        /// </summary>
        public bool ShouldUnlockCursor
        {
            get
            {
                return IsPlaying && !_cameraController.IsCapturingMouseLook &&
                       (_hudVisible || _exitConfirmOpen || _loadingSegment);
            }
        }

        public PlayerInputSnapshot CurrentInputSnapshot { get; private set; }

        public float FixedDeltaTime
        {
            get { return _fixedDeltaTime; }
        }

        public long CurrentElapsedMs
        {
            get
            {
                double gameTimeSec, segmentSec;
                double? lastSegmentSec, totalAtLastSegmentSec;
                GameState displayState;
                PlaybackSegmentSlot activeSlot;
                if (!ComputeCurrentTiming(out gameTimeSec, out segmentSec, out lastSegmentSec, out totalAtLastSegmentSec, out displayState, out activeSlot))
                    return 0L;
                return (long)Math.Round(gameTimeSec * 1000.0);
            }
        }

        public long CurrentSegmentElapsedMs
        {
            get
            {
                double gameTimeSec, segmentSec;
                double? lastSegmentSec, totalAtLastSegmentSec;
                GameState displayState;
                PlaybackSegmentSlot activeSlot;
                if (!ComputeCurrentTiming(out gameTimeSec, out segmentSec, out lastSegmentSec, out totalAtLastSegmentSec, out displayState, out activeSlot))
                    return 0L;
                return (long)Math.Round(segmentSec * 1000.0);
            }
        }

        public long TotalDurationMs { get; private set; }

        public IList<LevelBoundaryMarker> LevelMarkerGlobalFrames
        {
            get { return _levelMarkers; }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            RegisterSuppression();
        }

        private void OnEnable()
        {
            RegisterSuppression();
        }

        private void OnDestroy()
        {
            Stop(false);
            UnregisterSuppression();
            if (Instance == this)
                Instance = null;
        }

        private void RegisterSuppression()
        {
            if (_suppressionRegistered)
                return;
            _suppressionRegistered = true;
            TimerCore.RegisterSuppression(SuppressionSourceId, () => IsPlaying || _drainingPreloadForExit);
            HudDisplayOverride.Register(SuppressionSourceId, GetHudDisplaySnapshot);
        }

        private void UnregisterSuppression()
        {
            if (!_suppressionRegistered)
                return;
            _suppressionRegistered = false;
            TimerCore.UnregisterSuppression(SuppressionSourceId);
            HudDisplayOverride.Unregister(SuppressionSourceId);
        }

        /// <summary>
        /// Starts full multi-level playback across all segments in <paramref name="entry"/>.
        /// </summary>
        public bool StartMultiLevel(ReplayFileEntry entry, out string error)
        {
            error = null;
            if (_drainingPreloadForExit || _preloadState != TransitionPreloadState.None)
            {
                error = "A level transition load is still finishing; try again in a moment.";
                return false;
            }
            if (entry == null || entry.Manifest == null || entry.Manifest.segments == null || entry.Manifest.segments.Count == 0)
            {
                error = "Replay entry has no segments.";
                return false;
            }

            bool wasPlaying = IsPlaying;
            PlaybackReturnContext preservedReturn = wasPlaying ? _returnContext : null;
            if (wasPlaying)
                Stop(false);
            _returnContext = wasPlaying ? preservedReturn : CaptureReturnContext();

            _playbackSegments.Clear();
            _levelMarkers.Clear();

            ReplayManifest manifest = entry.Manifest;
            _fixedDeltaTime = manifest.fixedDeltaTime > 0f ? manifest.fixedDeltaTime : (1f / 60f);

            int count = manifest.segments.Count;
            bool useManifestCumulative = manifest.segments[0].cumulativeDurationMs > 0L;
            long cumulativeBaseline = 0L;
            if (useManifestCumulative)
            {
                cumulativeBaseline = manifest.segments[0].cumulativeDurationMs - manifest.segments[0].segmentDurationMs;
                long prevCheck = 0L;
                for (int i = 0; i < count; i++)
                {
                    SegmentManifest segCheck = manifest.segments[i];
                    if (segCheck.cumulativeDurationMs <= 0L)
                    {
                        useManifestCumulative = false;
                        break;
                    }
                    long normalizedEnd = segCheck.cumulativeDurationMs - cumulativeBaseline;
                    if (normalizedEnd < prevCheck ||
                        Math.Abs((normalizedEnd - prevCheck) - Math.Max(0L, segCheck.segmentDurationMs)) > 50L)
                    {
                        useManifestCumulative = false;
                        break;
                    }
                    prevCheck = normalizedEnd;
                }
            }

            bool allSegmentsClaimValid = true;
            for (int i = 0; i < count; i++)
            {
                if (!manifest.segments[i].isValid)
                {
                    allSegmentsClaimValid = false;
                    break;
                }
            }

            string[] manifestInvalidReasons = NormalizeDistinctReasons(manifest.invalidReasons);
            var accumulatedReasons = new List<string>();
            var seenReasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int globalCursor = 0;
            long prevEndMs = 0L;
            long cumulativeTicks = 0L;

            for (int i = 0; i < count; i++)
            {
                SegmentManifest seg = manifest.segments[i];
                bool isLast = (i == count - 1);
                int playableFrames = Math.Max(0, seg.playableFrameCount);
                int frameCount = isLast
                    ? playableFrames
                    : (playableFrames + Math.Max(0, seg.transitionFrameCount));
                if (frameCount < 0) frameCount = 0;

                long segDurationMs = Math.Max(0L, seg.segmentDurationMs);
                long slotStartMs = prevEndMs;
                long slotEndMs = useManifestCumulative
                    ? (seg.cumulativeDurationMs - cumulativeBaseline)
                    : (prevEndMs + segDurationMs);

                double tickSec = cumulativeTicks * (double)_fixedDeltaTime;
                double pauseDelta = (slotStartMs / 1000.0) - tickSec;
                double startPauseSec = Math.Abs(pauseDelta) <= 0.002 ? 0d : Math.Max(0d, pauseDelta);

                string[] slotInvalidReasons;
                if (!manifest.isValid && allSegmentsClaimValid)
                {
                    slotInvalidReasons = manifestInvalidReasons;
                }
                else
                {
                    if (!seg.isValid)
                    {
                        int added = AppendDistinctReasons(accumulatedReasons, seenReasons, seg.invalidReasons);
                        if (added == 0 && !HasNonEmptyString(seg.invalidReasons))
                            AppendDistinctReasons(accumulatedReasons, seenReasons, manifestInvalidReasons);
                    }
                    slotInvalidReasons = accumulatedReasons.Count > 0 ? accumulatedReasons.ToArray() : EmptyStrings;
                }

                _playbackSegments.Add(new PlaybackSegmentSlot
                {
                    OriginalSegmentIndex = i,
                    Manifest = seg,
                    FrameCount = frameCount,
                    PlayableFrameCount = playableFrames,
                    GlobalStartFrame = globalCursor,
                    StartCumulativeMs = slotStartMs,
                    EndCumulativeMs = slotEndMs,
                    StartCumulativeTicks = cumulativeTicks,
                    StartCumulativePauseSec = startPauseSec,
                    SegmentDurationSec = segDurationMs / 1000.0,
                    StartCumulativeSec = slotStartMs / 1000.0,
                    EndCumulativeSec = slotEndMs / 1000.0,
                    AccumulatedInvalidReasons = slotInvalidReasons
                });

                globalCursor += frameCount;
                prevEndMs = slotEndMs;
                cumulativeTicks += Math.Max(0L, seg.segmentDurationTicks);

                if (!isLast)
                {
                    _levelMarkers.Add(new LevelBoundaryMarker
                    {
                        SegmentIndex = i + 1,
                        GlobalFrame = globalCursor,
                        LevelDisplayName = ResolveSegmentLabel(manifest.segments[i + 1], i + 1),
                        CumulativeMs = slotEndMs
                    });
                }
            }

            _activeEntry = entry;
            _activeManifest = manifest;
            _isMultiLevel = count >= 2;
            _displayEnabledTags = (manifest.enabledTags != null && manifest.enabledTags.Length > 0)
                ? SegmentManifest.CloneStrings(manifest.enabledTags)
                : EmptyStrings;
            _reachedPlaybackEnd = false;
            TotalGlobalFrames = globalCursor;
            TotalDurationMs = prevEndMs > 0L ? prevEndMs : manifest.totalDurationMs;
            _playbackSpeed = 1f;
            _isPaused = false;
            _hudVisible = true;
            _exitConfirmOpen = false;
            _lastLoadError = null;
            CurrentInputSnapshot = null;
            _cameraController.ResetMode();

            IsPlaying = true;
            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Play[StartML] id={0} segs={1} totalFrames={2} dur={3} fixedDt={4:0.0000}",
                    entry.ShortId, count, TotalGlobalFrames, TwrFormat.FormatDurationMs(TotalDurationMs), _fixedDeltaTime));
            }
            if (!LoadSegmentAtFrame(0, 0, out error))
            {
                Stop(false);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Starts single-level playback for a specific segment (omitting transition frames).
        /// </summary>
        public bool StartSingleLevel(ReplayFileEntry entry, int segmentIndex, out string error)
        {
            error = null;
            if (_drainingPreloadForExit || _preloadState != TransitionPreloadState.None)
            {
                error = "A level transition load is still finishing; try again in a moment.";
                return false;
            }
            if (entry == null || entry.Manifest == null || entry.Manifest.segments == null)
            {
                error = "Replay entry is invalid.";
                return false;
            }
            if (segmentIndex < 0 || segmentIndex >= entry.Manifest.segments.Count)
            {
                error = "Segment index out of range: " + segmentIndex;
                return false;
            }

            bool wasPlaying = IsPlaying;
            PlaybackReturnContext preservedReturn = wasPlaying ? _returnContext : null;
            if (wasPlaying)
                Stop(false);
            _returnContext = wasPlaying ? preservedReturn : CaptureReturnContext();

            _playbackSegments.Clear();
            _levelMarkers.Clear();

            ReplayManifest manifest = entry.Manifest;
            _fixedDeltaTime = manifest.fixedDeltaTime > 0f ? manifest.fixedDeltaTime : (1f / 60f);
            SegmentManifest seg = manifest.segments[segmentIndex];
            int frameCount = Math.Max(0, seg.playableFrameCount);
            long segDurationMs = Math.Max(0L, seg.segmentDurationMs);
            double segDurationSec = segDurationMs / 1000.0;

            string[] slotInvalidReasons;
            if (seg.isValid && (manifest.segments.Count > 1 || manifest.isValid))
            {
                slotInvalidReasons = EmptyStrings;
            }
            else
            {
                string[] segReasons = NormalizeDistinctReasons(seg.invalidReasons);
                if (segReasons.Length > 0)
                    slotInvalidReasons = segReasons;
                else if (!manifest.isValid)
                    slotInvalidReasons = NormalizeDistinctReasons(manifest.invalidReasons);
                else
                    slotInvalidReasons = EmptyStrings;
            }

            _playbackSegments.Add(new PlaybackSegmentSlot
            {
                OriginalSegmentIndex = segmentIndex,
                Manifest = seg,
                FrameCount = frameCount,
                PlayableFrameCount = frameCount,
                GlobalStartFrame = 0,
                StartCumulativeMs = 0L,
                EndCumulativeMs = segDurationMs,
                StartCumulativeTicks = 0L,
                StartCumulativePauseSec = 0d,
                SegmentDurationSec = segDurationSec,
                StartCumulativeSec = 0d,
                EndCumulativeSec = segDurationSec,
                AccumulatedInvalidReasons = slotInvalidReasons
            });

            _activeEntry = entry;
            _activeManifest = manifest;
            _isMultiLevel = false;
            _displayEnabledTags = (manifest.enabledTags != null && manifest.enabledTags.Length > 0)
                ? SegmentManifest.CloneStrings(manifest.enabledTags)
                : EmptyStrings;
            _reachedPlaybackEnd = false;
            TotalGlobalFrames = frameCount;
            TotalDurationMs = segDurationMs;
            _playbackSpeed = 1f;
            _isPaused = false;
            _hudVisible = true;
            _exitConfirmOpen = false;
            _lastLoadError = null;
            CurrentInputSnapshot = null;
            _cameraController.ResetMode();

            IsPlaying = true;
            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Play[StartIL] id={0} seg={1} level={2} frames={3} dur={4} fixedDt={5:0.0000}",
                    entry.ShortId, segmentIndex, seg.levelKey ?? "?", frameCount, TwrFormat.FormatDurationMs(TotalDurationMs), _fixedDeltaTime));
            }
            if (!LoadSegmentAtFrame(0, 0, out error))
            {
                Stop(false);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Cleanly stops playback, restores all mutated engine state, and optionally
        /// returns to the menu screen from which playback was entered (falling back to
        /// <see cref="MainMenu"/>) while resetting the local player character state.
        /// </summary>
        public void Stop(bool returnToMenu = true)
        {
            bool wasPlaying = IsPlaying;
            bool hadInFlightPreload = _preloadState != TransitionPreloadState.None;
            if (wasPlaying)
            {
                FlushPlaybackPerfWindow("stop");
                if (ReplayLog.IsDebugEnabled)
                    ReplayLog.Debug("Play[Stop] returnToMenu=" + returnToMenu + " preloadState=" + _preloadState);
            }

            ReleaseSegmentFrames();
            _activePayload = null;
            _playbackSegments.Clear();
            _levelMarkers.Clear();
            _activeEntry = null;
            _activeManifest = null;
            _isMultiLevel = false;
            _playbackPosIndex = -1;
            _localFrameCursor = 0d;
            _localFrameInt = 0;
            _localFrameFrac = 0f;
            _lastPlayedFrameInt = -1;
            TotalGlobalFrames = 0;
            TotalDurationMs = 0L;
            CurrentInputSnapshot = null;
            PointerOverHud = false;
            IsTimelineScrubbing = false;
            _loadingSegment = false;
            _inLevelTransition = false;
            _transitionFramesCompleted = false;
            _waitingAtTransitionTail = false;
            _skipNextDeltaAdvance = false;
            _preloadWorkshopFallback = false;
            _lastLoadError = null;
            _exitConfirmOpen = false;
            _isPaused = false;
            _displayEnabledTags = EmptyStrings;
            _reachedPlaybackEnd = false;
            IsPlaying = false;

            ClearSubtitleLoadingProgress();

            // Unity 2017 cannot cancel an in-flight LoadSceneAsync with allowSceneActivation=false:
            // calling LoadScene("Empty") inside PauseLeave before releasing it would deadlock the
            // scene load queue. Drain the pending activation cleanly and complete menu exit once done.
            // Keep _returnContext intact until CompletePreloadAbortDrain() consumes it.
            if (hadInFlightPreload && returnToMenu && gameObject.activeInHierarchy && _preloadCoroutine != null)
            {
                _cameraController.Detach();
                if (ReplayRecorder.instance != null)
                    ReplayRecorder.instance.state = ReplayRecorder.ReplayState.None;
                MenuSystem.keyboardState = KeyboardState.None;
                Time.timeScale = 1f;

                _preloadAbortToExit = true;
                _pendingAbortReturnToMenu = true;
                _drainingPreloadForExit = true;
                Application.backgroundLoadingPriority = ThreadPriority.High;
                if (_activePreloadOp != null)
                    _activePreloadOp.allowSceneActivation = true;
                return;
            }

            PlaybackReturnContext returnContext = _returnContext;
            _returnContext = null;

            if (hadInFlightPreload)
            {
                _preloadAbortToExit = true;
                _pendingAbortReturnToMenu = false;
                _drainingPreloadForExit = false;
                if (_activePreloadOp != null)
                    _activePreloadOp.allowSceneActivation = true;
                if (_preloadCoroutine != null)
                {
                    StopCoroutine(_preloadCoroutine);
                    _preloadCoroutine = null;
                }
                if (_activeSwitchLoader != null)
                {
                    try { _activeSwitchLoader.Shutdown(); }
                    catch (Exception) { }
                    _activeSwitchLoader = null;
                }
                _activePreloadOp = null;
                _preloadState = TransitionPreloadState.None;
                Application.backgroundLoadingPriority = ThreadPriority.Low;
            }

            try
            {
                _cameraController.Detach();

                if (ReplayRecorder.instance != null)
                    ReplayRecorder.instance.state = ReplayRecorder.ReplayState.None;

                MenuSystem.keyboardState = KeyboardState.None;
                Time.timeScale = 1f;

                if (wasPlaying && returnToMenu)
                {
                    ExitToReturnMenu(returnContext);
                }
                else
                {
                    RestoreLiveLocalPlayerWithoutReset();
                }
            }
            finally
            {
                Physics.autoSimulation = true;
            }
        }

        private static void RestoreLiveLocalPlayerWithoutReset()
        {
            Human human = Human.Localplayer;
            if (human != null)
            {
                human.disableInput = false;
                RagdollPoseUtil.ApplyUnderwaterState(human, 0);
            }

            // Immediately restore isMaster=true on persistent NetPlayer scopes.
            SyncScopeMasterStates();
        }

        /// <summary>
        /// Invoked by our <c>App.PauseLeave</c> prefix (at <c>Priority.Last</c>) during
        /// replay exit so other mods' <c>PauseLeave</c> hooks still run while vanilla's
        /// hardcoded <c>MainMenu</c> / <c>ShowSubscribed</c> / <c>RatingMenu</c> redirects
        /// are replaced with returning to the screen that launched playback.
        /// </summary>
        internal bool TryHandleCustomPauseLeave()
        {
            if (!_customPauseLeaveActive)
                return false;

            _customPauseLeaveHandled = true;
            PlaybackReturnContext ctx = _pendingCustomExitReturn;
            _pendingCustomExitReturn = null;
            CompleteReplayExitToMenu(ctx, true);
            return true;
        }

        private void ExitToReturnMenu(PlaybackReturnContext returnContext)
        {
            bool handled = false;
            if (App.instance != null && App.state != AppSate.Menu)
            {
                if (App.state == AppSate.LoadLevel)
                    App.state = AppSate.PlayLevel;

                _pendingCustomExitReturn = returnContext;
                _customPauseLeaveActive = true;
                _customPauseLeaveHandled = false;
                try
                {
                    App.instance.PauseLeave(false);
                    handled = _customPauseLeaveHandled;
                }
                finally
                {
                    _customPauseLeaveActive = false;
                    _pendingCustomExitReturn = null;
                    _customPauseLeaveHandled = false;
                }
            }

            if (!handled)
            {
                CompleteReplayExitToMenu(returnContext, App.state != AppSate.Menu);
            }
        }

        private static void CompleteReplayExitToMenu(PlaybackReturnContext returnContext, bool unloadAndEnterMenu)
        {
            bool hadWorkshopLevel = Game.instance != null && Game.instance.workshopLevel != null;

            if (unloadAndEnterMenu)
            {
                object stateLock = App.stateLock;
                lock (stateLock)
                {
                    if (Game.instance != null)
                    {
                        Game.instance.singleRun = false;
                        try
                        {
                            if (SteamManager.Initialized)
                                SteamUGC.StopPlaytimeTrackingForAllItems();
                        }
                        catch (Exception) { }
                        Game.instance.UnloadLevel();
                    }

                    if (App.state != AppSate.Menu)
                    {
                        bool asyncEmpty = App.state == AppSate.Customize ||
                                          App.state == AppSate.PlayLevel ||
                                          App.state == AppSate.ClientLobby ||
                                          App.state == AppSate.ServerLobby;
                        if (Game.instance != null)
                            Game.instance.HasSceneLoaded = false;
                        if (asyncEmpty)
                            SceneManager.LoadSceneAsync("Empty");
                        else if (App.state != AppSate.Startup)
                            SceneManager.LoadScene("Empty");

                        if (Game.instance != null)
                            Game.instance.state = GameState.Inactive;
                        App.state = AppSate.Menu;
                    }

                    PlayerManager.SetSingle();
                    if (hadWorkshopLevel && MenuCameraEffects.instance != null)
                        MenuCameraEffects.instance.RemoveOverride();
                }
            }

            // Recreate the persistent local player (matching vanilla CustomizationController
            // StopLocalGame/StartLocalGame teardown) BEFORE showing the return menu and BEFORE
            // re-enabling physics so the ragdoll never receives a snap impulse or keeps abnormal
            // posture (and MainMenu.OnGotFocus cannot flip Physics.autoSimulation early).
            if (!ResetLocalPlayerState())
            {
                RestoreLiveLocalPlayerWithoutReset();
            }

            ShowReturnMenu(returnContext);
        }

        private static PlaybackReturnContext CaptureReturnContext()
        {
            if (App.state != AppSate.Menu)
                return null;

            MenuSystem ms = MenuSystem.instance;
            if (ms == null || ms.state != MenuSystemState.MainMenu)
                return null;

            MenuTransition active = ms.activeMenu;
            if (!IsRestorableMenu(active))
                return null;

            var ctx = new PlaybackReturnContext { TargetMenu = active };

            ReplaysMenu replaysMenu = active as ReplaysMenu;
            if (replaysMenu != null)
            {
                ctx.ReplaysMenuState = replaysMenu.CapturePlaybackReturnState();
            }

            LevelSelectMenu2 lsm2 = active as LevelSelectMenu2;
            if (lsm2 != null)
            {
                LevelSelectMenuMode mode;
                bool hasBound;
                string folder;
                string levelKey;
                ulong workshopId;
                WorkshopItemSource levelType;
                float scrollY;
                if (LevelSelectMenuHook.TryCaptureLevelSelectState(
                    lsm2, out mode, out hasBound, out folder, out levelKey, out workshopId, out levelType, out scrollY))
                {
                    ctx.HasLevelSelectState = true;
                    ctx.LevelSelectDisplayMode = mode;
                    ctx.LevelSelectHasBoundLevel = hasBound;
                    ctx.LevelSelectFolder = folder;
                    ctx.LevelSelectLevelKey = levelKey;
                    ctx.LevelSelectWorkshopId = workshopId;
                    ctx.LevelSelectLevelType = levelType;
                    ctx.LevelSelectOverlayScrollY = scrollY;
                }
            }

            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug("Play[CaptureOrigin] menu=" + active.GetType().Name +
                                (ctx.HasLevelSelectState
                                    ? " lsmMode=" + ctx.LevelSelectDisplayMode + " level=" + (ctx.LevelSelectLevelKey ?? ctx.LevelSelectFolder ?? "<none>")
                                    : ""));
            }

            return ctx;
        }

        private static bool IsRestorableMenu(MenuTransition menu)
        {
            if (menu == null || !menu)
                return false;

            if (menu is ReplaysMenu || menu is MainMenu || menu is PlayMenu ||
                menu is SelectPlayersMenu || menu is SelectPlayersCoopMenu ||
                menu is ExtrasMenu || menu is TutorialLogMenu || menu is VideoLogMenu ||
                menu is DLCMenu || menu is MultiplayerMenu || menu is MultiplayerSelectLobbyMenu)
                return true;

            LevelSelectMenu2 lsm2 = menu as LevelSelectMenu2;
            if (lsm2 != null)
                return !LevelSelectMenuHook.IsMenuMultiplayer(lsm2);

            if (menu is OptionsMenu || menu is AudioMenu || menu is VideoMenu ||
                menu is AdvancedVideoMenu || menu is ControlsMenu || menu is KeyboardMouseMenu ||
                menu is ConfigureKeysMenu || menu is ControllerMenu || menu is LanguageMenu ||
                menu is ParentalMenu)
                return !OptionsMenu.returnToPause;

            if (menu is PauseMenu || menu is CreditsMenu || menu is ConfirmExitMenu ||
                menu is MultiplayerPauseMenu || menu is MultiplayerLobbyMenu ||
                menu is MultiplayerLobbySettingsMenu || menu is MultiplayerLobbySwitchLobbyTypeMenu ||
                menu is MultiplayerWaitConnectMenu || menu is MultiplayerErrorMenu ||
                menu is RatingMenu || menu is ConfirmMenu || menu is ConfirmQuitMenu ||
                menu is ConfirmResetMenu || menu is ConfirmDiscardVideoMenu ||
                menu is CustomizeNoDeviceMenu)
                return false;

            string typeName = menu.GetType().Name;
            if (typeName.StartsWith("Customization", StringComparison.Ordinal))
                return false;

            // Allow other main-menu custom pages (e.g. TwilightCore's CollectionsMenu).
            return true;
        }

        private static MenuTransition ResolveReturnMenu(MenuSystem ms, PlaybackReturnContext ctx)
        {
            if (ms == null || ctx == null || ctx.TargetMenu == null || !ctx.TargetMenu)
                return null;

            if (!ctx.TargetMenu.transform.IsChildOf(ms.transform))
                return null;

            LevelSelectMenu2 lsm2 = ctx.TargetMenu as LevelSelectMenu2;
            if (lsm2 != null)
            {
                if (NetGame.isNetStarted)
                    return null;
                if (ctx.HasLevelSelectState &&
                    (ctx.LevelSelectDisplayMode == LevelSelectMenuMode.BuiltInLobbies ||
                     ctx.LevelSelectDisplayMode == LevelSelectMenuMode.WorkshopLobbies))
                    return null;
                return lsm2;
            }

            if (!IsRestorableMenu(ctx.TargetMenu))
                return null;

            return ctx.TargetMenu;
        }

        private static void ShowReturnMenu(PlaybackReturnContext ctx)
        {
            MenuSystem ms = MenuSystem.instance;
            if (ms == null)
                return;

            MenuTransition target = ResolveReturnMenu(ms, ctx);
            if (target == null)
            {
                if (ReplayLog.IsDebugEnabled)
                    ReplayLog.Debug("Play[ReturnMenu] target=MainMenu (fallback)");
                ms.ShowMainMenu<MainMenu>(false);
                return;
            }

            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug("Play[ReturnMenu] target=" + target.GetType().Name +
                                (ctx != null && ctx.HasLevelSelectState
                                    ? " lsmMode=" + ctx.LevelSelectDisplayMode + " level=" + (ctx.LevelSelectLevelKey ?? ctx.LevelSelectFolder ?? "<none>")
                                    : ""));
            }

            ReplaysMenu replaysMenu = target as ReplaysMenu;
            LevelSelectMenu2 levelSelectMenu = target as LevelSelectMenu2;

            if (replaysMenu != null && ctx != null && ctx.ReplaysMenuState != null)
            {
                replaysMenu.ArmPlaybackReturnState(ctx.ReplaysMenuState);
            }

            if (levelSelectMenu != null && ctx != null && ctx.HasLevelSelectState)
            {
                levelSelectMenu.SetMultiplayerMode(false);
                LevelSelectMenu2.displayMode = ctx.LevelSelectDisplayMode;

                // Guard against stale NetGame.currentLevelType hijacking displayMode in LevelSelectMenu2.OnGotFocus().
                if (NetGame.instance != null &&
                    NetGame.isLocal &&
                    !NetGame.isNetStarted &&
                    ctx.LevelSelectDisplayMode != LevelSelectMenuMode.SubscribedWorkshop &&
                    NetGame.instance.currentLevelType == WorkshopItemSource.Subscription)
                {
                    NetGame.instance.currentLevelType = WorkshopItemSource.BuiltIn;
                }

                if (ctx.LevelSelectHasBoundLevel && !string.IsNullOrEmpty(ctx.LevelSelectLevelKey))
                {
                    LevelSelectMenuHook.ArmOverlayReturnScroll(levelSelectMenu, ctx.LevelSelectLevelKey, ctx.LevelSelectOverlayScrollY);
                }
            }

            if (ms.activeMenu != null && ms.activeMenu != target)
            {
                ms.FadeOutForward(ms.activeMenu, 0.3f);
            }

            ms.FadeInForward(target, 0.3f);

            if (levelSelectMenu != null && ctx != null && ctx.HasLevelSelectState && ctx.LevelSelectHasBoundLevel)
            {
                LevelSelectMenuHook.RestoreLevelSelection(
                    levelSelectMenu,
                    ctx.LevelSelectFolder,
                    ctx.LevelSelectLevelKey,
                    ctx.LevelSelectWorkshopId,
                    ctx.LevelSelectLevelType);
            }

            ms.EnterMenuInputMode();
            if (SubtitleManager.instance != null)
                SubtitleManager.instance.Hide();
            ms.OnShowingMainMenu();
        }

        /// <summary>
        /// Resets the persistent local player character by cycling
        /// <c>NetGame.StopLocalGame()</c> and <c>NetGame.StartLocalGame()</c>,
        /// matching the base game's skin customization exit path.
        /// </summary>
        private static bool ResetLocalPlayerState()
        {
            if (NetGame.instance == null || !NetGame.isLocal || NetGame.isServer || NetGame.isClient)
                return false;

            var oldPlayers = new List<NetPlayer>();
            if (NetGame.instance.players != null)
            {
                for (int i = 0; i < NetGame.instance.players.Count; i++)
                {
                    NetPlayer p = NetGame.instance.players[i];
                    if (p != null)
                        oldPlayers.Add(p);
                }
            }

            try
            {
                NetGame.instance.StopLocalGame();

                // DespawnPlayer() defers Destroy() until end of frame. Deactivate the old
                // NetPlayer GameObjects immediately and clear isLocalPlayer so OnDisable()
                // removes them from Human.all/NetScope.all and invalidates Human.localPlayer
                // before StartLocalGame() spawns the fresh player.
                for (int i = 0; i < oldPlayers.Count; i++)
                {
                    NetPlayer p = oldPlayers[i];
                    if (p == null)
                        continue;
                    p.isLocalPlayer = false;
                    if (p.gameObject != null)
                        p.gameObject.SetActive(false);
                }

                NetGame.instance.StartLocalGame();

                if (ReplayLog.IsDebugEnabled)
                    ReplayLog.Debug("Play[ResetPlayer] recreated local player via StopLocalGame/StartLocalGame");
                return true;
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to reset local player state on exit: " + ex);
                if (!NetGame.isLocal && !NetGame.isServer && !NetGame.isClient)
                {
                    try { NetGame.instance.StartLocalGame(); }
                    catch (Exception) { }
                }
                return false;
            }
        }

        public void TogglePause()
        {
            if (!IsPlaying)
                return;
            _isPaused = !_isPaused;
        }

        public void SetSpeed(float speed)
        {
            if (speed <= 0f || float.IsNaN(speed) || float.IsInfinity(speed))
                return;
            float clamped = Mathf.Clamp(speed, MinPlaybackSpeed, MaxPlaybackSpeed);
            _playbackSpeed = (float)Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Adjusts playback speed by a relative delta (e.g. +/-0.1x),
        /// clamped to [<see cref="MinPlaybackSpeed"/>, <see cref="MaxPlaybackSpeed"/>].
        /// </summary>
        public void AdjustSpeed(float delta)
        {
            if (!IsPlaying || float.IsNaN(delta) || float.IsInfinity(delta))
                return;

            double next = Math.Round((double)_playbackSpeed + delta, 2, MidpointRounding.AwayFromZero);
            if (next < MinPlaybackSpeed)
                next = MinPlaybackSpeed;
            else if (next > MaxPlaybackSpeed)
                next = MaxPlaybackSpeed;
            _playbackSpeed = (float)next;
        }

        /// <summary>
        /// Resets playback speed back to 1x.
        /// </summary>
        public void ResetSpeed()
        {
            if (!IsPlaying)
                return;
            _playbackSpeed = DefaultPlaybackSpeed;
        }

        public void CycleSpeed(int direction)
        {
            if (!IsPlaying || direction == 0)
                return;

            const float eps = 0.001f;
            if (direction > 0)
            {
                for (int i = 0; i < SpeedPresets.Length; i++)
                {
                    if (SpeedPresets[i] > _playbackSpeed + eps)
                    {
                        _playbackSpeed = SpeedPresets[i];
                        return;
                    }
                }
                _playbackSpeed = SpeedPresets[SpeedPresets.Length - 1];
            }
            else
            {
                for (int i = SpeedPresets.Length - 1; i >= 0; i--)
                {
                    if (SpeedPresets[i] < _playbackSpeed - eps)
                    {
                        _playbackSpeed = SpeedPresets[i];
                        return;
                    }
                }
            }
        }

        public void SetCameraMode(ReplayCameraMode mode)
        {
            _cameraController.SetMode(mode, Human.Localplayer);
        }

        public void CycleCameraMode()
        {
            int next = ((int)_cameraController.Mode + 1) % 3;
            SetCameraMode((ReplayCameraMode)next);
        }

        public void ToggleExitConfirm()
        {
            if (!IsPlaying)
                return;
            _exitConfirmOpen = !_exitConfirmOpen;
        }

        public void OpenExitConfirm()
        {
            if (!IsPlaying)
                return;
            _exitConfirmOpen = true;
        }

        public void CloseExitConfirm()
        {
            _exitConfirmOpen = false;
        }

        /// <summary>
        /// Steps playback forward or backward by <paramref name="delta"/> frames and pauses.
        /// </summary>
        public void StepFrames(int delta)
        {
            if (!IsPlaying || IsSeekLocked)
                return;
            _isPaused = true;
            SeekGlobalFrame(GlobalFrameInt + delta);
        }

        /// <summary>
        /// Rewinds (<paramref name="direction"/> &lt; 0) or fast-forwards
        /// (<paramref name="direction"/> &gt; 0) by <see cref="SeekStepSeconds"/>
        /// while preserving the current play/pause state.
        /// </summary>
        public void SeekStep(int direction)
        {
            if (direction == 0)
                return;
            SeekRelativeSeconds((direction < 0 ? -1d : 1d) * BaseSeekStepSeconds * _playbackSpeed);
        }

        /// <summary>
        /// Seeks relative to the current playback position by <paramref name="deltaSeconds"/>
        /// of replay time while preserving the current play/pause state.
        /// </summary>
        public void SeekRelativeSeconds(double deltaSeconds)
        {
            if (!IsPlaying || IsSeekLocked || _playbackSegments.Count == 0 || TotalGlobalFrames <= 0)
                return;
            if (double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds) || Math.Abs(deltaSeconds) < 1e-6)
                return;

            float fixedDt = _fixedDeltaTime > 0f ? _fixedDeltaTime : (1f / 60f);
            int deltaFrames = (int)Math.Round(deltaSeconds / fixedDt);
            if (deltaFrames == 0)
                deltaFrames = deltaSeconds > 0d ? 1 : -1;

            int maxGlobal = Math.Max(0, TotalGlobalFrames - 1);
            if (deltaFrames < 0 && GlobalFrameCursor <= 0d)
                return;
            if (deltaFrames > 0 && GlobalFrameInt >= maxGlobal)
                return;

            SeekGlobalFrame(GlobalFrameInt + deltaFrames);
        }

        /// <summary>
        /// Seeks directly to an absolute global frame across the active playback session.
        /// </summary>
        public void SeekGlobalFrame(int globalFrame)
        {
            if (!IsPlaying || IsSeekLocked || _playbackSegments.Count == 0)
                return;

            int maxGlobal = Math.Max(0, TotalGlobalFrames - 1);
            int clamped = Mathf.Clamp(globalFrame, 0, maxGlobal);

            int targetIdx = _playbackSegments.Count - 1;
            int targetLocal = 0;
            for (int i = 0; i < _playbackSegments.Count; i++)
            {
                PlaybackSegmentSlot slot = _playbackSegments[i];
                int segEnd = slot.GlobalStartFrame + slot.FrameCount;
                if (clamped < segEnd || i == _playbackSegments.Count - 1)
                {
                    targetIdx = i;
                    targetLocal = Mathf.Clamp(clamped - slot.GlobalStartFrame, 0, Math.Max(0, slot.FrameCount - 1));
                    break;
                }
            }

            PlaybackSegmentSlot targetSlot = _playbackSegments[targetIdx];
            bool targetIsTransition = _isMultiLevel
                && targetIdx < _playbackSegments.Count - 1
                && targetSlot.FrameCount > targetSlot.PlayableFrameCount
                && targetLocal >= targetSlot.PlayableFrameCount;

            if (targetIdx == _playbackPosIndex && _activePayload != null && Game.currentLevel != null && targetIsTransition == _inLevelTransition)
            {
                bool debug = ReplayLog.IsDebugEnabled;
                long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

                int maxLocal = Math.Max(0, GetEffectiveFrameCount() - 1);
                targetLocal = Mathf.Clamp(targetLocal, 0, maxLocal);
                _localFrameCursor = targetLocal;
                _localFrameInt = targetLocal;
                _localFrameFrac = 0f;
                _lastPlayedFrameInt = targetLocal;
                _lastLoadError = null;
                _reachedPlaybackEnd = false;
                _transitionFramesCompleted = false;
                _waitingAtTransitionTail = false;
                _forceApplyStateNextTick = true;
                ForceRenderAllScopesImmediate();
                if (_inLevelTransition)
                    ApplyCurrentCameraImmediate();

                if (debug)
                {
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Perf[PlaySeek] mode={0} globalFrame={1} localFrame={2} cost={3:F2}ms",
                        _inLevelTransition ? "local-transition" : "local", clamped, targetLocal,
                        ReplayLog.TicksToMs(Stopwatch.GetTimestamp() - tStart)));
                }
            }
            else if (targetIsTransition && targetIdx == _playbackPosIndex && _activePayload != null && Game.currentLevel != null && !_inLevelTransition)
            {
                if (ReplayLog.IsDebugEnabled)
                {
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Play[SeekLevelTransition] globalFrame={0} targetSlot={1} targetLocal={2}",
                        clamped, targetIdx, targetLocal));
                }

                // Complete the already-loaded level via vanilla CompleteLevel() without launching
                // an uncancellable preload yet; if playback is unpaused, OnPreLateUpdate starts
                // background preloading once scrubbing ends.
                string err;
                if (!EnterLevelTransition(targetIdx, targetLocal, false, out err))
                {
                    ReplayLog.Error("TwilightReplay: seek level transition failed: " + err);
                    HandleInSessionLoadFailure(err);
                }
            }
            else
            {
                if (ReplayLog.IsDebugEnabled)
                {
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Play[SeekCrossSegment] globalFrame={0} targetSlot={1} targetLocal={2} targetTransition={3}",
                        clamped, targetIdx, targetLocal, targetIsTransition));
                }

                string err;
                if (!LoadSegmentAtFrame(targetIdx, targetLocal, out err))
                {
                    ReplayLog.Error("TwilightReplay: seek load failed: " + err);
                    HandleInSessionLoadFailure(err);
                }
            }
        }

        /// <summary>
        /// Called from Harmony postfix on <c>Game.AfterLoad</c>. Activates full playback
        /// isolation before live simulation can disturb the newly loaded scene.
        /// </summary>
        public void OnGameAfterLoad()
        {
            if (!IsPlaying || !_loadingSegment)
                return;

            bool debug = ReplayLog.IsDebugEnabled;
            long tAfterLoad = debug ? Stopwatch.GetTimestamp() : 0L;

            _loadingSegment = false;
            _inLevelTransition = false;
            _transitionFramesCompleted = false;
            _waitingAtTransitionTail = false;
            _preloadWorkshopFallback = false;
            _skipNextDeltaAdvance = true;
            _lastLoadError = null;
            Physics.autoSimulation = false;
            Time.timeScale = 1f;

            if (ReplayRecorder.instance != null)
                ReplayRecorder.instance.state = ReplayRecorder.ReplayState.PlayForward;

            Human human = Human.Localplayer;
            if (human != null)
            {
                human.disableInput = true;
                if (human.player != null && human.player.cameraController != null)
                    _cameraController.Attach(human.player.cameraController);
            }

            int maxLocal = Math.Max(0, GetEffectiveFrameCount() - 1);
            int startFrame = Mathf.Clamp(_pendingStartLocalFrame, 0, maxLocal);
            _localFrameCursor = startFrame;
            _localFrameInt = startFrame;
            _localFrameFrac = 0f;
            _lastPlayedFrameInt = startFrame;
            _forceApplyStateNextTick = true;

            PlaybackSegmentSlot curSlot = (_playbackPosIndex >= 0 && _playbackPosIndex < _playbackSegments.Count)
                ? _playbackSegments[_playbackPosIndex]
                : null;
            bool startInTransition = _isMultiLevel
                && curSlot != null
                && _playbackPosIndex < _playbackSegments.Count - 1
                && curSlot.FrameCount > curSlot.PlayableFrameCount
                && startFrame >= curSlot.PlayableFrameCount;

            if (startInTransition)
            {
                _inLevelTransition = true;
                CompleteCurrentLevelForTransition();
                ReleaseSceneFramesOnly();
            }

            // Ensure persistent scopes (notably NetPlayer) flip isMaster=false immediately
            // so SetMaster(false) makes bodies kinematic before the first RenderState.
            SyncScopeMasterStates();
            ForceRenderAllScopesImmediate();
            ApplyCurrentCameraImmediate();

            ResetPlaybackPerfWindow();
            if (debug)
            {
                long tEnd = Stopwatch.GetTimestamp();
                double sceneLoadMs = _perfSceneLoadStartTs > 0L ? ReplayLog.TicksToMs(tAfterLoad - _perfSceneLoadStartTs) : 0.0;
                double armMs = ReplayLog.TicksToMs(tEnd - tAfterLoad);
                int liveScopes = NetScope.all != null ? NetScope.all.Count : 0;
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Perf[PlayAfterLoad] seg={0} startFrame={1} liveScopes={2} playerMatched={3} | sceneLoad={4:F1}ms arm={5:F2}ms",
                    CurrentSegmentIndex, startFrame, liveScopes, _playerScopeMatchedThisTick, sceneLoadMs, armMs));
                _perfSceneLoadStartTs = 0L;
            }
        }

        /// <summary>
        /// Called from Harmony prefix on <c>NetGame.PreLateUpdate</c> immediately before
        /// <c>NetScope.Apply()</c> iterates all scopes.
        /// </summary>
        public void OnPreLateUpdate()
        {
            if (!IsPlaying || _loadingSegment || _activePayload == null)
                return;

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;
            if (debug)
            {
                if (_perfWindowStartTs == 0L)
                    InitPlaybackPerfWindowStart();
                _perfPlayScopeFrameTicks = 0L;
                _perfPlayScopeFrameCount = 0;
            }

            _playerScopeMatchedThisTick = false;

            int frameCount = GetEffectiveFrameCount();
            if (frameCount <= 0)
                return;

            bool canAdvance = !_isPaused && !_exitConfirmOpen && !IsTimelineScrubbing;

            if (_skipNextDeltaAdvance)
            {
                _skipNextDeltaAdvance = false;
                if (canAdvance && _inLevelTransition &&
                    _preloadState == TransitionPreloadState.None && !_preloadWorkshopFallback &&
                    _playbackPosIndex + 1 < _playbackSegments.Count)
                {
                    BeginTransitionPreload(_playbackPosIndex + 1);
                }
                canAdvance = false;
            }

            if (canAdvance)
            {
                if (_inLevelTransition)
                {
                    if (_preloadState == TransitionPreloadState.None && !_preloadWorkshopFallback &&
                        _playbackPosIndex + 1 < _playbackSegments.Count)
                    {
                        BeginTransitionPreload(_playbackPosIndex + 1);
                    }

                    if (!_transitionFramesCompleted)
                    {
                        double advance = (Time.unscaledDeltaTime * _playbackSpeed) / _fixedDeltaTime;
                        _localFrameCursor += advance;

                        if (_localFrameCursor >= frameCount)
                        {
                            _localFrameCursor = Math.Max(0, frameCount - 1);
                            _transitionFramesCompleted = true;

                            if (_preloadWorkshopFallback)
                            {
                                _preloadWorkshopFallback = false;
                                FlushPlaybackPerfWindow("segment-chain");
                                string err;
                                if (!LoadSegmentAtFrame(_playbackPosIndex + 1, 0, out err))
                                {
                                    ReplayLog.Error("TwilightReplay: failed to chain next segment: " + err);
                                    HandleInSessionLoadFailure(err);
                                }
                                return;
                            }

                            if (_preloadState != TransitionPreloadState.ReadyToActivate)
                                _waitingAtTransitionTail = true;
                        }
                    }
                    else
                    {
                        if (_preloadWorkshopFallback)
                        {
                            _preloadWorkshopFallback = false;
                            FlushPlaybackPerfWindow("segment-chain");
                            string err;
                            if (!LoadSegmentAtFrame(_playbackPosIndex + 1, 0, out err))
                            {
                                ReplayLog.Error("TwilightReplay: failed to chain next segment: " + err);
                                HandleInSessionLoadFailure(err);
                            }
                            return;
                        }

                        _waitingAtTransitionTail = (_preloadState == TransitionPreloadState.Loading);
                    }
                }
                else
                {
                    double advance = (Time.unscaledDeltaTime * _playbackSpeed) / _fixedDeltaTime;
                    _localFrameCursor += advance;

                    PlaybackSegmentSlot curSlot = (_playbackPosIndex >= 0 && _playbackPosIndex < _playbackSegments.Count)
                        ? _playbackSegments[_playbackPosIndex]
                        : null;
                    bool hasNextSegment = _isMultiLevel && _playbackPosIndex + 1 < _playbackSegments.Count;

                    if (hasNextSegment && curSlot != null && _localFrameCursor >= curSlot.PlayableFrameCount)
                    {
                        FlushPlaybackPerfWindow("level-transition");
                        string err;
                        if (!EnterLevelTransition(_playbackPosIndex, _localFrameCursor, true, out err))
                        {
                            ReplayLog.Error("TwilightReplay: failed to enter level transition: " + err);
                            HandleInSessionLoadFailure(err);
                        }
                        return;
                    }

                    if (_localFrameCursor >= frameCount)
                    {
                        if (hasNextSegment)
                        {
                            FlushPlaybackPerfWindow("level-transition");
                            string err;
                            if (!EnterLevelTransition(_playbackPosIndex, _localFrameCursor, true, out err))
                            {
                                ReplayLog.Error("TwilightReplay: failed to enter level transition: " + err);
                                HandleInSessionLoadFailure(err);
                            }
                            return;
                        }
                        else
                        {
                            _localFrameCursor = Math.Max(0, frameCount - 1);
                            _isPaused = true;
                            _reachedPlaybackEnd = true;
                        }
                    }
                }
            }

            int maxIdx = frameCount - 1;
            _localFrameInt = Mathf.Clamp((int)Math.Floor(_localFrameCursor), 0, maxIdx);
            _localFrameFrac = (float)(_localFrameCursor - _localFrameInt);
            if (_localFrameInt >= maxIdx || _waitingAtTransitionTail)
                _localFrameFrac = 0f;

            if (debug)
            {
                long elapsed = Stopwatch.GetTimestamp() - tStart;
                _perfPreLateTicksSum += elapsed;
                if (elapsed > _perfPreLateTicksMax)
                    _perfPreLateTicksMax = elapsed;
            }
        }

        /// <summary>
        /// Called from Harmony prefix on <c>ReplayRecorder.Play</c> for each active <see cref="NetScope"/>.
        /// Matches <c>NetPlayer</c> by type rather than raw <c>netId</c> (Appendix C.2) to replay
        /// player events while unified Pose + UnderwaterState drives player transforms and audio.
        /// </summary>
        public void OnPlayScope(NetScope scope)
        {
            if (!IsPlaying || _loadingSegment || scope == null || scope.exitingLevel)
                return;

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            if (scope is NetPlayer)
            {
                _playerScopeMatchedThisTick = true;
                if (_playerFrames != null && !_isPaused && !_exitConfirmOpen && !_waitingAtTransitionTail && !_forceApplyStateNextTick && _localFrameInt > _lastPlayedFrameInt)
                {
                    scope.PlaybackEvents(_playerFrames, _lastPlayedFrameInt, _localFrameInt);
                }
            }
            else
            {
                if (_inLevelTransition)
                    return;

                NetFrames frames;
                if (!_sceneFrames.TryGetValue(scope.netId, out frames) || frames == null)
                    return;

                scope.RenderState(frames, _localFrameInt, _localFrameFrac);

                if (!_isPaused && !_exitConfirmOpen && !_forceApplyStateNextTick && _localFrameInt > _lastPlayedFrameInt)
                {
                    scope.PlaybackEvents(frames, _lastPlayedFrameInt, _localFrameInt);
                }
            }

            if (debug)
            {
                _perfPlayScopeFrameTicks += (Stopwatch.GetTimestamp() - tStart);
                _perfPlayScopeFrameCount++;
            }
        }

        private void Update()
        {
            if (!IsPlaying)
                return;

            if (MenuSystem.keyboardState != KeyboardState.None)
                return;

            // Vanilla Game.Update only routes Escape to ShowPause during PlayingLevel.
            // Provide a fallback while loading or non-PlayingLevel so Exit Confirm stays reachable.
            if ((Game.instance == null || Game.instance.state != GameState.PlayingLevel) &&
                Input.GetKeyDown(KeyCode.Escape))
            {
                ToggleExitConfirm();
                return;
            }

            if (_exitConfirmOpen)
                return;

            if (ConfigService.Instance == null)
                return;

            SettingsModel s = ConfigService.Instance.Settings;
            if (Input.GetKeyDown(s.KeyPlayPause))
                TogglePause();
            if (Input.GetKeyDown(s.KeyToggleHud))
                _hudVisible = !_hudVisible;
            if (Input.GetKeyDown(s.KeyRewind))
                SeekStep(-1);
            if (Input.GetKeyDown(s.KeyFastForward))
                SeekStep(1);
            if (Input.GetKeyDown(s.KeyFramePrev))
                StepFrames(-1);
            if (Input.GetKeyDown(s.KeyFrameNext))
                StepFrames(1);
            if (Input.GetKeyDown(s.KeyCycleCamera))
                CycleCameraMode();
            if (Input.GetKeyDown(s.KeySpeedDown))
                CycleSpeed(-1);
            if (Input.GetKeyDown(s.KeySpeedUp))
                CycleSpeed(1);
            if (Input.GetKeyDown(s.KeySpeedFineDown))
                AdjustSpeed(-FineSpeedStep);
            if (Input.GetKeyDown(s.KeySpeedFineUp))
                AdjustSpeed(FineSpeedStep);
            if (Input.GetKeyDown(s.KeySpeedReset))
                ResetSpeed();
        }

        private void LateUpdate()
        {
            if (!IsPlaying || _loadingSegment || _activePayload == null)
                return;

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            int frameCount = GetEffectiveFrameCount();
            if (frameCount <= 0)
                return;

            int maxIdx = frameCount - 1;
            int idx0 = Mathf.Clamp(_localFrameInt, 0, maxIdx);
            int idx1 = Mathf.Clamp(idx0 + 1, 0, maxIdx);

            ReplayFrame f0 = _activePayload.Frames[idx0];
            ReplayFrame f1 = _activePayload.Frames[idx1];

            CurrentInputSnapshot = f0.Input;

            Human human = Human.Localplayer;
            if (human != null)
            {
                RagdollPoseUtil.ApplyPose(human, f0.Pose, f1.Pose, _localFrameFrac, true);
                RagdollPoseUtil.ApplyUnderwaterState(human, _localFrameFrac < 0.5f ? f0.UnderwaterState : f1.UnderwaterState);

                if (!_cameraController.IsAttached && human.player != null && human.player.cameraController != null)
                    _cameraController.Attach(human.player.cameraController);

                _cameraController.UpdateCamera(human, f0.Camera, f1.Camera, _localFrameFrac, PointerOverHud, _exitConfirmOpen);
            }

            _lastPlayedFrameInt = _localFrameInt;
            _forceApplyStateNextTick = false;

            if (debug)
            {
                long elapsed = Stopwatch.GetTimestamp() - tStart;
                _perfLateTicksSum += elapsed;
                if (elapsed > _perfLateTicksMax)
                    _perfLateTicksMax = elapsed;
                _perfPlayScopeTicksSum += _perfPlayScopeFrameTicks;
                if (_perfPlayScopeFrameTicks > _perfPlayScopeTicksMax)
                    _perfPlayScopeTicksMax = _perfPlayScopeFrameTicks;
                _perfPlayScopeCountSum += _perfPlayScopeFrameCount;
                if (_perfPlayScopeFrameCount > _perfPlayScopeCountMax)
                    _perfPlayScopeCountMax = _perfPlayScopeFrameCount;
                if (!_playerScopeMatchedThisTick)
                    _perfPlayerMissFrames++;
                _perfWindowFrames++;
                if (_perfWindowFrames >= PerfWindowFrames)
                    FlushPlaybackPerfWindow("window");
            }
        }

        private bool LoadSegmentAtFrame(int playbackPosIndex, int localFrame, out string error)
        {
            error = null;
            if (_activeEntry == null || playbackPosIndex < 0 || playbackPosIndex >= _playbackSegments.Count)
            {
                error = "Invalid playback segment target.";
                return false;
            }
            if (Game.instance == null || App.instance == null)
            {
                error = "Game.instance or App.instance is null; cannot launch level.";
                return false;
            }

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            ClearSubtitleLoadingProgress();

            // Release the previous segment before reading the next one so old and new
            // segment buffers never coexist on the 32-bit managed heap.
            ReleaseSegmentFrames();
            _activePayload = null;
            CurrentInputSnapshot = null;
            _lastLoadError = null;
            _inLevelTransition = false;
            _transitionFramesCompleted = false;
            _waitingAtTransitionTail = false;
            _preloadWorkshopFallback = false;

            PlaybackSegmentSlot slot = _playbackSegments[playbackPosIndex];
            SegmentPayload payload;
            if (!TwrFormat.TryReadSegmentPayload(_activeEntry.FilePath, slot.Manifest, out payload, out error))
                return false;

            long tAfterRead = debug ? Stopwatch.GetTimestamp() : 0L;

            _activePayload = payload;
            _playbackPosIndex = playbackPosIndex;
            _pendingStartLocalFrame = localFrame;
            _reachedPlaybackEnd = false;
            _loadingSegment = true;
            _playerScopeMatchedThisTick = false;

            bool targetIsTransition = _isMultiLevel
                && playbackPosIndex < _playbackSegments.Count - 1
                && slot.FrameCount > slot.PlayableFrameCount
                && localFrame >= slot.PlayableFrameCount;
            int streamCount = targetIsTransition
                ? BuildPlayerOnlyNetFrames(payload)
                : BuildSegmentNetFrames(payload);

            if (debug)
            {
                long tAfterBuild = Stopwatch.GetTimestamp();
                double readMs = ReplayLog.TicksToMs(tAfterRead - tStart);
                double buildMs = ReplayLog.TicksToMs(tAfterBuild - tAfterRead);
                double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                int wakeUpCount = slot.Manifest.wakeUps != null ? slot.Manifest.wakeUps.Count : 0;
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Perf[PlayLoadSeg] seg={0} level={1} targetFrame={2} frames={3} wakeUps={4} sceneScopes={5} streams={6} | read={7:F2}ms buildNetFrames={8:F2}ms heap={9:F1}MB",
                    slot.OriginalSegmentIndex, slot.Manifest.levelKey ?? "?", localFrame,
                    payload != null && payload.Frames != null ? payload.Frames.Count : 0,
                    wakeUpCount, _sceneFrames.Count, streamCount, readMs, buildMs, heapMb));
                _perfSceneLoadStartTs = tAfterBuild;
            }

            // Detach camera from old player instance before level unload.
            _cameraController.Detach();
            Physics.autoSimulation = false;

            LaunchSegmentLevel(slot.Manifest);
            return true;
        }

        /// <summary>
        /// Enters the vanilla inter-level transition state for <paramref name="playbackPosIndex"/>
        /// by calling <c>Game.currentLevel.CompleteLevel()</c> (<c>DisableOnExit.ExitingLevel</c>
        /// and <c>NetScope.ExitingLevel</c>) directly inside the active level scene without loading
        /// the Empty scene. Releases scene scope streams while preserving the current level's sky,
        /// fog, lighting, clouds, persistent player, and camera takeover. When
        /// <paramref name="startPreload"/> is true, concurrently preloads the next segment directly
        /// on top of the completed level.
        /// </summary>
        private bool EnterLevelTransition(int playbackPosIndex, double targetLocalCursor, bool startPreload, out string error)
        {
            error = null;
            if (_activeEntry == null || playbackPosIndex < 0 || playbackPosIndex >= _playbackSegments.Count)
            {
                error = "Invalid transition segment target.";
                return false;
            }
            if (_activePayload == null || _playbackPosIndex != playbackPosIndex || Game.currentLevel == null)
            {
                error = "Current segment level is not loaded for transition.";
                return false;
            }

            PlaybackSegmentSlot slot = _playbackSegments[playbackPosIndex];

            // Keep _activePayload and _playerFrames; release heavy scene/dynamic scope streams.
            ReleaseSceneFramesOnly();

            if (!_inLevelTransition)
            {
                CompleteCurrentLevelForTransition();
            }
            else if (Game.instance != null)
            {
                Game.instance.state = GameState.LoadingLevel;
            }

            _inLevelTransition = true;
            _loadingSegment = false;
            _reachedPlaybackEnd = false;
            _preloadWorkshopFallback = false;
            _lastLoadError = null;
            _skipNextDeltaAdvance = false;

            Physics.autoSimulation = false;
            Time.timeScale = 1f;
            if (ReplayRecorder.instance != null)
                ReplayRecorder.instance.state = ReplayRecorder.ReplayState.PlayForward;

            Human human = Human.Localplayer;
            if (human != null)
            {
                human.disableInput = true;
                if (human.player != null && human.player.cameraController != null)
                    _cameraController.Attach(human.player.cameraController);
            }

            int frameCount = GetEffectiveFrameCount();
            int maxIdx = Math.Max(0, frameCount - 1);
            bool hasTransitionFrames = slot.FrameCount > slot.PlayableFrameCount && frameCount > slot.PlayableFrameCount;

            if (hasTransitionFrames)
            {
                if (targetLocalCursor >= frameCount)
                {
                    _localFrameCursor = maxIdx;
                    _localFrameInt = maxIdx;
                    _localFrameFrac = 0f;
                    _transitionFramesCompleted = true;
                    _waitingAtTransitionTail = startPreload;
                }
                else
                {
                    double clampedCursor = targetLocalCursor < slot.PlayableFrameCount
                        ? slot.PlayableFrameCount
                        : targetLocalCursor;
                    if (clampedCursor > maxIdx)
                        clampedCursor = maxIdx;
                    _localFrameCursor = clampedCursor;
                    _localFrameInt = Mathf.Clamp((int)Math.Floor(_localFrameCursor), 0, maxIdx);
                    _localFrameFrac = _localFrameInt >= maxIdx ? 0f : (float)(_localFrameCursor - _localFrameInt);
                    _transitionFramesCompleted = false;
                    _waitingAtTransitionTail = false;
                }
            }
            else
            {
                // Segment has 0 recorded transition frames; hold the last playable pose in the
                // completed level scene while loading the next level.
                _localFrameCursor = maxIdx;
                _localFrameInt = maxIdx;
                _localFrameFrac = 0f;
                _transitionFramesCompleted = true;
                _waitingAtTransitionTail = startPreload;
            }

            _lastPlayedFrameInt = _localFrameInt;
            _forceApplyStateNextTick = true;

            SyncScopeMasterStates();
            ForceRenderAllScopesImmediate();
            ApplyCurrentCameraImmediate();

            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Play[EnterLevelTransition] seg={0} localFrame={1}/{2} playable={3} startPreload={4} tailWait={5}",
                    slot.OriginalSegmentIndex, _localFrameInt, frameCount, slot.PlayableFrameCount, startPreload, _waitingAtTransitionTail));
            }

            if (startPreload && _playbackPosIndex + 1 < _playbackSegments.Count)
            {
                BeginTransitionPreload(_playbackPosIndex + 1);
            }
            else
            {
                ClearSubtitleLoadingProgress();
            }

            return true;
        }

        private static void CompleteCurrentLevelForTransition()
        {
            if (Game.currentLevel != null)
            {
                Game.currentLevel.CompleteLevel();
            }
            if (Game.instance != null)
            {
                Game.instance.state = GameState.LoadingLevel;
            }
        }

        private void BeginTransitionPreload(int nextPlaybackPosIndex)
        {
            if (_preloadState != TransitionPreloadState.None || _preloadCoroutine != null)
                return;
            if (_activeEntry == null || nextPlaybackPosIndex < 0 || nextPlaybackPosIndex >= _playbackSegments.Count)
                return;

            PlaybackSegmentSlot nextSlot = _playbackSegments[nextPlaybackPosIndex];
            string sceneName;
            WorkshopItemSource nextLevelType;
            bool isBundle;
            if (!ResolvePreloadScene(nextSlot.Manifest, out sceneName, out nextLevelType, out isBundle))
            {
                if (isBundle)
                {
                    // Workshop asset bundles load synchronously via Game.LoadLevel; fall back at tail.
                    _preloadWorkshopFallback = true;
                    return;
                }
                HandleInSessionLoadFailure("Cannot resolve next level scene for segment " + nextSlot.OriginalSegmentIndex + ".");
                return;
            }

            ShowSubtitleLoadingProgress();
            _preloadState = TransitionPreloadState.Loading;
            _preloadAbortToExit = false;
            _pendingAbortReturnToMenu = false;
            _preloadWorkshopFallback = false;
            _preloadCoroutine = StartCoroutine(PreloadNextSegmentCoroutine(nextPlaybackPosIndex, nextSlot, sceneName, nextLevelType));
        }

        private static bool ResolvePreloadScene(SegmentManifest seg, out string sceneName, out WorkshopItemSource levelType, out bool isBundle)
        {
            sceneName = null;
            levelType = WorkshopItemSource.BuiltIn;
            isBundle = false;

            if (seg == null || Game.instance == null)
                return false;

            levelType = (WorkshopItemSource)seg.levelType;
            switch (levelType)
            {
                case WorkshopItemSource.Subscription:
                case WorkshopItemSource.LocalWorkshop:
                    isBundle = true;
                    return false;

                case WorkshopItemSource.EditorPick:
                    if (Game.instance.editorPickLevels != null &&
                        seg.levelNumber >= 0 &&
                        seg.levelNumber < Game.instance.editorPickLevels.Length)
                    {
                        sceneName = Game.instance.editorPickLevels[seg.levelNumber];
                    }
                    return !string.IsNullOrEmpty(sceneName);

                default:
                    levelType = WorkshopItemSource.BuiltIn;
                    int idx = Math.Max(0, seg.levelNumber);
                    if (Game.instance.levels != null && idx < Game.instance.levels.Length)
                    {
                        sceneName = Game.instance.levels[idx];
                    }
                    return !string.IsNullOrEmpty(sceneName);
            }
        }

        private static PayloadReadJob StartBackgroundPayloadRead(string filePath, SegmentManifest seg)
        {
            var job = new PayloadReadJob
            {
                FilePath = filePath,
                Segment = seg
            };

            var worker = new System.Threading.Thread(() =>
            {
                long t0 = Stopwatch.GetTimestamp();
                SegmentPayload payload;
                string err;
                bool ok = TwrFormat.TryReadSegmentPayload(job.FilePath, job.Segment, true, out payload, out err);
                job.ReadMs = ReplayLog.TicksToMs(Stopwatch.GetTimestamp() - t0);
                if (ok)
                    job.Result = payload;
                else
                    job.Error = string.IsNullOrEmpty(err) ? "Failed to read next segment payload." : err;
                job.Done = true;
            })
            {
                IsBackground = true,
                Name = "TwilightReplay.PayloadPreload"
            };
            worker.Start();
            return job;
        }

        private IEnumerator PreloadNextSegmentCoroutine(
            int nextPlaybackPosIndex,
            PlaybackSegmentSlot nextSlot,
            string sceneName,
            WorkshopItemSource nextLevelType)
        {
            bool debug = ReplayLog.IsDebugEnabled;
            long tPreloadStart = debug ? Stopwatch.GetTimestamp() : 0L;

            // Keep background loading low priority while transition frames play smoothly.
            Application.backgroundLoadingPriority = ThreadPriority.Low;

            PayloadReadJob payloadJob = StartBackgroundPayloadRead(_activeEntry.FilePath, nextSlot.Manifest);

            // Match vanilla Game.PassLevel's 1-frame yield after CompleteLevel() so DisableOnExit
            // renders cleanly before LoadSceneAsync begins while payload decoding runs on the worker.
            yield return null;

            if (_preloadAbortToExit)
            {
                CompletePreloadAbortDrain();
                yield break;
            }

            if (Game.instance != null)
            {
                Game.instance.state = GameState.LoadingLevel;
            }

            SwitchAssetBundle.LoadingCurrentScene switchLoader = SwitchAssetBundle.LoadSceneAsync(sceneName);
            AsyncOperation sceneLoader = null;
            if (switchLoader != null)
            {
                _activeSwitchLoader = switchLoader;
                while (!_preloadAbortToExit &&
                       switchLoader.mSceneLoader == null &&
                       switchLoader.mActive &&
                       switchLoader.mCurrentPhase != SwitchAssetBundle.LoadingScenePhase.kDone)
                {
                    bool done = switchLoader.isDone;
                    if (switchLoader.mSceneLoader != null)
                    {
                        switchLoader.mSceneLoader.allowSceneActivation = false;
                        break;
                    }
                    if (done)
                        break;
                    yield return null;
                }
                sceneLoader = switchLoader.mSceneLoader;
            }
            else
            {
                sceneLoader = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
                if (sceneLoader != null)
                    sceneLoader.allowSceneActivation = false;
            }

            _activePreloadOp = sceneLoader;

            if (_preloadAbortToExit)
            {
                if (sceneLoader != null)
                {
                    Application.backgroundLoadingPriority = ThreadPriority.High;
                    sceneLoader.allowSceneActivation = true;
                    while (!sceneLoader.isDone)
                        yield return null;
                }
                if (switchLoader != null)
                {
                    try { switchLoader.Shutdown(); }
                    catch (Exception) { }
                }
                Application.backgroundLoadingPriority = ThreadPriority.Low;
                CompletePreloadAbortDrain();
                yield break;
            }

            if (sceneLoader == null)
            {
                if (switchLoader != null)
                {
                    try { switchLoader.Shutdown(); }
                    catch (Exception) { }
                }
                _activeSwitchLoader = null;
                _activePreloadOp = null;
                _preloadState = TransitionPreloadState.None;
                _preloadCoroutine = null;
                _waitingAtTransitionTail = false;
                ClearSubtitleLoadingProgress();
                HandleInSessionLoadFailure("Failed to start async load for scene '" + sceneName + "'.");
                yield break;
            }

            // Phase 1: stream next scene up to 0.9 ready and decode payload concurrently.
            bool priorityBumped = false;
            while (!_preloadAbortToExit)
            {
                if (!priorityBumped && _waitingAtTransitionTail)
                {
                    priorityBumped = true;
                    Application.backgroundLoadingPriority = ThreadPriority.High;
                }

                bool sceneReady = sceneLoader.progress >= 0.9f || sceneLoader.isDone;
                if (sceneReady && payloadJob.Done)
                    break;
                yield return null;
            }

            if (_preloadAbortToExit)
            {
                Application.backgroundLoadingPriority = ThreadPriority.High;
                sceneLoader.allowSceneActivation = true;
                while (!sceneLoader.isDone)
                    yield return null;
                if (switchLoader != null)
                {
                    try { switchLoader.Shutdown(); }
                    catch (Exception) { }
                }
                Application.backgroundLoadingPriority = ThreadPriority.Low;
                CompletePreloadAbortDrain();
                yield break;
            }

            if (!string.IsNullOrEmpty(payloadJob.Error) || payloadJob.Result == null)
            {
                // Drain the already-queued async scene load so Unity's SceneManager stays unblocked,
                // then clean up the half-activated scene via AfterUnload() and report the load error.
                string readError = string.IsNullOrEmpty(payloadJob.Error)
                    ? "Failed to read next segment payload."
                    : payloadJob.Error;
                ReplayLog.Error("TwilightReplay: background payload read failed: " + readError);

                Application.backgroundLoadingPriority = ThreadPriority.High;
                sceneLoader.allowSceneActivation = true;
                while (!sceneLoader.isDone)
                    yield return null;
                if (switchLoader != null)
                {
                    try { switchLoader.Shutdown(); }
                    catch (Exception) { }
                }
                Application.backgroundLoadingPriority = ThreadPriority.Low;

                _activePreloadOp = null;
                _activeSwitchLoader = null;
                _preloadState = TransitionPreloadState.None;
                _preloadCoroutine = null;
                _inLevelTransition = false;
                _waitingAtTransitionTail = false;
                ClearSubtitleLoadingProgress();

                if (Game.instance != null)
                    Game.instance.AfterUnload();
                HandleInSessionLoadFailure(readError);
                yield break;
            }

            if (debug)
            {
                double readyMs = ReplayLog.TicksToMs(Stopwatch.GetTimestamp() - tPreloadStart);
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Perf[PlayPreloadReady] nextSeg={0} scene={1} tailWait={2} | ready={3:F1}ms bgRead={4:F2}ms",
                    nextSlot.OriginalSegmentIndex, sceneName, _waitingAtTransitionTail, readyMs, payloadJob.ReadMs));
            }

            // Phase 2: hold activation until all recorded transition frames finish and playback is unpaused.
            _preloadState = TransitionPreloadState.ReadyToActivate;
            while (!_preloadAbortToExit)
            {
                if (_transitionFramesCompleted && !_isPaused && !_exitConfirmOpen && !IsTimelineScrubbing)
                    break;
                yield return null;
            }

            if (_preloadAbortToExit)
            {
                Application.backgroundLoadingPriority = ThreadPriority.High;
                sceneLoader.allowSceneActivation = true;
                while (!sceneLoader.isDone)
                    yield return null;
                if (switchLoader != null)
                {
                    try { switchLoader.Shutdown(); }
                    catch (Exception) { }
                }
                Application.backgroundLoadingPriority = ThreadPriority.Low;
                CompletePreloadAbortDrain();
                yield break;
            }

            // Phase 3: activate the preloaded next level and hand off cleanly to Game.AfterLoad -> OnGameAfterLoad.
            long tActivateStart = debug ? Stopwatch.GetTimestamp() : 0L;
            _preloadState = TransitionPreloadState.Activating;
            _loadingSegment = true;
            _waitingAtTransitionTail = false;

            ReleaseSegmentFrames();
            _activePayload = null;
            CurrentInputSnapshot = null;

            _playbackPosIndex = nextPlaybackPosIndex;
            _pendingStartLocalFrame = 0;
            _inLevelTransition = false;
            _transitionFramesCompleted = false;
            _reachedPlaybackEnd = false;
            _playerScopeMatchedThisTick = false;

            Game game = Game.instance;
            if (game != null)
            {
                game.BeforeLoad();
                game.state = GameState.LoadingLevel;
                game.currentLevelType = nextLevelType;
                game.workshopLevel = null;
                game.workshopLevelIsCustom = false;
                game.HasSceneLoaded = false;
            }
            if (App.instance != null)
                App.instance.SuspendDeltasForLoad();
            App.state = AppSate.LoadLevel;
            Physics.autoSimulation = false;
            NetStream.DiscardPools();

            Application.backgroundLoadingPriority = ThreadPriority.High;
            sceneLoader.allowSceneActivation = true;
            while (!sceneLoader.isDone || (game != null && !game.HasSceneLoaded && !_preloadAbortToExit))
            {
                yield return null;
            }

            if (switchLoader != null)
            {
                try { switchLoader.Shutdown(); }
                catch (Exception) { }
            }
            Application.backgroundLoadingPriority = ThreadPriority.Low;

            _activePreloadOp = null;
            _activeSwitchLoader = null;

            if (_preloadAbortToExit)
            {
                SignalManager.EndReset();
                if (App.instance != null)
                    App.instance.ResumeDeltasAfterLoad();
                CompletePreloadAbortDrain();
                yield break;
            }

            if (SubtitleManager.instance != null)
            {
                SubtitleManager.instance.SetProgress(ScriptLocalization.TUTORIAL.LOADING, 1f, 1f);
                _showedSubtitleLoading = false;
            }

            if (game == null || Game.currentLevel == null)
            {
                SignalManager.EndReset();
                if (App.instance != null)
                    App.instance.ResumeDeltasAfterLoad();
                App.state = AppSate.PlayLevel;
                _preloadState = TransitionPreloadState.None;
                _preloadCoroutine = null;
                HandleInSessionLoadFailure("Loaded level scene has no active Level component.");
                yield break;
            }

            game.currentLevelNumber = nextSlot.Manifest.levelNumber;

            // Discard pools BEFORE allocating NetStream tracks for the new segment, then invoke AfterLoad.
            NetStream.DiscardPools();
            _activePayload = payloadJob.Result;
            int streamCount = BuildSegmentNetFrames(_activePayload);

            if (debug)
            {
                _perfSceneLoadStartTs = tActivateStart;
                double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                int wakeUpCount = nextSlot.Manifest.wakeUps != null ? nextSlot.Manifest.wakeUps.Count : 0;
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Perf[PlayActivateSeg] seg={0} level={1} frames={2} wakeUps={3} sceneScopes={4} streams={5} | bgRead={6:F2}ms heap={7:F1}MB",
                    nextSlot.OriginalSegmentIndex, nextSlot.Manifest.levelKey ?? "?",
                    _activePayload != null && _activePayload.Frames != null ? _activePayload.Frames.Count : 0,
                    wakeUpCount, _sceneFrames.Count, streamCount, payloadJob.ReadMs, heapMb));
            }

            game.FixAssetBundleImport(false);
            game.AfterLoad(0, 0);

            if (MenuSystem.instance != null)
                MenuSystem.instance.ExitMenus();
            if (App.instance != null)
                App.instance.ResumeDeltasAfterLoad();
            if (MenuCameraEffects.instance != null)
                MenuCameraEffects.FadeOut(1f);
            App.state = AppSate.PlayLevel;

            _preloadState = TransitionPreloadState.None;
            _preloadCoroutine = null;
        }

        private void CompletePreloadAbortDrain()
        {
            bool returnToMenu = _pendingAbortReturnToMenu;
            PlaybackReturnContext returnContext = _returnContext;
            _returnContext = null;
            _preloadAbortToExit = false;
            _pendingAbortReturnToMenu = false;
            _preloadState = TransitionPreloadState.None;
            _preloadCoroutine = null;
            _activePreloadOp = null;
            _activeSwitchLoader = null;

            ClearSubtitleLoadingProgress();

            try
            {
                if (returnToMenu)
                {
                    ExitToReturnMenu(returnContext);
                }
                else
                {
                    RestoreLiveLocalPlayerWithoutReset();
                }
            }
            finally
            {
                _drainingPreloadForExit = false;
                Physics.autoSimulation = true;
            }
        }

        private void ShowSubtitleLoadingProgress()
        {
            if (SubtitleManager.instance != null)
            {
                SubtitleManager.instance.SetProgress(ScriptLocalization.TUTORIAL.LOADING);
                _showedSubtitleLoading = true;
            }
        }

        private void ClearSubtitleLoadingProgress()
        {
            if (_showedSubtitleLoading && SubtitleManager.instance != null)
            {
                SubtitleManager.instance.ClearProgress();
            }
            _showedSubtitleLoading = false;
        }

        private int BuildPlayerOnlyNetFrames(SegmentPayload payload)
        {
            ReleaseSegmentFrames();
            _playerFrames = new NetFrames();

            if (payload == null)
                return 0;

            int streamCount = 0;
            if (payload.EventTracks != null)
            {
                for (int t = 0; t < payload.EventTracks.Count; t++)
                {
                    ScopeEventTrack track = payload.EventTracks[t];
                    if (track == null || track.Kind != ScopeKind.Player || track.Events == null || track.Events.Count == 0)
                        continue;

                    for (int e = 0; e < track.Events.Count; e++)
                    {
                        ScopeEventRecord ev = track.Events[e];
                        if (ev == null || ev.EventBitLength <= 0 || ev.EventBytes == null || ev.EventBytes.Length == 0)
                            continue;

                        NetStream eventStream = NetStream.AllocStream(ev.EventBytes, -1, 0, false, false);
                        _playerFrames.PushEvents(ev.FrameIndex, eventStream);
                        streamCount++;
                    }
                }
            }

            payload.ScopeTracks = null;
            payload.EventTracks = null;
            return streamCount;
        }

        private void HandleInSessionLoadFailure(string err)
        {
            _loadingSegment = false;
            _waitingAtTransitionTail = false;
            _isPaused = true;
            _lastLoadError = string.IsNullOrEmpty(err) ? "Unknown error." : err;
            ClearSubtitleLoadingProgress();
            Physics.autoSimulation = false;
            _hudVisible = true;
        }

        private void LaunchSegmentLevel(SegmentManifest seg)
        {
            if (Game.instance == null || App.instance == null)
            {
                ReplayLog.Error("TwilightReplay: Game.instance or App.instance is null; cannot launch level.");
                return;
            }

            // Always reset currentLevelNumber so Game.LoadLevel never skips reloading the same level (Appendix C.3).
            Game.instance.currentLevelNumber = -1;

            var levelType = (WorkshopItemSource)seg.levelType;
            switch (levelType)
            {
                case WorkshopItemSource.BuiltIn:
                    Game.instance.workshopLevel = null;
                    Game.instance.workshopLevelIsCustom = false;
                    App.instance.LaunchSinglePlayer((ulong)seg.levelNumber, WorkshopItemSource.BuiltIn, 0, 0);
                    break;

                case WorkshopItemSource.EditorPick:
                    Game.instance.workshopLevel = null;
                    Game.instance.workshopLevelIsCustom = false;
                    App.instance.LaunchSinglePlayer((ulong)seg.levelNumber, WorkshopItemSource.EditorPick, 0, 0);
                    break;

                case WorkshopItemSource.Subscription:
                    App.instance.LaunchSinglePlayer(seg.GetWorkshopId(), WorkshopItemSource.Subscription, 0, 0);
                    break;

                case WorkshopItemSource.LocalWorkshop:
                    if (WorkshopRepository.instance != null)
                        WorkshopRepository.instance.ReloadLocalLevels();
                    App.instance.LaunchCustomLevel(seg.levelFolder, WorkshopItemSource.LocalWorkshop, 0, 0);
                    break;

                default:
                    Game.instance.workshopLevel = null;
                    Game.instance.workshopLevelIsCustom = false;
                    App.instance.LaunchSinglePlayer((ulong)Math.Max(0, seg.levelNumber), WorkshopItemSource.BuiltIn, 0, 0);
                    break;
            }
        }

        private int BuildSegmentNetFrames(SegmentPayload payload)
        {
            _playerFrames = new NetFrames();
            _sceneFrames.Clear();

            if (payload == null)
                return 0;

            int streamCount = 0;

            if (payload.ScopeTracks != null)
            {
                for (int t = 0; t < payload.ScopeTracks.Count; t++)
                {
                    ScopeStateTrack track = payload.ScopeTracks[t];
                    if (track == null || track.Kind == ScopeKind.Player || track.Runs == null || track.Runs.Count == 0)
                        continue;

                    NetFrames target;
                    if (!_sceneFrames.TryGetValue(track.OriginalNetId, out target))
                    {
                        target = new NetFrames();
                        _sceneFrames[track.OriginalNetId] = target;
                    }

                    for (int r = 0; r < track.Runs.Count; r++)
                    {
                        ScopeStateRun run = track.Runs[r];
                        if (run == null || run.StateBitLength <= 0 || run.StateBytes == null || run.StateBytes.Length == 0)
                            continue;

                        NetStream stateStream = NetStream.AllocStream(run.StateBytes, -1, 0, false, false);
                        target.PushState(run.StartFrame, stateStream);
                        streamCount++;

                        if (run.HoldFrames > 0)
                        {
                            target.PushState(run.StartFrame + run.HoldFrames, stateStream.AddRef());
                        }
                    }
                }
            }

            if (payload.EventTracks != null)
            {
                for (int t = 0; t < payload.EventTracks.Count; t++)
                {
                    ScopeEventTrack track = payload.EventTracks[t];
                    if (track == null || track.Events == null || track.Events.Count == 0)
                        continue;

                    NetFrames target;
                    if (track.Kind == ScopeKind.Player)
                    {
                        target = _playerFrames;
                    }
                    else
                    {
                        if (!_sceneFrames.TryGetValue(track.OriginalNetId, out target))
                        {
                            target = new NetFrames();
                            _sceneFrames[track.OriginalNetId] = target;
                        }
                    }

                    for (int e = 0; e < track.Events.Count; e++)
                    {
                        ScopeEventRecord ev = track.Events[e];
                        if (ev == null || ev.EventBitLength <= 0 || ev.EventBytes == null || ev.EventBytes.Length == 0)
                            continue;

                        NetStream eventStream = NetStream.AllocStream(ev.EventBytes, -1, 0, false, false);
                        target.PushEvents(ev.FrameIndex, eventStream);
                        streamCount++;
                    }
                }
            }

            // Underlying byte arrays are now owned by NetStream; release track wrappers immediately.
            payload.ScopeTracks = null;
            payload.EventTracks = null;
            return streamCount;
        }

        private void InitPlaybackPerfWindowStart()
        {
            _perfWindowStartTs = Stopwatch.GetTimestamp();
            _perfGc0Start = GC.CollectionCount(0);
            _perfGc1Start = GC.CollectionCount(1);
            _perfGc2Start = GC.CollectionCount(2);
        }

        private void ResetPlaybackPerfWindow()
        {
            _perfWindowStartTs = 0L;
            _perfWindowFrames = 0;
            _perfPreLateTicksSum = 0L;
            _perfPreLateTicksMax = 0L;
            _perfPlayScopeFrameTicks = 0L;
            _perfPlayScopeFrameCount = 0;
            _perfPlayScopeTicksSum = 0L;
            _perfPlayScopeTicksMax = 0L;
            _perfPlayScopeCountSum = 0;
            _perfPlayScopeCountMax = 0;
            _perfLateTicksSum = 0L;
            _perfLateTicksMax = 0L;
            _perfPlayerMissFrames = 0;
        }

        private void FlushPlaybackPerfWindow(string reason)
        {
            if (!ReplayLog.IsDebugEnabled || _perfWindowFrames <= 0)
            {
                ResetPlaybackPerfWindow();
                return;
            }

            long nowTs = Stopwatch.GetTimestamp();
            double wallSec = _perfWindowStartTs > 0L ? (ReplayLog.TicksToMs(nowTs - _perfWindowStartTs) / 1000.0) : 0.0;
            double fps = wallSec > 0.001 ? (_perfWindowFrames / wallSec) : 0.0;
            double preAvgMs = ReplayLog.TicksToMs(_perfPreLateTicksSum) / _perfWindowFrames;
            double preMaxMs = ReplayLog.TicksToMs(_perfPreLateTicksMax);
            double scopeAvgMs = ReplayLog.TicksToMs(_perfPlayScopeTicksSum) / _perfWindowFrames;
            double scopeMaxMs = ReplayLog.TicksToMs(_perfPlayScopeTicksMax);
            double lateAvgMs = ReplayLog.TicksToMs(_perfLateTicksSum) / _perfWindowFrames;
            double lateMaxMs = ReplayLog.TicksToMs(_perfLateTicksMax);
            double avgScopes = (double)_perfPlayScopeCountSum / _perfWindowFrames;
            int gc0 = GC.CollectionCount(0) - _perfGc0Start;
            int gc1 = GC.CollectionCount(1) - _perfGc1Start;
            int gc2 = GC.CollectionCount(2) - _perfGc2Start;
            double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);

            ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                "Perf[Playback:{0}] seg={1} frames={2} {3:F1}fps speed={4:0.##}x cam={5} | pre={6:F3}/{7:F3}ms scope={8:F3}/{9:F3}ms late={10:F3}/{11:F3}ms | scopes={12:F1}/f(max {13}) playerMiss={14} | gc={15}/{16}/{17} heap={18:F1}MB",
                reason, CurrentSegmentIndex, _perfWindowFrames, fps, _playbackSpeed, _cameraController.Mode,
                preAvgMs, preMaxMs, scopeAvgMs, scopeMaxMs, lateAvgMs, lateMaxMs,
                avgScopes, _perfPlayScopeCountMax, _perfPlayerMissFrames,
                gc0, gc1, gc2, heapMb));

            ResetPlaybackPerfWindow();
        }

        private void ReleaseSegmentFrames()
        {
            ReleaseNetFrames(_playerFrames);
            _playerFrames = null;

            ReleaseSceneFramesOnly();
        }

        private void ReleaseSceneFramesOnly()
        {
            foreach (KeyValuePair<uint, NetFrames> kv in _sceneFrames)
            {
                ReleaseNetFrames(kv.Value);
            }
            _sceneFrames.Clear();
        }

        private static void ReleaseNetFrames(NetFrames frames)
        {
            if (frames == null)
                return;

            lock (frames.framesLock)
            {
                for (int i = 0; i < frames.frameQueue.Count; i++)
                {
                    if (frames.frameQueue[i].stream != null)
                        frames.frameQueue[i].stream.Release();
                }
                frames.frameQueue.Clear();

                for (int i = 0; i < frames.eventQueue.Count; i++)
                {
                    if (frames.eventQueue[i].stream != null)
                        frames.eventQueue[i].stream.Release();
                }
                frames.eventQueue.Clear();
            }
        }

        private static void SyncScopeMasterStates()
        {
            if (NetScope.all == null || NetGame.isServer || ReplayRecorder.isRecording)
                return;

            for (int i = 0; i < NetScope.all.Count; i++)
            {
                NetScope scope = NetScope.all[i];
                if (scope == null || scope.exitingLevel)
                    continue;
                scope.Collect();
            }
        }

        private void ForceRenderAllScopesImmediate()
        {
            _playerScopeMatchedThisTick = false;
            if (NetScope.all != null)
            {
                for (int i = 0; i < NetScope.all.Count; i++)
                {
                    NetScope scope = NetScope.all[i];
                    if (scope == null || scope.exitingLevel)
                        continue;
                    if (scope is NetPlayer)
                    {
                        _playerScopeMatchedThisTick = true;
                        continue;
                    }
                    if (_inLevelTransition)
                        continue;
                    NetFrames frames;
                    if (!_sceneFrames.TryGetValue(scope.netId, out frames) || frames == null)
                        continue;
                    scope.RenderState(frames, _localFrameInt, _localFrameFrac);
                }
            }

            if (_activePayload != null && _activePayload.Frames != null && _activePayload.Frames.Count > 0)
            {
                Human human = Human.Localplayer;
                if (human != null)
                {
                    int maxIdx = Math.Max(0, GetEffectiveFrameCount() - 1);
                    int idx0 = Mathf.Clamp(_localFrameInt, 0, maxIdx);
                    int idx1 = Mathf.Clamp(idx0 + 1, 0, maxIdx);
                    ReplayFrame f0 = _activePayload.Frames[idx0];
                    ReplayFrame f1 = _activePayload.Frames[idx1];
                    RagdollPoseUtil.ApplyPose(human, f0.Pose, f1.Pose, _localFrameFrac, true);
                    RagdollPoseUtil.ApplyUnderwaterState(human, _localFrameFrac < 0.5f ? f0.UnderwaterState : f1.UnderwaterState);
                }
            }
        }

        private void ApplyCurrentCameraImmediate()
        {
            if (_activePayload == null || _activePayload.Frames == null || _activePayload.Frames.Count == 0)
                return;

            Human human = Human.Localplayer;
            if (human == null)
                return;

            int maxIdx = Math.Max(0, GetEffectiveFrameCount() - 1);
            int idx0 = Mathf.Clamp(_localFrameInt, 0, maxIdx);
            int idx1 = Mathf.Clamp(idx0 + 1, 0, maxIdx);
            ReplayFrame f0 = _activePayload.Frames[idx0];
            ReplayFrame f1 = _activePayload.Frames[idx1];

            if (!_cameraController.IsAttached && human.player != null && human.player.cameraController != null)
                _cameraController.Attach(human.player.cameraController);

            _cameraController.UpdateCamera(human, f0.Camera, f1.Camera, _localFrameFrac, PointerOverHud, _exitConfirmOpen);
        }

        private int GetEffectiveFrameCount()
        {
            if (_activePayload == null || _activePayload.Frames == null)
                return 0;
            int payloadCount = _activePayload.Frames.Count;
            if (_playbackPosIndex >= 0 && _playbackPosIndex < _playbackSegments.Count)
            {
                int slotCount = _playbackSegments[_playbackPosIndex].FrameCount;
                if (slotCount > 0 && slotCount < payloadCount)
                    return slotCount;
            }
            return payloadCount;
        }

        private static bool HasNonEmptyString(string[] values)
        {
            if (values == null || values.Length == 0)
                return false;
            for (int i = 0; i < values.Length; i++)
            {
                if (!string.IsNullOrEmpty(values[i]) && values[i].Trim().Length > 0)
                    return true;
            }
            return false;
        }

        private static int AppendDistinctReasons(List<string> target, HashSet<string> seen, string[] reasons)
        {
            if (reasons == null || reasons.Length == 0)
                return 0;
            int added = 0;
            for (int i = 0; i < reasons.Length; i++)
            {
                string r = reasons[i];
                if (string.IsNullOrEmpty(r))
                    continue;
                string trimmed = r.Trim();
                if (trimmed.Length == 0)
                    continue;
                if (seen.Add(trimmed))
                {
                    target.Add(trimmed);
                    added++;
                }
            }
            return added;
        }

        private static string[] NormalizeDistinctReasons(string[] reasons)
        {
            if (reasons == null || reasons.Length == 0)
                return EmptyStrings;
            var list = new List<string>(reasons.Length);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AppendDistinctReasons(list, seen, reasons);
            return list.Count > 0 ? list.ToArray() : EmptyStrings;
        }

        private bool ComputeCurrentTiming(
            out double gameTimeSec,
            out double segmentSec,
            out double? lastSegmentSec,
            out double? totalAtLastSegmentSec,
            out GameState displayState,
            out PlaybackSegmentSlot activeSlot)
        {
            gameTimeSec = 0d;
            segmentSec = 0d;
            lastSegmentSec = null;
            totalAtLastSegmentSec = null;
            displayState = GameState.PlayingLevel;
            activeSlot = null;

            if (!IsPlaying || _playbackSegments.Count == 0 || _playbackPosIndex < 0 || _playbackPosIndex >= _playbackSegments.Count)
                return false;

            PlaybackSegmentSlot slot = _playbackSegments[_playbackPosIndex];
            PlaybackSegmentSlot prevSlot = _playbackPosIndex > 0 ? _playbackSegments[_playbackPosIndex - 1] : null;
            double exactStartSec = slot.StartCumulativeTicks * (double)_fixedDeltaTime + slot.StartCumulativePauseSec;
            activeSlot = slot;

            if (_loadingSegment)
            {
                displayState = GameState.LoadingLevel;
                lastSegmentSec = prevSlot != null ? (double?)prevSlot.SegmentDurationSec : null;
                totalAtLastSegmentSec = prevSlot != null ? (double?)prevSlot.EndCumulativeSec : null;

                if (_pendingStartLocalFrame <= 0)
                {
                    gameTimeSec = slot.StartCumulativeSec;
                    segmentSec = prevSlot != null ? prevSlot.SegmentDurationSec : 0d;
                }
                else if (slot.FrameCount > slot.PlayableFrameCount && _pendingStartLocalFrame >= slot.PlayableFrameCount)
                {
                    segmentSec = slot.SegmentDurationSec;
                    gameTimeSec = slot.EndCumulativeSec;
                    lastSegmentSec = slot.SegmentDurationSec;
                    totalAtLastSegmentSec = slot.EndCumulativeSec;
                }
                else
                {
                    // Frame index f is captured at PostSimulate after physics tick f + 1.
                    int elapsedTicks = slot.PlayableFrameCount > 0
                        ? Math.Min(_pendingStartLocalFrame + 1, slot.PlayableFrameCount)
                        : 0;
                    segmentSec = Math.Min(elapsedTicks * (double)_fixedDeltaTime, slot.SegmentDurationSec);
                    gameTimeSec = Math.Min(exactStartSec + segmentSec, slot.EndCumulativeSec);
                }
            }
            else
            {
                bool isInTransition = _inLevelTransition || (slot.FrameCount > slot.PlayableFrameCount && _localFrameInt >= slot.PlayableFrameCount);
                bool isFinalCompleted = _reachedPlaybackEnd && (_playbackPosIndex == _playbackSegments.Count - 1);

                if (isInTransition || isFinalCompleted)
                {
                    segmentSec = slot.SegmentDurationSec;
                    gameTimeSec = slot.EndCumulativeSec;
                    lastSegmentSec = slot.SegmentDurationSec;
                    totalAtLastSegmentSec = slot.EndCumulativeSec;
                    displayState = (_isPaused || _exitConfirmOpen) ? GameState.Paused : GameState.LoadingLevel;
                }
                else
                {
                    // Frame index f (0 .. PlayableFrameCount - 1) represents the post-simulation
                    // state after physics tick f + 1, matching HSRTimer's 1-based PlayableTicks.
                    int clampedFrame = _localFrameInt < 0 ? 0 : _localFrameInt;
                    int elapsedTicks = slot.PlayableFrameCount > 0
                        ? Math.Min(clampedFrame + 1, slot.PlayableFrameCount)
                        : 0;
                    segmentSec = Math.Min(elapsedTicks * (double)_fixedDeltaTime, slot.SegmentDurationSec);
                    gameTimeSec = Math.Min(exactStartSec + segmentSec, slot.EndCumulativeSec);
                    lastSegmentSec = prevSlot != null ? (double?)prevSlot.SegmentDurationSec : null;
                    totalAtLastSegmentSec = prevSlot != null ? (double?)prevSlot.EndCumulativeSec : null;
                    displayState = (_isPaused || _exitConfirmOpen) ? GameState.Paused : GameState.PlayingLevel;
                }
            }

            return true;
        }

        private HudDisplaySnapshot GetHudDisplaySnapshot()
        {
            double gameTimeSec, segmentSec;
            double? lastSegmentSec, totalAtLastSegmentSec;
            GameState displayState;
            PlaybackSegmentSlot activeSlot;
            if (!ComputeCurrentTiming(out gameTimeSec, out segmentSec, out lastSegmentSec, out totalAtLastSegmentSec, out displayState, out activeSlot))
                return null;

            _hudSnapshot.GameTimeSeconds = gameTimeSec;
            _hudSnapshot.RealTimeSeconds = null;
            _hudSnapshot.RealTimeAtLastSegmentSeconds = null;
            _hudSnapshot.SegmentSeconds = segmentSec;
            _hudSnapshot.TotalAtLastSegmentSeconds = totalAtLastSegmentSec;
            _hudSnapshot.LastSegmentSeconds = lastSegmentSec;
            _hudSnapshot.LastRunSeconds = null;
            _hudSnapshot.CurrentState = displayState;
            _hudSnapshot.WakeUpSeconds = ComputeWakeUpSeconds(activeSlot, displayState);
            _hudSnapshot.EnabledTags = _displayEnabledTags;
            _hudSnapshot.InvalidReasons = activeSlot.AccumulatedInvalidReasons;
            return _hudSnapshot;
        }

        private double? ComputeWakeUpSeconds(PlaybackSegmentSlot activeSlot, GameState displayState)
        {
            if (activeSlot == null || activeSlot.Manifest == null)
                return null;
            if (_loadingSegment || displayState == GameState.LoadingLevel)
                return null;

            bool isInTransition = _inLevelTransition || (activeSlot.FrameCount > activeSlot.PlayableFrameCount && _localFrameInt >= activeSlot.PlayableFrameCount);
            bool isFinalCompleted = _reachedPlaybackEnd && (_playbackPosIndex == _playbackSegments.Count - 1);
            if (isInTransition || isFinalCompleted)
                return null;

            List<WakeUpRecord> wakeUps = activeSlot.Manifest.wakeUps;
            if (wakeUps == null || wakeUps.Count == 0)
                return null;

            int clampedFrame = _localFrameInt < 0 ? 0 : _localFrameInt;
            bool onlyFirst = HSRTimer.ConfigService.Instance != null
                && HSRTimer.ConfigService.Instance.Settings != null
                && HSRTimer.ConfigService.Instance.Settings.OnlyRecordFirstWakeUpTime;

            WakeUpRecord selected = null;
            if (onlyFirst)
            {
                selected = wakeUps[0];
            }
            else
            {
                for (int i = wakeUps.Count - 1; i >= 0; i--)
                {
                    WakeUpRecord w = wakeUps[i];
                    if (w != null && w.startFrame <= clampedFrame)
                    {
                        selected = w;
                        break;
                    }
                }
            }

            if (selected == null || selected.wakeFrame < 0 || clampedFrame < selected.wakeFrame)
                return null;

            return selected.wakeTicks * (double)_fixedDeltaTime + selected.wakePauseMs / 1000.0;
        }

        private static string ResolveSegmentLabel(SegmentManifest seg, int index)
        {
            if (seg != null)
            {
                if (!string.IsNullOrEmpty(seg.displayName))
                    return seg.displayName;
                if (!string.IsNullOrEmpty(seg.machineLevelId))
                    return seg.machineLevelId;
            }
            return "Level " + (index + 1);
        }
    }
}
