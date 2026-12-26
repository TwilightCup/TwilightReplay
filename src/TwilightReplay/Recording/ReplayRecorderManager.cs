using System;
using System.Collections.Generic;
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
            public bool IsMansionRunStart;
            public bool PbIsMansionRun;
            public int MansionPrefixEndLevel = -1;
        }

        private ActiveSegmentBuffer _activeSegment;
        private ActiveSegmentBuffer _lastCompletedSegment;
        private readonly List<ActiveSegmentBuffer> _completedSegments = new List<ActiveSegmentBuffer>();
        private ReplayFrame _pendingFrame;
        private bool _pendingFrameIsTransition;
        private bool _subscribed;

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
                // Entering Credits epilogue or non-recordable state finalizes any completed campaign segments.
                if (info.IsEpilogue && _completedSegments.Count > 0)
                {
                    FinalizeAndEvaluateSavePolicy();
                }
                else
                {
                    _activeSegment = null;
                    _pendingFrame = null;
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
            _pendingFrame = null;
            _pendingFrameIsTransition = false;
        }

        private void OnSegmentEnded(SegmentEndInfo info)
        {
            if (info == null || _activeSegment == null)
                return;

            if (info.Retrying || !info.Completed)
            {
                // Discard unfinished active segment cleanly.
                _activeSegment = null;
                _pendingFrame = null;
                _pendingFrameIsTransition = false;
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
                m.wasIlPb = info.Pb.IsNewIlPb;
                m.wasMlPrefixPb = info.Pb.IsNewMlPrefixPb;
                seg.PbIsMansionRun = info.Pb.IsMansionRun;
                seg.MansionPrefixEndLevel = info.Pb.MansionPrefixEndLevel;
            }

            m.playableFrameCount = seg.Payload.PlayableFrameCount;
            m.transitionFrameCount = 0;

            _completedSegments.Add(seg);
            _lastCompletedSegment = seg;
            _activeSegment = null;
            _pendingFrame = null;
            _pendingFrameIsTransition = false;
        }

        private void OnRetryStarted()
        {
            // Discard unfinished active segment, stop transition capture, evaluate completed segments.
            _activeSegment = null;
            _pendingFrame = null;
            SealTransitionCapture();
            FinalizeAndEvaluateSavePolicy();
        }

        private void OnRunEnded(RunEndReason reason)
        {
            // Discard unfinished active segment, stop transition capture, evaluate completed segments.
            _activeSegment = null;
            _pendingFrame = null;
            SealTransitionCapture();
            FinalizeAndEvaluateSavePolicy();
        }

        /// <summary>
        /// Called from Harmony prefix on <c>ReplayRecorder.PostSimulate</c> at the start of
        /// each physics step, immediately before <c>NetScope.Collect()</c> runs for all scopes.
        /// </summary>
        public void OnPostSimulateBegin()
        {
            _pendingFrame = null;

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

            Human human = Human.Localplayer;
            var frame = new ReplayFrame
            {
                FrameIndex = target.Payload.Frames.Count,
                Pose = RagdollPoseUtil.CapturePose(human),
                Camera = CaptureCamera(human),
                Input = InputCaptureUtil.CaptureInput(human),
                Scopes = new List<ScopeFrameData>(8)
            };

            target.Payload.Frames.Add(frame);
            if (isTransition)
            {
                target.Payload.TransitionFrameCount++;
                target.Manifest.transitionFrameCount = target.Payload.TransitionFrameCount;
            }
            else
            {
                target.Payload.PlayableFrameCount++;
                target.Manifest.playableFrameCount = target.Payload.PlayableFrameCount;
            }

            _pendingFrame = frame;
            _pendingFrameIsTransition = isTransition;
        }

        /// <summary>
        /// Called from Harmony prefix on <c>ReplayRecorder.SubmitFrame</c> for each
        /// <see cref="NetScope"/> collected during the current physics step.
        /// Copies raw bytes immediately because <c>NetStream</c> instances are pooled.
        /// </summary>
        public void OnScopeCollected(NetScope scope, NetStream full, NetStream events)
        {
            if (_pendingFrame == null || scope == null || !IsRecordingActive)
                return;

            ScopeKind kind = ClassifyScope(scope);

            // During inter-level transition capture, keep only NetPlayer scope data to stay lightweight.
            if (_pendingFrameIsTransition && kind != ScopeKind.Player)
                return;

            var sc = new ScopeFrameData
            {
                Kind = kind,
                OriginalNetId = scope.netId
            };

            if (full != null && full.position > 0)
            {
                sc.StateBitLength = full.position;
                sc.StateBytes = full.ToArray();
            }

            if (events != null && events.position > 0)
            {
                sc.EventBitLength = events.position;
                sc.EventBytes = events.ToArray();
            }

            _pendingFrame.Scopes.Add(sc);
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

            ReplayFrame latest = target.Payload.Frames[target.Payload.Frames.Count - 1];
            latest.Camera = CaptureCameraFromController(camController);
        }

        private void SealTransitionCapture()
        {
            if (_lastCompletedSegment != null)
            {
                _lastCompletedSegment.Manifest.transitionFrameCount = _lastCompletedSegment.Payload.TransitionFrameCount;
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
                : SavePolicy.SaveOnAnyPass;

            List<ActiveSegmentBuffer> toSave = SelectSegmentsToSave(_completedSegments, policy);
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
                if (seg.Manifest.wasIlPb || seg.Manifest.wasMlPrefixPb)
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
                    int keepCount = payload.PlayableFrameCount;
                    if (keepCount < 0) keepCount = 0;
                    if (keepCount < payload.Frames.Count)
                        payload.Frames.RemoveRange(keepCount, payload.Frames.Count - keepCount);
                    payload.TransitionFrameCount = 0;
                    payload.PlayableFrameCount = payload.Frames.Count;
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
                ReplayLibrary.Instance.NotifySaved();
        }

        private void ClearSession()
        {
            _activeSegment = null;
            _lastCompletedSegment = null;
            _completedSegments.Clear();
            _pendingFrame = null;
            _pendingFrameIsTransition = false;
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
