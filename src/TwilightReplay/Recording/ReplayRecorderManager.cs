using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HSRTimer;
using Multiplayer;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Manages automatic singleplayer replay recording driven by <c>HSRTimer</c>
    /// lifecycle events and per-physics-step <c>NetScope</c> collection hooks (R3).
    /// </summary>
    public sealed class ReplayRecorderManager : MonoBehaviour
    {
        public static ReplayRecorderManager Instance { get; private set; }

        /// <summary>
        /// Fast static flag read by Harmony patches on <c>ReplayRecorder</c> and <c>NetScope</c>.
        /// True while recording either an active playable segment or post-pass transition frames.
        /// </summary>
        public static bool IsRecordingActive
        {
            get
            {
                ReplayRecorderManager inst = Instance;
                if (inst == null || ReplayPlaybackManager.IsPlaying)
                    return false;
                if (ConfigService.Instance == null || !ConfigService.Instance.Settings.RecordingEnabled)
                    return false;
                return inst._activeSegment != null || inst._lastCompletedSegment != null;
            }
        }

        private sealed class ActiveSegmentBuffer
        {
            public SegmentStartInfo StartInfo;
            public SegmentManifest Manifest;
            public SegmentPayload Payload;
            public readonly Dictionary<ulong, ScopeStateTrack> StateTrackMap = new Dictionary<ulong, ScopeStateTrack>();
            public readonly Dictionary<ulong, ScopeEventTrack> EventTrackMap = new Dictionary<ulong, ScopeEventTrack>();
            public readonly List<WakeUpRecord> WakeUps = new List<WakeUpRecord>();
            public ulong ActiveWakeStartTicks;
            public double ActiveWakeStartPause;
            public bool ActiveWakeTrackedByTimer;
            public ulong LastTimerWakeStartTicks;
            public double LastTimerWakeStartPause;
            public bool LastTimerWakeStartInit;
            public bool LastTimerHadWakeUp;
            public HumanState PrevHumanState;
            public bool PrevHumanStateInit;
            public bool IsMansionRunStart;
            public bool PbIsMansionRun;
            public int MansionPrefixEndLevel = -1;
            public bool WasIlPb;
            public bool WasMlPrefixPb;
        }

        private const int PerfWindowFrames = 300;

        private ActiveSegmentBuffer _activeSegment;
        private ActiveSegmentBuffer _lastCompletedSegment;
        private readonly List<ActiveSegmentBuffer> _completedSegments = new List<ActiveSegmentBuffer>();
        private ActiveSegmentBuffer _pendingTarget;
        private int _pendingFrameIndex = -1;
        private bool _pendingFrameIsTransition;
        private bool _subscribed;

        // Recording performance diagnostics (only populated when ReplayLog.IsDebugEnabled).
        private bool _perfStepPending;
        private long _perfWindowStartTs;
        private int _perfWindowFrames;
        private int _perfWindowTransitionFrames;
        private long _perfPostSimTicksSum;
        private long _perfPostSimTicksMax;
        private long _perfScopeStepTicks;
        private int _perfScopeStepCount;
        private long _perfScopeTicksSum;
        private long _perfScopeTicksMax;
        private int _perfScopeCountSum;
        private int _perfScopeCountMax;
        private long _perfScopeBytesWindow;
        private long _perfSegmentScopeBytes;
        private long _perfCamTicksSum;
        private long _perfCamTicksMax;
        private int _perfCamCalls;
        private int _perfGc0Start;
        private int _perfGc1Start;
        private int _perfGc2Start;

        public bool IsRecording
        {
            get { return _activeSegment != null && !ReplayPlaybackManager.IsPlaying; }
        }

        public bool IsInTransitionCapture
        {
            get { return _activeSegment == null && _lastCompletedSegment != null && !ReplayPlaybackManager.IsPlaying; }
        }

        public int ActiveSessionSegmentCount
        {
            get { return _completedSegments.Count + (_activeSegment != null ? 1 : 0); }
        }

        public int ActiveSegmentFrameCount
        {
            get
            {
                if (_activeSegment != null && _activeSegment.Payload != null)
                    return _activeSegment.Payload.PlayableFrameCount;
                return 0;
            }
        }

        public string ActiveLevelDisplayName
        {
            get
            {
                if (_activeSegment != null && _activeSegment.StartInfo != null)
                    return _activeSegment.StartInfo.DisplayName ?? "";
                return "";
            }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            Subscribe();
        }

        private void OnEnable()
        {
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            if (Instance == this)
                Instance = null;
        }

        private void Subscribe()
        {
            if (_subscribed)
                return;
            _subscribed = true;
            TimerCore.SegmentStarted += OnSegmentStarted;
            TimerCore.SegmentEnded += OnSegmentEnded;
            TimerCore.RunEnded += OnRunEnded;
            TimerCore.RetryStarted += OnRetryStarted;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _subscribed = false;
            TimerCore.SegmentStarted -= OnSegmentStarted;
            TimerCore.SegmentEnded -= OnSegmentEnded;
            TimerCore.RunEnded -= OnRunEnded;
            TimerCore.RetryStarted -= OnRetryStarted;
        }

        private static bool PassesRecordingGate()
        {
            if (ConfigService.Instance == null || !ConfigService.Instance.Settings.RecordingEnabled)
                return false;
            if (ReplayPlaybackManager.IsPlaying)
                return false;
            return NetGame.isLocal && !NetGame.isServer && !NetGame.isClient;
        }

        private void OnSegmentStarted(SegmentStartInfo info)
        {
            if (info == null)
                return;

            // Seal any inter-level transition frames belonging to the previous completed segment.
            SealTransitionCapture();

            bool canRecord = !info.IsEpilogue && info.IsLocal && PassesRecordingGate();
            if (!canRecord)
            {
                if (ReplayLog.IsDebugEnabled)
                {
                    string skipReason = info.IsEpilogue ? "epilogue"
                        : !info.IsLocal ? "non-local"
                        : ReplayPlaybackManager.IsPlaying ? "playback-active"
                        : (ConfigService.Instance == null || !ConfigService.Instance.Settings.RecordingEnabled) ? "recording-disabled"
                        : "gate-closed";
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Rec[SegmentSkip] level={0} name=\"{1}\" reason={2}",
                        info.LevelKey ?? "?", info.DisplayName ?? "", skipReason));
                }

                // Entering Credits epilogue or non-recordable state finalizes any completed campaign segments.
                if (info.IsEpilogue && _completedSegments.Count > 0)
                {
                    FinalizeAndEvaluateSavePolicy();
                }
                else
                {
                    _activeSegment = null;
                    _pendingTarget = null;
                    _pendingFrameIndex = -1;
                }
                return;
            }

            uint netHash = Game.currentLevel != null ? Game.currentLevel.netHash : 0u;
            var segManifest = new SegmentManifest
            {
                levelKey = info.LevelKey ?? "",
                machineLevelId = info.MachineLevelId ?? "",
                levelType = (int)info.LevelType,
                levelNumber = info.LevelNumber,
                workshopId = info.WorkshopId.ToString(),
                levelFolder = info.LevelFolder ?? "",
                displayName = info.DisplayName ?? "",
                levelNetHash = unchecked((long)netHash),
                isValid = true,
                invalidReasons = new string[0]
            };

            _activeSegment = new ActiveSegmentBuffer
            {
                StartInfo = info,
                Manifest = segManifest,
                Payload = new SegmentPayload(),
                IsMansionRunStart = info.IsMansionRunStart
            };
            RunState rs = TimerCore.State;
            ulong segStartTicks = rs != null ? rs.WakeUpMeasureStartTicks : 0UL;
            double segStartPause = rs != null ? rs.WakeUpMeasureStartPause : 0d;
            _activeSegment.WakeUps.Add(new WakeUpRecord
            {
                startFrame = 0,
                wakeFrame = -1
            });
            _activeSegment.ActiveWakeStartTicks = segStartTicks;
            _activeSegment.ActiveWakeStartPause = segStartPause;
            _activeSegment.ActiveWakeTrackedByTimer = (rs != null);
            if (rs != null)
            {
                _activeSegment.LastTimerWakeStartTicks = rs.WakeUpMeasureStartTicks;
                _activeSegment.LastTimerWakeStartPause = rs.WakeUpMeasureStartPause;
                _activeSegment.LastTimerWakeStartInit = true;
                _activeSegment.LastTimerHadWakeUp = rs.WakeUpTicks.HasValue;
            }
            _pendingTarget = null;
            _pendingFrameIndex = -1;
            _pendingFrameIsTransition = false;
            ResetPerfWindow(true);

            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Rec[SegmentStart] level={0} name=\"{1}\" type={2} num={3} mansionStart={4} cat={5} sessionSegs={6}",
                    segManifest.levelKey, segManifest.displayName, info.LevelType, info.LevelNumber,
                    info.IsMansionRunStart, info.CategoryKey ?? "Any", _completedSegments.Count + 1));
            }
        }

        private void OnSegmentEnded(SegmentEndInfo info)
        {
            if (info == null || _activeSegment == null)
                return;

            if (info.Retrying || !info.Completed)
            {
                FlushPerfWindow("segment-discarded", _activeSegment.Manifest.levelKey);
                if (ReplayLog.IsDebugEnabled)
                {
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Rec[SegmentDiscard] level={0} retrying={1} completed={2} frames={3}",
                        _activeSegment.Manifest.levelKey, info.Retrying, info.Completed,
                        _activeSegment.Payload.PlayableFrameCount));
                }

                // Discard unfinished active segment cleanly.
                _activeSegment = null;
                _pendingTarget = null;
                _pendingFrameIndex = -1;
                _pendingFrameIsTransition = false;
                ResetPerfWindow(true);
                return;
            }

            ActiveSegmentBuffer seg = _activeSegment;
            SegmentManifest m = seg.Manifest;
            m.levelKey = !string.IsNullOrEmpty(info.LevelKey) ? info.LevelKey : m.levelKey;
            m.machineLevelId = !string.IsNullOrEmpty(info.MachineLevelId) ? info.MachineLevelId : m.machineLevelId;
            m.levelType = (int)info.LevelType;
            m.levelNumber = info.LevelNumber;
            m.workshopId = info.WorkshopId.ToString();
            m.levelFolder = !string.IsNullOrEmpty(info.LevelFolder) ? info.LevelFolder : m.levelFolder;
            m.displayName = !string.IsNullOrEmpty(info.DisplayName) ? info.DisplayName : m.displayName;
            m.segmentDurationTicks = unchecked((long)info.SegmentDurationTicks);
            m.segmentDurationMs = info.SegmentDurationMs;
            m.cumulativeDurationMs = info.RunCumulativeMs;
            m.isValid = info.Valid;
            m.invalidReasons = ConvertInvalidReasons(info.InvalidReasons);

            if (info.Pb != null)
            {
                seg.WasIlPb = info.Pb.IsNewIlPb;
                seg.WasMlPrefixPb = info.Pb.IsNewMlPrefixPb;
                seg.PbIsMansionRun = info.Pb.IsMansionRun;
                seg.MansionPrefixEndLevel = info.Pb.MansionPrefixEndLevel;
            }

            m.playableFrameCount = seg.Payload.PlayableFrameCount;
            m.transitionFrameCount = 0;
            m.wakeUps = SegmentManifest.CloneWakeUps(seg.WakeUps);

            FlushPerfWindow("segment-end", m.levelKey);
            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Rec[SegmentEnd] level={0} dur={1} frames={2} wakeUps={3} valid={4} ilPb={5} mlPb={6} rawScope={7:F1}KB",
                    m.levelKey, TwrFormat.FormatDurationMs(m.segmentDurationMs), m.playableFrameCount,
                    m.wakeUps != null ? m.wakeUps.Count : 0, m.isValid, seg.WasIlPb, seg.WasMlPrefixPb,
                    _perfSegmentScopeBytes / 1024.0));
            }
            ResetPerfWindow(false);

            _completedSegments.Add(seg);
            _lastCompletedSegment = seg;
            _activeSegment = null;
            _pendingTarget = null;
            _pendingFrameIndex = -1;
            _pendingFrameIsTransition = false;
        }

        private void OnRetryStarted()
        {
            if (ReplayLog.IsDebugEnabled)
                ReplayLog.Debug("Rec[RetryStarted] completedSegs=" + _completedSegments.Count);

            // Discard unfinished active segment, stop transition capture, evaluate completed segments.
            _activeSegment = null;
            _pendingTarget = null;
            _pendingFrameIndex = -1;
            SealTransitionCapture();
            FinalizeAndEvaluateSavePolicy();
        }

        private void OnRunEnded(RunEndReason reason)
        {
            if (ReplayLog.IsDebugEnabled)
                ReplayLog.Debug("Rec[RunEnded] reason=" + reason + " completedSegs=" + _completedSegments.Count);

            // Discard unfinished active segment, stop transition capture, evaluate completed segments.
            _activeSegment = null;
            _pendingTarget = null;
            _pendingFrameIndex = -1;
            SealTransitionCapture();
            FinalizeAndEvaluateSavePolicy();
        }

        /// <summary>
        /// Tracks per-spawn wake-up intervals within the active playable segment so
        /// playback can faithfully drive HSRTimer's Wake Up Time HUD row (R6.8).
        /// Follows <see cref="RunState.WakeUpTicks"/> as the authoritative source
        /// whenever HSRTimer is tracking the active measurement so recorded
        /// <c>wakeFrame</c> and <c>wakeTicks</c> match live HUD display 1:1.
        /// </summary>
        private static void UpdateWakeUpTracking(ActiveSegmentBuffer seg, Human human, int frameIndex)
        {
            if (seg == null)
                return;

            RunState rs = TimerCore.State;
            bool onlyFirst = HSRTimer.ConfigService.Instance != null
                && HSRTimer.ConfigService.Instance.Settings != null
                && HSRTimer.ConfigService.Instance.Settings.OnlyRecordFirstWakeUpTime;

            bool timerRestarted = false;
            if (rs != null)
            {
                bool hasWakeNow = rs.WakeUpTicks.HasValue;
                if (!seg.LastTimerWakeStartInit)
                {
                    seg.LastTimerWakeStartTicks = rs.WakeUpMeasureStartTicks;
                    seg.LastTimerWakeStartPause = rs.WakeUpMeasureStartPause;
                    seg.LastTimerWakeStartInit = true;
                }
                else if (rs.WakeUpMeasureStartTicks != seg.LastTimerWakeStartTicks ||
                         rs.WakeUpMeasureStartPause != seg.LastTimerWakeStartPause ||
                         (seg.LastTimerHadWakeUp && !hasWakeNow))
                {
                    seg.LastTimerWakeStartTicks = rs.WakeUpMeasureStartTicks;
                    seg.LastTimerWakeStartPause = rs.WakeUpMeasureStartPause;
                    timerRestarted = true;
                }
                seg.LastTimerHadWakeUp = hasWakeNow;
            }

            bool respawnEdge = false;
            if (human != null)
            {
                if (!seg.PrevHumanStateInit)
                {
                    seg.PrevHumanState = human.state;
                    seg.PrevHumanStateInit = true;
                }
                else
                {
                    if (human.state == HumanState.Spawning && seg.PrevHumanState != HumanState.Spawning)
                        respawnEdge = true;
                    seg.PrevHumanState = human.state;
                }
            }

            if (timerRestarted && rs != null)
            {
                WakeUpRecord last = seg.WakeUps.Count > 0 ? seg.WakeUps[seg.WakeUps.Count - 1] : null;
                if (last == null || last.wakeFrame >= 0)
                {
                    seg.WakeUps.Add(new WakeUpRecord
                    {
                        startFrame = frameIndex,
                        wakeFrame = -1
                    });
                }
                // If an unfinished measurement is already open (wakeFrame < 0), keep its
                // original startFrame so playback continues clearing Wake Up Time across
                // back-to-back respawns/reloads, while updating ActiveWakeStartTicks below.
                seg.ActiveWakeStartTicks = rs.WakeUpMeasureStartTicks;
                seg.ActiveWakeStartPause = rs.WakeUpMeasureStartPause;
                seg.ActiveWakeTrackedByTimer = true;
            }
            else if (respawnEdge && (rs == null || onlyFirst))
            {
                // Fallback respawn tracking when HSRTimer has OnlyRecordFirstWakeUpTime enabled
                // (so viewers with respawn-aware Wake Up Time enabled still get per-respawn records).
                // Never disturb an unfinished timer-tracked measurement (e.g. initial wake-up).
                WakeUpRecord last = seg.WakeUps.Count > 0 ? seg.WakeUps[seg.WakeUps.Count - 1] : null;
                if (last == null || last.wakeFrame >= 0 || !seg.ActiveWakeTrackedByTimer)
                {
                    if (last == null || last.wakeFrame >= 0)
                    {
                        seg.WakeUps.Add(new WakeUpRecord
                        {
                            startFrame = frameIndex,
                            wakeFrame = -1
                        });
                    }
                    seg.ActiveWakeStartTicks = rs != null ? rs.PlayableTicks : (ulong)frameIndex;
                    seg.ActiveWakeStartPause = rs != null ? rs.PauseAccum : 0d;
                    seg.ActiveWakeTrackedByTimer = false;
                }
            }

            if (seg.WakeUps.Count == 0)
                return;

            WakeUpRecord current = seg.WakeUps[seg.WakeUps.Count - 1];
            if (current.wakeFrame >= 0)
                return;

            if (seg.ActiveWakeTrackedByTimer && rs != null)
            {
                if (!rs.WakeUpTicks.HasValue || rs.WakeUpMeasureStartTicks != seg.ActiveWakeStartTicks)
                    return;

                current.wakeFrame = frameIndex;
                current.wakeTicks = unchecked((long)rs.WakeUpTicks.Value);
                current.wakePauseMs = (long)Math.Round(rs.WakeUpPause * 1000.0);
                return;
            }

            if (human == null)
                return;

            if (human.state == HumanState.Spawning ||
                human.state == HumanState.Unconscious ||
                human.state == HumanState.Dead)
                return;

            current.wakeFrame = frameIndex;
            if (rs != null)
            {
                ulong dtTicks = rs.PlayableTicks >= seg.ActiveWakeStartTicks
                    ? rs.PlayableTicks - seg.ActiveWakeStartTicks
                    : 0UL;
                double dtPause = rs.PauseAccum >= seg.ActiveWakeStartPause
                    ? rs.PauseAccum - seg.ActiveWakeStartPause
                    : 0d;
                current.wakeTicks = unchecked((long)dtTicks);
                current.wakePauseMs = (long)Math.Round(dtPause * 1000.0);
            }
            else
            {
                long startFrame = unchecked((long)seg.ActiveWakeStartTicks);
                current.wakeTicks = Math.Max(0L, frameIndex - startFrame + 1L);
                current.wakePauseMs = 0L;
            }
        }

        /// <summary>
        /// Called from Harmony prefix on <c>ReplayRecorder.PostSimulate</c> at the start of
        /// each physics step, immediately before <c>NetScope.Collect()</c> runs for all scopes.
        /// </summary>
        public void OnPostSimulateBegin()
        {
            _pendingTarget = null;
            _pendingFrameIndex = -1;

            if (!PassesRecordingGate())
                return;

            Game game = Game.instance;
            if (game == null || game.state == GameState.Paused)
                return;

            ActiveSegmentBuffer target;
            bool isTransition;
            if (_activeSegment != null)
            {
                if (game.state != GameState.PlayingLevel)
                    return;
                target = _activeSegment;
                isTransition = false;
            }
            else if (_lastCompletedSegment != null)
            {
                target = _lastCompletedSegment;
                isTransition = true;
            }
            else
            {
                return;
            }

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = 0L;
            if (debug)
            {
                CommitPendingPerfStep();
                if (_perfWindowFrames >= PerfWindowFrames)
                    FlushPerfWindow("window", target.Manifest.levelKey);
                if (_perfWindowStartTs == 0L)
                    InitPerfWindowStart();
                tStart = Stopwatch.GetTimestamp();
            }

            Human human = Human.Localplayer;
            var frame = new ReplayFrame
            {
                FrameIndex = target.Payload.Frames.Count,
                Pose = RagdollPoseUtil.CapturePose(human),
                UnderwaterState = RagdollPoseUtil.CaptureUnderwaterState(human),
                Camera = CaptureCamera(human),
                Input = InputCaptureUtil.CaptureInput(human)
            };

            target.Payload.Frames.Add(frame);
            if (isTransition)
            {
                target.Payload.TransitionFrameCount++;
                target.Manifest.transitionFrameCount = target.Payload.TransitionFrameCount;
            }
            else
            {
                UpdateWakeUpTracking(target, human, frame.FrameIndex);
                target.Payload.PlayableFrameCount++;
                target.Manifest.playableFrameCount = target.Payload.PlayableFrameCount;
            }

            _pendingTarget = target;
            _pendingFrameIndex = frame.FrameIndex;
            _pendingFrameIsTransition = isTransition;

            if (debug)
            {
                long elapsed = Stopwatch.GetTimestamp() - tStart;
                _perfPostSimTicksSum += elapsed;
                if (elapsed > _perfPostSimTicksMax)
                    _perfPostSimTicksMax = elapsed;
                _perfWindowFrames++;
                if (isTransition)
                    _perfWindowTransitionFrames++;
                _perfStepPending = true;
                _perfScopeStepTicks = 0L;
                _perfScopeStepCount = 0;
            }
        }

        /// <summary>
        /// Called from Harmony prefix on <c>ReplayRecorder.SubmitFrame</c> for each
        /// <see cref="NetScope"/> collected during the current physics step.
        /// Deduplicates unchanged Scene/Dynamic states into run-length tracks and omits
        /// redundant <c>NetPlayer</c> state streams (Pose + UnderwaterState replaces them).
        /// </summary>
        public void OnScopeCollected(NetScope scope, NetStream full, NetStream events)
        {
            if (_pendingTarget == null || _pendingFrameIndex < 0 || scope == null || !IsRecordingActive)
                return;

            ScopeKind kind = ClassifyScope(scope);

            // During inter-level transition capture, keep only NetPlayer events to stay lightweight.
            if (_pendingFrameIsTransition && kind != ScopeKind.Player)
                return;

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            uint netId = scope.netId;
            ulong mapKey = ((ulong)(byte)kind << 32) | netId;
            int copiedBytes = 0;

            // State stream: Scene and Dynamic only (Player transforms use Pose + UnderwaterState).
            if (kind != ScopeKind.Player && full != null && full.position > 0)
            {
                ScopeStateTrack stateTrack;
                if (!_pendingTarget.StateTrackMap.TryGetValue(mapKey, out stateTrack))
                {
                    stateTrack = new ScopeStateTrack
                    {
                        Kind = kind,
                        OriginalNetId = netId
                    };
                    _pendingTarget.StateTrackMap[mapKey] = stateTrack;
                    _pendingTarget.Payload.ScopeTracks.Add(stateTrack);
                }

                int usedBytes = full.UseBuffedSize();
                byte[] srcBuf = full.GetOriginalBuffer();
                List<ScopeStateRun> runs = stateTrack.Runs;
                ScopeStateRun lastRun = runs.Count > 0 ? runs[runs.Count - 1] : null;

                if (lastRun != null &&
                    lastRun.StartFrame + lastRun.HoldFrames + 1 == _pendingFrameIndex &&
                    lastRun.StateBitLength == full.position &&
                    BytesEqual(srcBuf, usedBytes, full.position, lastRun.StateBytes))
                {
                    lastRun.HoldFrames++;
                }
                else
                {
                    byte[] copy = full.ToArray();
                    byte lastMask = GetLastByteMask(full.position);
                    if (copy.Length > 0 && lastMask != 0xFF)
                        copy[copy.Length - 1] &= lastMask;
                    runs.Add(new ScopeStateRun
                    {
                        StartFrame = _pendingFrameIndex,
                        HoldFrames = 0,
                        StateBitLength = full.position,
                        StateBytes = copy
                    });
                    copiedBytes += copy.Length;
                }
            }

            // Event stream: all ScopeKinds (Player, Scene, Dynamic).
            if (events != null && events.position > 0)
            {
                ScopeEventTrack eventTrack;
                if (!_pendingTarget.EventTrackMap.TryGetValue(mapKey, out eventTrack))
                {
                    eventTrack = new ScopeEventTrack
                    {
                        Kind = kind,
                        OriginalNetId = netId
                    };
                    _pendingTarget.EventTrackMap[mapKey] = eventTrack;
                    _pendingTarget.Payload.EventTracks.Add(eventTrack);
                }

                byte[] copy = events.ToArray();
                byte lastMask = GetLastByteMask(events.position);
                if (copy.Length > 0 && lastMask != 0xFF)
                    copy[copy.Length - 1] &= lastMask;
                eventTrack.Events.Add(new ScopeEventRecord
                {
                    FrameIndex = _pendingFrameIndex,
                    EventBitLength = events.position,
                    EventBytes = copy
                });
                copiedBytes += copy.Length;
            }

            if (debug)
            {
                _perfScopeStepTicks += (Stopwatch.GetTimestamp() - tStart);
                _perfScopeStepCount++;
                _perfScopeBytesWindow += copiedBytes;
                _perfSegmentScopeBytes += copiedBytes;
            }
        }

        private static byte GetLastByteMask(int bitLength)
        {
            int rem = bitLength & 7;
            return rem == 0 ? (byte)0xFF : (byte)(0xFF << (8 - rem));
        }

        private static bool BytesEqual(byte[] src, int usedBytes, int bitLength, byte[] existing)
        {
            if (src == null || existing == null || existing.Length != usedBytes)
                return false;
            if (usedBytes == 0)
                return true;

            int lastIdx = usedBytes - 1;
            for (int i = 0; i < lastIdx; i++)
            {
                if (src[i] != existing[i])
                    return false;
            }

            byte lastMask = GetLastByteMask(bitLength);
            return (src[lastIdx] & lastMask) == (existing[lastIdx] & lastMask);
        }

        /// <summary>
        /// Called from Harmony postfix on <c>CameraController3.LateUpdate</c> so the
        /// latest recorded frame reflects the final smoothed camera transform.
        /// </summary>
        public void OnCameraLateUpdate(CameraController3 camController)
        {
            if (camController == null || !IsRecordingActive)
                return;

            ActiveSegmentBuffer target = _activeSegment ?? _lastCompletedSegment;
            if (target == null || target.Payload == null || target.Payload.Frames.Count == 0)
                return;

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            ReplayFrame latest = target.Payload.Frames[target.Payload.Frames.Count - 1];
            latest.Camera = CaptureCameraFromController(camController);

            if (debug)
            {
                long elapsed = Stopwatch.GetTimestamp() - tStart;
                _perfCamTicksSum += elapsed;
                if (elapsed > _perfCamTicksMax)
                    _perfCamTicksMax = elapsed;
                _perfCamCalls++;
            }
        }

        private void SealTransitionCapture()
        {
            if (_lastCompletedSegment != null)
            {
                _lastCompletedSegment.Manifest.transitionFrameCount = _lastCompletedSegment.Payload.TransitionFrameCount;
                FlushPerfWindow("transition-seal", _lastCompletedSegment.Manifest.levelKey);
                if (ReplayLog.IsDebugEnabled && _lastCompletedSegment.Payload.TransitionFrameCount > 0)
                {
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Rec[TransitionSeal] level={0} transitionFrames={1}",
                        _lastCompletedSegment.Manifest.levelKey, _lastCompletedSegment.Payload.TransitionFrameCount));
                }
                _lastCompletedSegment = null;
            }
        }

        private void FinalizeAndEvaluateSavePolicy()
        {
            if (_completedSegments.Count == 0)
            {
                ClearSession();
                return;
            }

            SavePolicy policy = ConfigService.Instance != null
                ? ConfigService.Instance.Settings.SavePolicy
                : SavePolicy.SaveOnPb;

            List<ActiveSegmentBuffer> toSave = SelectSegmentsToSave(_completedSegments, policy);
            if (ReplayLog.IsDebugEnabled)
            {
                ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                    "Rec[SavePolicy] policy={0} completed={1} selected={2}",
                    policy, _completedSegments.Count, toSave != null ? toSave.Count : 0));
            }
            if (toSave == null || toSave.Count == 0)
            {
                ClearSession();
                return;
            }

            try
            {
                SaveSegments(toSave);
            }
            catch (Exception ex)
            {
                ReplayLog.Error("TwilightReplay: failed to finalize replay recording: " + ex.Message);
            }
            finally
            {
                ClearSession();
            }
        }

        private static List<ActiveSegmentBuffer> SelectSegmentsToSave(List<ActiveSegmentBuffer> completed, SavePolicy policy)
        {
            if (policy == SavePolicy.SaveOnAnyPass)
            {
                return new List<ActiveSegmentBuffer>(completed);
            }

            // SaveOnPb: evaluate the longest valid prefix from segment 0 (R3.2).
            var validPrefix = new List<ActiveSegmentBuffer>(completed.Count);
            bool hasPb = false;
            for (int i = 0; i < completed.Count; i++)
            {
                ActiveSegmentBuffer seg = completed[i];
                if (!seg.Manifest.isValid)
                    break;

                validPrefix.Add(seg);
                if (seg.WasIlPb || seg.WasMlPrefixPb)
                    hasPb = true;
            }

            if (validPrefix.Count == 0 || !hasPb)
                return null;

            return validPrefix;
        }

        private void SaveSegments(List<ActiveSegmentBuffer> toSave)
        {
            int count = toSave.Count;
            var manifestSegments = new List<SegmentManifest>(count);
            var payloads = new List<SegmentPayload>(count);

            bool allValid = true;
            var distinctReasons = new List<string>();
            var seenReasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool isMansionRun = false;
            int maxMansionEndLevel = -1;
            long totalTicks = 0L;
            long sumDurationMs = 0L;

            for (int i = 0; i < count; i++)
            {
                ActiveSegmentBuffer seg = toSave[i];
                SegmentPayload payload = seg.Payload;
                SegmentManifest m = seg.Manifest.Clone();

                // Trim trailing transition frames from the final saved segment (R3.3).
                if (i == count - 1 && payload.TransitionFrameCount > 0)
                {
                    payload.TrimToFrameCount(payload.PlayableFrameCount);
                }

                m.playableFrameCount = payload.PlayableFrameCount;
                m.transitionFrameCount = payload.TransitionFrameCount;

                if (!m.isValid)
                {
                    allValid = false;
                    if (m.invalidReasons != null)
                    {
                        for (int r = 0; r < m.invalidReasons.Length; r++)
                        {
                            string reason = m.invalidReasons[r];
                            if (!string.IsNullOrEmpty(reason) && seenReasons.Add(reason))
                                distinctReasons.Add(reason);
                        }
                    }
                }

                if (i == 0 && (seg.IsMansionRunStart || seg.PbIsMansionRun))
                    isMansionRun = true;
                else if (seg.PbIsMansionRun && i == 0)
                    isMansionRun = true;

                if (seg.MansionPrefixEndLevel > maxMansionEndLevel)
                    maxMansionEndLevel = seg.MansionPrefixEndLevel;

                totalTicks += m.segmentDurationTicks;
                sumDurationMs += m.segmentDurationMs;

                manifestSegments.Add(m);
                payloads.Add(payload);
            }

            SegmentStartInfo firstStart = toSave[0].StartInfo;
            SegmentManifest lastManifest = manifestSegments[count - 1];
            long totalDurationMs = (isMansionRun && lastManifest.cumulativeDurationMs > 0)
                ? lastManifest.cumulativeDurationMs
                : sumDurationMs;

            string categoryKey = firstStart != null && !string.IsNullOrEmpty(firstStart.CategoryKey)
                ? firstStart.CategoryKey
                : "Any";
            string[] enabledTags = firstStart != null && firstStart.EnabledTags != null
                ? SegmentManifest.CloneStrings(firstStart.EnabledTags)
                : new string[0];

            var manifest = new ReplayManifest
            {
                formatVersion = TwrFormat.FormatVersion,
                pluginVersion = PluginInfo.PLUGIN_VERSION,
                hsrTimerVersion = ResolveHsrTimerVersion(),
                replayId = Guid.NewGuid().ToString("N"),
                createdUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                playerName = ConfigService.Instance != null
                    ? ConfigService.Instance.Settings.ResolvePlayerName()
                    : "Player",
                categoryKey = categoryKey,
                enabledTags = enabledTags,
                isValid = allValid,
                invalidReasons = allValid ? new string[0] : distinctReasons.ToArray(),
                isMansionRun = isMansionRun,
                maxMansionEndLevel = isMansionRun ? maxMansionEndLevel : -1,
                totalPlayableTicks = totalTicks,
                totalDurationMs = totalDurationMs,
                fixedDeltaTime = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : (1f / 60f),
                segments = manifestSegments
            };

            string dir = ConfigService.Instance.ResolveReplaysDirectory();
            string fileName = TwrFormat.GenerateFileName(manifest, dir);
            string path = System.IO.Path.Combine(dir, fileName);

            string err;
            if (!TwrFormat.Write(path, manifest, payloads, out err))
            {
                ReplayLog.Error("TwilightReplay: failed to write replay '" + fileName + "': " + err);
                return;
            }

            ReplayLog.Info("TwilightReplay: saved replay '" + fileName + "' (" +
                           count + " segment(s), " +
                           TwrFormat.FormatDurationMs(totalDurationMs) +
                           (allValid ? "" : ", INVALID") + ").");

            if (ReplayLibrary.Instance != null)
                ReplayLibrary.Instance.NotifySaved(path, manifest);
        }

        private void ClearSession()
        {
            _activeSegment = null;
            _lastCompletedSegment = null;
            _completedSegments.Clear();
            _pendingTarget = null;
            _pendingFrameIndex = -1;
            _pendingFrameIsTransition = false;
            ResetPerfWindow(true);
        }

        private void InitPerfWindowStart()
        {
            _perfWindowStartTs = Stopwatch.GetTimestamp();
            _perfGc0Start = GC.CollectionCount(0);
            _perfGc1Start = GC.CollectionCount(1);
            _perfGc2Start = GC.CollectionCount(2);
        }

        private void ResetPerfWindow(bool resetSegmentTotals)
        {
            _perfStepPending = false;
            _perfWindowStartTs = 0L;
            _perfWindowFrames = 0;
            _perfWindowTransitionFrames = 0;
            _perfPostSimTicksSum = 0L;
            _perfPostSimTicksMax = 0L;
            _perfScopeStepTicks = 0L;
            _perfScopeStepCount = 0;
            _perfScopeTicksSum = 0L;
            _perfScopeTicksMax = 0L;
            _perfScopeCountSum = 0;
            _perfScopeCountMax = 0;
            _perfScopeBytesWindow = 0L;
            _perfCamTicksSum = 0L;
            _perfCamTicksMax = 0L;
            _perfCamCalls = 0;
            if (resetSegmentTotals)
                _perfSegmentScopeBytes = 0L;
        }

        private void CommitPendingPerfStep()
        {
            if (!_perfStepPending)
                return;
            _perfStepPending = false;
            _perfScopeTicksSum += _perfScopeStepTicks;
            if (_perfScopeStepTicks > _perfScopeTicksMax)
                _perfScopeTicksMax = _perfScopeStepTicks;
            _perfScopeCountSum += _perfScopeStepCount;
            if (_perfScopeStepCount > _perfScopeCountMax)
                _perfScopeCountMax = _perfScopeStepCount;
        }

        private void FlushPerfWindow(string reason, string levelKey)
        {
            CommitPendingPerfStep();
            if (!ReplayLog.IsDebugEnabled || _perfWindowFrames <= 0)
            {
                ResetPerfWindow(false);
                return;
            }

            long nowTs = Stopwatch.GetTimestamp();
            double wallSec = _perfWindowStartTs > 0L ? (ReplayLog.TicksToMs(nowTs - _perfWindowStartTs) / 1000.0) : 0.0;
            double hz = wallSec > 0.001 ? (_perfWindowFrames / wallSec) : 0.0;
            double postAvgMs = ReplayLog.TicksToMs(_perfPostSimTicksSum) / _perfWindowFrames;
            double postMaxMs = ReplayLog.TicksToMs(_perfPostSimTicksMax);
            double scopeAvgMs = ReplayLog.TicksToMs(_perfScopeTicksSum) / _perfWindowFrames;
            double scopeMaxMs = ReplayLog.TicksToMs(_perfScopeTicksMax);
            double avgScopes = (double)_perfScopeCountSum / _perfWindowFrames;
            double bytesPerFrame = (double)_perfScopeBytesWindow / _perfWindowFrames;
            double camAvgMs = _perfCamCalls > 0 ? (ReplayLog.TicksToMs(_perfCamTicksSum) / _perfCamCalls) : 0.0;
            double camMaxMs = ReplayLog.TicksToMs(_perfCamTicksMax);
            int gc0 = GC.CollectionCount(0) - _perfGc0Start;
            int gc1 = GC.CollectionCount(1) - _perfGc1Start;
            int gc2 = GC.CollectionCount(2) - _perfGc2Start;
            double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);

            ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                "Perf[Record:{0}] level={1} frames={2}(tr={3}) {4:F1}Hz | postSim={5:F3}/{6:F3}ms scope={7:F3}/{8:F3}ms cam={9:F3}/{10:F3}ms | scopes={11:F1}/f(max {12}) bytes={13:F0}B/f({14:F1}KB win, {15:F1}KB seg) | gc={16}/{17}/{18} heap={19:F1}MB",
                reason, levelKey ?? "?", _perfWindowFrames, _perfWindowTransitionFrames, hz,
                postAvgMs, postMaxMs, scopeAvgMs, scopeMaxMs, camAvgMs, camMaxMs,
                avgScopes, _perfScopeCountMax, bytesPerFrame,
                _perfScopeBytesWindow / 1024.0, _perfSegmentScopeBytes / 1024.0,
                gc0, gc1, gc2, heapMb));

            ResetPerfWindow(false);
        }

        private static ScopeKind ClassifyScope(NetScope scope)
        {
            if (scope is NetPlayer)
                return ScopeKind.Player;
            if (scope.netId >= 8u && scope.netId < 288u)
                return ScopeKind.Dynamic;
            return ScopeKind.Scene;
        }

        private static RunnerCameraSnapshot CaptureCamera(Human human)
        {
            if (human == null || human.player == null || human.player.cameraController == null)
                return null;
            return CaptureCameraFromController(human.player.cameraController);
        }

        private static RunnerCameraSnapshot CaptureCameraFromController(CameraController3 cam)
        {
            if (cam == null)
                return null;

            float fov = cam.gameCam != null ? cam.gameCam.fieldOfView : 70f;
            return new RunnerCameraSnapshot
            {
                Position = cam.transform.position,
                Rotation = cam.transform.rotation,
                FieldOfView = fov,
                CameraMode = (byte)cam.mode,
                Offset = cam.offset
            };
        }

        private static string[] ConvertInvalidReasons(InvalidReason[] reasons)
        {
            if (reasons == null || reasons.Length == 0)
                return new string[0];

            var list = new List<string>(reasons.Length);
            for (int i = 0; i < reasons.Length; i++)
            {
                list.Add(reasons[i].ToString());
            }
            return list.ToArray();
        }

        private static string ResolveHsrTimerVersion()
        {
            try
            {
                Version v = typeof(TimerCore).Assembly.GetName().Version;
                if (v != null)
                    return v.ToString();
            }
            catch
            {
                // Ignore version lookup failure.
            }
            return "";
        }
    }
}
