using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RobotModule;
using UnityEngine;

namespace PavilionLab
{
    public enum LabView { Manual, Map, Explore, Query }
    public enum ExplorerPhase { Idle, Driving, Paused, Complete, Blocked }

    /// <summary>
    /// Orchestrates the online semantic stage: map growth, frontier planning, CLIP
    /// retrieval and the HUD. It only passes observed frames to ObservedSemanticMap.
    /// </summary>
    public sealed class PavilionSemanticLab : MonoBehaviour
    {
        private const float ConsoleWidth = 415f;
        private const float LowCosine = 0.18f;
        private const float HighCosine = 0.28f;
        private const float MatchCosine = 0.23f;
        private const int MaxTopK = 7;

        private static readonly Color Accent = new Color(0.40f, 0.92f, 0.86f, 1f);
        private static readonly Color AccentWarm = new Color(1f, 0.76f, 0.34f, 1f);
        private static readonly Color Ink = new Color32(10, 18, 29, 255);
        private static readonly Color InkPanel = new Color32(17, 28, 43, 255);
        private static readonly Color InkCard = new Color32(22, 36, 54, 255);
        private static readonly Color InkCardHover = new Color32(32, 52, 72, 255);
        private static readonly Color InkLine = new Color32(43, 68, 88, 255);
        private static readonly Color TextMain = new Color32(236, 245, 253, 255);
        private static readonly Color TextDim = new Color32(158, 181, 199, 255);
        private static readonly Color TextMuted = new Color32(104, 131, 153, 255);
        private static readonly Color Good = new Color32(111, 235, 185, 255);
        private static readonly Color Warn = new Color32(255, 183, 104, 255);
        private static readonly Color Bad = new Color32(255, 119, 126, 255);
        private static readonly Color ButtonBg = new Color32(28, 46, 64, 255);

        private static readonly string[] PresetQueries = { "chair", "椅子", "table", "展台", "exhibition stand", "座位" };
        private readonly List<string> explorerLog = new();
        private readonly List<QueryHit> queryHits = new();
        private readonly Dictionary<ushort, float> displaySimilarities = new();
        private readonly HashSet<int> avoidedGoals = new();
        private readonly float[] noVectors = Array.Empty<float>();

        private PavilionDemo demo;
        private RobotPlatform robot;
        private Camera mapCamera;
        private MapVisualizer visual;
        private Vector3 startPosition;
        private Quaternion startRotation;
        private float stableProgressPositionTime;
        private float nextProgressCheck;
        private float nextPlanTime;
        private float planStartedTime;
        private float explorationStartTime;
        private Vector3 progressPosition;
        private float lastForwardCommand;
        private float lastTurnCommand, lastHeadingError;
        private Vector3 lastSteerTarget, lastPlanGoal;
        private float lastYawSample, measuredYawRate, lastYawSampleTime;
        private bool hasYawSample;
        private int stalls, noFrontierCount;
        private int committedGoalCell = -1;
        private bool exploring, queryActive;
        private bool automationRunning;
        private ExplorationPlan currentPlan;
        private Texture2D pixel, selectedCropTexture;
        private int selectedCropId, selectedCropVersion;
        private Font dynamicFont;
        private GUIStyle heading, number, bigNumber, body, bodyBold, tiny, tinyBold, small, smallRight, tinyRight, buttonStyle,
            buttonActiveStyle, buttonDisabledStyle, fieldStyle, wrapStyle, badgeStyle;

        private struct QueryHit
        {
            public ObservedObject obj;
            public float cosine;
            public float display;
            public bool matched;
        }

        private sealed class SemanticExport
        {
            public int schemaVersion = 2;
            public string source = "online_rgbd_only_map_with_optional_clip_retrieval";
            public string sensing = "simulation RGB-D, camera pose and instance masks; all map and query inputs are observed frames";
            public int simulatorFrames;
            public float voxelSizeMetres = ObservedSemanticMap.VoxelSize;
            public float occupancyCellSizeMetres = ObservedSemanticMap.CellSize;
            public float scopeMinX, scopeMaxX, scopeMinZ, scopeMaxZ;
            public int gridColumns, gridRows;
            public float observedFreeAreaSquareMetres;
            public int occupiedCells;
            public int voxels;
            public string occupancyEncoding = "row-major z then x; 0 unknown, 1 free, 2 occupied; occupancy.u8";
            public SemanticExportObject[] objects;
        }

        [Serializable]
        private sealed class SemanticExportObject
        {
            public int instanceId;
            public string semanticClass;
            public string groundTruthLabel;
            public int observations;
            public int totalVisiblePixels;
            public Vector3 observedMin;
            public Vector3 observedMax;
            public bool clipEmbedded;
            public float queryCosine;
            public bool matched;
        }

        public LabView Mode { get; private set; } = LabView.Manual;
        public ObservedSemanticMap Map { get; private set; }
        public SemanticModelClient Models { get; private set; }
        public ExplorerPhase Phase { get; private set; } = ExplorerPhase.Idle;
        public int Speed { get; private set; } = 1;
        public bool IsEditingText { get; private set; }
        public ushort SelectedObjectId { get; private set; }
        public string QueryError { get; private set; } = "";
        public string LastQueryText { get; private set; } = "";
        public SemanticModelClient.QueryReply LastQueryReply { get; private set; }
        public int MatchedObjectCount { get; private set; }
        public int EmbeddedObjectCount { get; private set; }
        public bool QueryPending => Models != null && Models.QueryPending;
        public bool IsExploring => exploring;
        public bool IsPaused => Phase == ExplorerPhase.Paused;
        public bool AutomationInputLocked => automationRunning;
        public float PlanCost => currentPlan?.cost ?? 0f;

        private string queryInput = "";
        private string queryMessage = "Ask for an object type. Only objects already in the observed map can be returned.";
        private int scoreSignature;
        private float[] queryVectors = Array.Empty<float>();
        private int queryVectorCount, queryVectorDim;

        public void Initialize(PavilionDemo owner, RobotPlatform platform)
        {
            demo = owner;
            robot = platform;
            startPosition = robot.Position;
            startRotation = robot.transform.rotation;
            Map = new ObservedSemanticMap();
            // The overlay gets its own camera. Keep it out of every sensor and the chase view.
            demo.FollowCamera.cullingMask &= ~(1 << 9);

            var cameraObject = new GameObject("Pavilion semantic oblique map camera");
            cameraObject.transform.SetParent(transform, false);
            cameraObject.layer = 9;
            mapCamera = cameraObject.AddComponent<Camera>();
            mapCamera.clearFlags = CameraClearFlags.SolidColor;
            mapCamera.backgroundColor = new Color(0.022f, 0.037f, 0.066f, 1f);
            mapCamera.cullingMask = 1 << 9;
            mapCamera.fieldOfView = 38f;
            mapCamera.nearClipPlane = 0.2f;
            mapCamera.farClipPlane = 100f;
            mapCamera.allowHDR = false;
            mapCamera.allowMSAA = true;
            mapCamera.useOcclusionCulling = false;
            mapCamera.renderingPath = RenderingPath.Forward;
            mapCamera.enabled = false;

            var visualObject = new GameObject("Observed semantic map · layer 9 only");
            visualObject.transform.SetParent(transform, false);
            visual = visualObject.AddComponent<MapVisualizer>();
            visual.Initialize(Map);

            int port = 8765;
            string portArg = ArgumentAfter("-pavilionModelPort");
            if (!string.IsNullOrWhiteSpace(portArg) && int.TryParse(portArg, out int parsedPort)) port = parsedPort;
            Models = gameObject.AddComponent<SemanticModelClient>();
            Models.Initialize(this, port, true);
            demo.FrameReady += OnFrameReady;
            demo.RunReset += OnRunReset;

            Mode = LabView.Manual;
            Phase = ExplorerPhase.Idle;
            robot.SetManualControlEnabled(true);
            ApplyTimeScale();
            ApplyCameraMode();
            queryVectors = noVectors;
            AddExplorerLog("Lab ready · manual mode preserved");
            string autoDir = ArgumentAfter("-pavilionAuto");
            if (!string.IsNullOrWhiteSpace(autoDir)) StartCoroutine(AutomatedDemo(autoDir));
        }

        private static string ArgumentAfter(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, key);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private void OnFrameReady(RgbdFrame frame)
        {
            if (frame == null || Map == null) return;
            Map.ProcessFrame(frame);
            visual?.AddTrailPoint(frame.robotPosition);
        }

        private void OnRunReset()
        {
            StopAutonomousState();
            avoidedGoals.Clear();
            committedGoalCell = -1;
            visual?.SetExplorationOverlay(null, Vector3.zero, false, null);
            progressPosition = robot.Position;
            nextProgressCheck = Time.time + 1.5f;
            AddExplorerLog("Run reset to spawn; observed map kept");
            if (Mode == LabView.Explore) Phase = ExplorerPhase.Idle;
            ApplyTimeScale();
        }

        private void Update()
        {
            if (demo == null || robot == null) return;
            ApplyCameraMode();
            if (Mode == LabView.Explore && exploring && Phase == ExplorerPhase.Driving)
            {
                SampleYawRate();
                UpdateExploration();
            }
            UpdateMapCameraAndVisuals();
        }

        private void ApplyTimeScale()
        {
            float target;
            if (Mode == LabView.Manual) target = 1f;
            else if (Mode == LabView.Explore && exploring && Phase == ExplorerPhase.Driving) target = Speed;
            else target = 0f;
            if (!Mathf.Approximately(Time.timeScale, target)) Time.timeScale = target;
        }

        private void ApplyCameraMode()
        {
            if (demo == null || demo.FollowCamera == null || mapCamera == null) return;
            bool manual = Mode == LabView.Manual;
            if (demo.FollowCamera.enabled != manual) demo.FollowCamera.enabled = manual;
            if (mapCamera.enabled == manual) mapCamera.enabled = !manual;
            float scale = Mathf.Min(Screen.width / 1280f, Screen.height / 800f);
            if (scale <= 0f) return;
            float logicalWidth = Screen.width / scale;
            float leftFraction = Mathf.Clamp01((logicalWidth - ConsoleWidth) / logicalWidth);
            var rect = new Rect(0, 0, leftFraction, 1);
            if (manual)
            {
                if (demo.FollowCamera.rect != rect) demo.FollowCamera.rect = rect;
            }
            else if (mapCamera.rect != rect) mapCamera.rect = rect;
        }

        private void UpdateMapCameraAndVisuals()
        {
            if (mapCamera != null && Map.ScopeReady)
            {
                float midX = (Map.MinX + Map.MaxX) * 0.5f;
                float midZ = (Map.MinZ + Map.MaxZ) * 0.5f;
                Quaternion rotation = Quaternion.Euler(51f, 22f, 0f);
                Vector3 target = new Vector3(midX, 0.65f, midZ + 0.15f);
                const float distance = 29.5f;
                mapCamera.transform.SetPositionAndRotation(target - rotation * Vector3.forward * distance, rotation);
            }
            if (visual == null) return;
            visual.SetRobotMarker(robot.Position, robot.PlanarForward);
            visual.AddTrailPoint(robot.Position);
            var selected = SelectedObjectId != 0 ? Map.FindObject(SelectedObjectId) : null;
            bool tintQuery = Mode == LabView.Query && queryActive;
            visual.SyncFromMap(tintQuery ? displaySimilarities : null, tintQuery, selected, scoreSignature);
        }

        // ---------------------------------------------------------------------------------
        // Frontend / explorer
        // ---------------------------------------------------------------------------------

        public void SetMode(LabView next)
        {
            if (next == Mode) return;
            if (next == LabView.Manual)
            {
                StopAutonomousState();
                robot.StopControl();
                robot.SetManualControlEnabled(true);
                Mode = LabView.Manual;
                AddExplorerLog("Manual control");
            }
            else
            {
                if (Mode == LabView.Manual) robot.SetManualControlEnabled(false);
                if (Mode == LabView.Explore && exploring)
                {
                    StopAutonomousState();
                    robot.StopControl();
                    AddExplorerLog("Left explore · stopped");
                }
                Mode = next;
                if (next == LabView.Explore)
                {
                    // Starting/resuming is an explicit button action; the map opens paused.
                    if (Phase == ExplorerPhase.Driving) Phase = ExplorerPhase.Idle;
                }
            }
            IsEditingText = false;
            ApplyTimeScale();
            ApplyCameraMode();
            if (next != LabView.Query) visual?.SetExplorationOverlay(null, Vector3.zero, false, null);
        }

        private void StopAutonomousState()
        {
            exploring = false;
            currentPlan = null;
            committedGoalCell = -1;
            stalls = 0;
            noFrontierCount = 0;
            if (Phase == ExplorerPhase.Driving || Phase == ExplorerPhase.Paused) Phase = ExplorerPhase.Idle;
            if (robot != null) robot.StopControl();
        }

        public void StartExploration()
        {
            if (Mode != LabView.Explore) SetMode(LabView.Explore);
            if (!Map.ScopeReady)
            {
                AddExplorerLog("No frame yet; waiting for RGB-D");
                return;
            }
            robot.SetManualControlEnabled(false);
            robot.StopControl();
            slowedStateReset();
            exploring = true;
            Phase = ExplorerPhase.Driving;
            avoidedGoals.Clear();
            committedGoalCell = -1;
            progressPosition = robot.Position;
            nextProgressCheck = Time.time + 1.5f;
            nextPlanTime = Time.time;
            explorationStartTime = Time.time;
            lastForwardCommand = 0f;
            lastYawSample = PlanarYaw();
            lastYawSampleTime = Time.time;
            measuredYawRate = 0f;
            hasYawSample = true;
            AddExplorerLog("Explore started · speed ×" + Speed);
            ApplyTimeScale();
        }

        private void slowedStateReset()
        {
            stalls = 0;
            noFrontierCount = 0;
            currentPlan = null;
        }

        public void ToggleStartPause()
        {
            if (exploring && Phase == ExplorerPhase.Driving)
            {
                Phase = ExplorerPhase.Paused;
                robot.StopControl();
                AddExplorerLog("Paused by operator");
                ApplyTimeScale();
                return;
            }
            if (exploring && Phase == ExplorerPhase.Paused)
            {
                Phase = ExplorerPhase.Driving;
                progressPosition = robot.Position;
                nextProgressCheck = Time.time + 1.5f;
                nextPlanTime = Mathf.Min(nextPlanTime, Time.time + 0.1f);
                lastYawSample = PlanarYaw();
                lastYawSampleTime = Time.time;
                measuredYawRate = 0f;
                AddExplorerLog("Resumed by operator · ×" + Speed);
                ApplyTimeScale();
                return;
            }
            StartExploration();
        }

        public void StopExplorationToManual()
        {
            if (Mode != LabView.Manual)
            {
                SetMode(LabView.Manual);
            }
            else
            {
                StopAutonomousState();
                Phase = ExplorerPhase.Idle;
                visual?.SetExplorationOverlay(null, Vector3.zero, false, null);
                ApplyTimeScale();
            }
        }

        public void SetSpeed(int speed)
        {
            Speed = speed <= 1 ? 1 : speed <= 2 ? 2 : 4;
            AddExplorerLog("Simulation speed ×" + Speed);
            ApplyTimeScale();
        }

        private void UpdateExploration()
        {
            if (Time.time >= nextProgressCheck)
            {
                CheckProgress();
                if (!exploring || Phase != ExplorerPhase.Driving) return;
            }
            if (Time.time >= nextPlanTime)
            {
                Replan();
                if (!exploring || Phase != ExplorerPhase.Driving) return;
            }
            if (currentPlan == null || currentPlan.waypoints == null || currentPlan.waypoints.Length == 0)
            {
                lastForwardCommand = 0f;
                return;
            }
            Vector3 goal = currentPlan.waypoints[currentPlan.waypoints.Length - 1];
            if (PlanarDistance(robot.Position, goal) < 0.42f)
            {
                robot.StopControl();
                lastForwardCommand = 0f;
                AddExplorerLog("Frontier reached · picking next");
                currentPlan = null;
                committedGoalCell = -1;
                nextPlanTime = Time.time + 0.12f;
                progressPosition = robot.Position;
                return;
            }
            Vector3 waypoint = ChooseLookahead();
            DriveToward(waypoint);
        }

        private void CheckProgress()
        {
            nextProgressCheck = Time.time + 1.5f;
            float moved = PlanarDistance(robot.Position, progressPosition);
            if (currentPlan == null)
            {
                progressPosition = robot.Position;
                return;
            }
            if (moved < 0.09f && (lastForwardCommand > 0.16f || Time.time - planStartedTime > 3.2f))
            {
                stalls++;
                AddExplorerLog($"Low progress ({moved:0.00} m) · replan #{stalls}");
                robot.StopControl();
                lastForwardCommand = 0f;
                AvoidAroundGoal(currentPlan.goalCell);
                currentPlan = null;
                committedGoalCell = -1;
                progressPosition = robot.Position;
                if (stalls >= 3)
                {
                    exploring = false;
                    Phase = ExplorerPhase.Blocked;
                    visual?.SetExplorationOverlay(null, Vector3.zero, false, null);
                    AddExplorerLog("BLOCKED · robot stopped; manual takeover available");
                    ApplyTimeScale();
                }
                else
                {
                    nextPlanTime = Time.time + 0.80f;
                }
            }
            else
            {
                progressPosition = robot.Position;
                if (moved > 0.22f) stalls = 0;
            }
        }

        private void AvoidAroundGoal(int goalCell)
        {
            int gx = goalCell % Map.Cols, gz = goalCell / Map.Cols;
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = gx + dx, z = gz + dz;
                if (x >= 0 && x < Map.Cols && z >= 0 && z < Map.Rows) avoidedGoals.Add(z * Map.Cols + x);
            }
        }

        private void Replan()
        {
            nextPlanTime = Time.time + 0.80f;
            if (!Map.FindExplorationPlan(robot.Position, avoidedGoals, committedGoalCell, out var plan))
            {
                currentPlan = null;
                committedGoalCell = -1;
                lastForwardCommand = 0f;
                robot.StopControl();
                noFrontierCount++;
                if (noFrontierCount == 1) AddExplorerLog("No reachable frontier · confirming");
                if (noFrontierCount >= 3)
                {
                    exploring = false;
                    Phase = ExplorerPhase.Complete;
                    visual?.SetExplorationOverlay(null, Vector3.zero, false, null);
                    AddExplorerLog("COMPLETE · no reachable observed frontier");
                    ApplyTimeScale();
                }
                else visual?.SetExplorationOverlay(null, Vector3.zero, false, null);
                return;
            }
            currentPlan = plan;
            committedGoalCell = plan.goalCell;
            planStartedTime = Time.time;
            noFrontierCount = 0;
            var frontierCenters = new List<Vector3>(Map.Frontiers.Count);
            foreach (var frontier in Map.Frontiers) frontierCenters.Add(frontier.world);
            Vector3 goal = plan.waypoints[plan.waypoints.Length - 1];
            lastPlanGoal = goal;
            visual?.SetExplorationOverlay(plan.waypoints, goal, true, frontierCenters);
            AddExplorerLog($"A* plan · {plan.path.Length} cells · cost {plan.cost:0.0}");
        }

        private Vector3 ChooseLookahead()
        {
            var points = currentPlan.waypoints;
            Vector3 position = robot.Position;
            int best = 0;
            float along = 0f;
            for (int i = 1; i < points.Length; i++)
            {
                along += PlanarDistance(points[i - 1], points[i]);
                if (along > 1.25f) break;
                if (!Map.HasSafeLineOfSight(position, points[i])) break;
                best = i;
            }
            if (best == 0) return points[0];
            if (PlanarDistance(position, points[best]) < 0.32f && best + 1 < points.Length) return points[best + 1];
            return points[best];
        }

        private void DriveToward(Vector3 target)
        {
            Vector3 delta = target - robot.Position;
            delta.y = 0f;
            float distance = delta.magnitude;
            if (distance < 0.04f)
            {
                robot.StopControl();
                lastForwardCommand = 0f;
                return;
            }
            Vector3 forward = robot.PlanarForward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            // The platform's documented inputs include planar translation, so follow
            // the path holonomically. This avoids an unstable yaw limit cycle at x4
            // while still using only RobotPlatform.SetControlInput.
            float speed = Mathf.Clamp(0.20f + distance * 0.55f, 0.22f, 0.62f);
            Vector3 desiredVelocity = delta / distance * speed;
            // Match DynamicRobotMovement's configured forward/right speeds so that
            // the actual world velocity points at the waypoint before input clamping.
            float forwardInput = Vector3.Dot(desiredVelocity, forward) / 0.95f;
            float rightInput = Vector3.Dot(desiredVelocity, right) / 0.50f;
            float magnitude = Mathf.Sqrt(forwardInput * forwardInput + rightInput * rightInput);
            if (magnitude > 1f) { forwardInput /= magnitude; rightInput /= magnitude; }
            robot.SetControlInput(forwardInput, rightInput, 0f);
            lastForwardCommand = Mathf.Max(Mathf.Abs(forwardInput), Mathf.Abs(rightInput));
            lastTurnCommand = 0f;
            lastHeadingError = Vector3.SignedAngle(forward, delta / distance, Vector3.up);
            lastSteerTarget = target;
        }

        private float PlanarYaw()
        {
            Vector3 forward = robot.PlanarForward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) return 0f;
            return Vector3.SignedAngle(Vector3.forward, forward.normalized, Vector3.up);
        }

        private void SampleYawRate()
        {
            float now = Time.time;
            float yaw = PlanarYaw();
            if (!hasYawSample)
            {
                hasYawSample = true;
                lastYawSample = yaw;
                lastYawSampleTime = now;
                measuredYawRate = 0f;
                return;
            }
            float dt = now - lastYawSampleTime;
            if (dt > 0.0005f)
            {
                float raw = Mathf.DeltaAngle(lastYawSample, yaw) * Mathf.Deg2Rad / dt;
                measuredYawRate = Mathf.Lerp(measuredYawRate, Mathf.Clamp(raw, -1.6f, 1.6f), 0.45f);
                lastYawSample = yaw;
                lastYawSampleTime = now;
            }
        }

        private static float PlanarDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private void AddExplorerLog(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
            explorerLog.Add(line);
            if (explorerLog.Count > 12) explorerLog.RemoveAt(0);
            Debug.Log("[Pavilion Lab] " + message);
        }

        public void ClearMap()
        {
            if (Mode == LabView.Explore && exploring)
            {
                StopAutonomousState();
                Phase = ExplorerPhase.Idle;
            }
            Map.ClearAll();
            visual?.ResetForMapClear();
            avoidedGoals.Clear();
            committedGoalCell = -1;
            queryHits.Clear();
            displaySimilarities.Clear();
            queryActive = false;
            LastQueryReply = null;
            LastQueryText = "";
            queryVectors = noVectors;
            queryVectorCount = 0;
            queryVectorDim = 0;
            MatchedObjectCount = 0;
            EmbeddedObjectCount = 0;
            SelectedObjectId = 0;
            scoreSignature++;
            queryMessage = "Map cleared — observe again to rebuild the map.";
            explorerLog.Clear();
            AddExplorerLog("Map cleared · scope kept");
            ApplyTimeScale();
        }

        // ---------------------------------------------------------------------------------
        // Query path: text -> Qwen vocabulary -> CLIP text vectors -> cosine on observed objects
        // ---------------------------------------------------------------------------------

        public void OnModelServiceReady()
        {
            // No automatic query: let the operator choose when to search.
        }

        public void OnEmbeddingUpdated(ObservedObject obj)
        {
            if (obj == null || Map == null || Map.FindObject(obj.instanceId) != obj) return;
            EmbeddedObjectCount = CountEmbeddedObjects();
            if (queryActive && LastQueryReply != null && queryVectorCount > 0) RecomputeQueryResults();
        }

        private int CountEmbeddedObjects()
        {
            int count = 0;
            foreach (var obj in Map.Objects) if (obj.HasEmbedding) count++;
            return count;
        }

        public void RunPresetQuery(string preset)
        {
            queryInput = preset;
            RunQuery(preset);
        }

        public void RunQuery(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
            {
                QueryError = "Type an object description first.";
                return;
            }
            if (Models == null) { QueryError = "Model client was not initialised."; return; }
            if (Models.QueryPending)
            {
                QueryError = "A query is already in progress.";
                return;
            }
            QueryError = "";
            SelectedObjectId = 0;
            LastQueryText = text;
            queryMessage = "Qwen is rewriting the query, then CLIP encodes the vocabulary…";
            Models.Query(text, OnQueryReply);
        }

        private void OnQueryReply(SemanticModelClient.QueryReply reply, string error)
        {
            if (reply == null)
            {
                queryActive = false;
                queryHits.Clear();
                displaySimilarities.Clear();
                MatchedObjectCount = 0;
                scoreSignature++;
                QueryError = error ?? "query failed";
                queryMessage = "Query unavailable. Manual mode, map and exploration still work.";
                Debug.LogWarning("[Pavilion Lab] Query failed: " + QueryError);
                return;
            }
            if (reply.flatVectors == null || reply.dim <= 0 || reply.vectorCount <= 0 ||
                reply.flatVectors.Length != reply.dim * reply.vectorCount)
            {
                OnQueryReply(null, "malformed vector reply from local service");
                return;
            }
            LastQueryReply = reply;
            queryVectors = reply.flatVectors;
            queryVectorCount = reply.vectorCount;
            queryVectorDim = reply.dim;
            queryActive = true;
            QueryError = "";
            RecomputeQueryResults();
            Debug.Log($"[Pavilion Lab] Query \"{reply.input}\" prompts={reply.prompts?.Length ?? 0} matches={MatchedObjectCount} top={TopHitSummary()}");
        }

        private string TopHitSummary()
        {
            for (int i = 0; i < queryHits.Count && i < 3; i++)
            {
                if (!queryHits[i].matched) break;
                Debug.Log("[Pavilion Lab]   #" + queryHits[i].obj.instanceId + " " + queryHits[i].obj.groundTruthLabel + " cos=" + queryHits[i].cosine.ToString("0.000", CultureInfo.InvariantCulture));
            }
            return queryHits.Count > 0 ? queryHits[0].cosine.ToString("0.000", CultureInfo.InvariantCulture) : "--";
        }

        private void RecomputeQueryResults()
        {
            if (queryVectors == null || queryVectorDim <= 0) return;
            displaySimilarities.Clear();
            queryHits.Clear();
            int dim = queryVectorDim;
            foreach (var obj in Map.Objects)
            {
                if (!obj.HasEmbedding) continue;
                float best = float.NegativeInfinity;
                for (int v = 0; v < queryVectorCount; v++)
                {
                    float dot = 0f;
                    int offset = v * dim;
                    for (int d = 0; d < dim; d++) dot += obj.embedding[d] * queryVectors[offset + d];
                    if (dot > best) best = dot;
                }
                obj.querySimilarity = best;
                float display = Mathf.Clamp01(Mathf.InverseLerp(LowCosine, HighCosine, best));
                bool matched = best >= MatchCosine;
                obj.queryMatched = matched;
                displaySimilarities[obj.instanceId] = display;
                queryHits.Add(new QueryHit { obj = obj, cosine = best, display = display, matched = matched });
            }
            queryHits.Sort((a, b) => b.cosine.CompareTo(a.cosine));
            if (queryHits.Count > 0)
            {
                // Report a rank only among matched hits. Cosine is never converted to probability.
                MatchedObjectCount = queryHits.Count(hit => hit.matched);
            }
            else MatchedObjectCount = 0;
            EmbeddedObjectCount = queryHits.Count;
            if (SelectedObjectId != 0)
            {
                var selected = queryHits.Find(hit => hit.obj.instanceId == SelectedObjectId && hit.matched);
                if (selected.obj == null) SelectedObjectId = 0;
            }
            if (SelectedObjectId == 0)
            {
                var first = queryHits.Find(hit => hit.matched);
                SelectedObjectId = first.obj != null ? first.obj.instanceId : (ushort)0;
            }
            if (queryHits.Count == 0)
                queryMessage = "No object has a CLIP embedding yet · indexing " + Map.Objects.Count + " observed nodes.";
            else if (MatchedObjectCount == 0)
                queryMessage = $"No result above cosine {MatchCosine:0.000}. Best was {queryHits[0].cosine:0.000}; try a different phrase.";
            else
                queryMessage = $"{MatchedObjectCount} of {queryHits.Count} embedded nodes above {MatchCosine:0.000} · showing top {Mathf.Min(MaxTopK, MatchedObjectCount)}";
            scoreSignature++;
        }

        public void SelectObject(ushort instanceId)
        {
            if (Map.FindObject(instanceId) != null) SelectedObjectId = instanceId;
        }

        // ---------------------------------------------------------------------------------
        // HUD
        // ---------------------------------------------------------------------------------

        public void DrawHud()
        {
            if (demo == null) return;
            PrepareStyles();
            if (Mode == LabView.Manual)
            {
                demo.DrawManualHud();
                IsEditingText = false;
                float s = Mathf.Min(Screen.width / 1280f, Screen.height / 800f);
                Matrix4x4 before = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
                float lw = Screen.width / s, lh = Screen.height / s;
                DrawTabRow(lw - ConsoleWidth - 18f - 263f, 22f, lw);
                GUI.matrix = before;
                return;
            }

            float scale = Mathf.Min(Screen.width / 1280f, Screen.height / 800f);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float width = Screen.width / scale, height = Screen.height / scale;
            float left = width - ConsoleWidth;
            DrawTopChrome(left, width, height);
            DrawBottomChrome(left, width, height);
            Fill(new Rect(left, 0, ConsoleWidth, height), Ink);
            Fill(new Rect(left, 0, 2, height), InkLine);
            float x = left + 18f, w = ConsoleWidth - 36f;
            if (Mode == LabView.Map) DrawMapConsole(x, w, height);
            else if (Mode == LabView.Explore) DrawExploreConsole(x, w, height);
            else DrawQueryConsole(x, w, height);
            GUI.matrix = old;
        }

        private void DrawTopChrome(float left, float width, float height)
        {
            Fill(new Rect(0, 0, left, 88), new Color(0.035f, 0.068f, 0.111f, 0.95f));
            Fill(new Rect(23, 20, 4, 49), Accent);
            GUI.Label(new Rect(39, 13, 520, 35), "PAVILION LAB", heading);
            string subtitle = Mode == LabView.Map ? "01  /  OBSERVED RGB-D  /  INCREMENTAL COLOURED VOXEL MAP" :
                Mode == LabView.Explore ? "02  /  OBSERVED FREE SPACE  /  FRONTIER EXPLORATION" :
                "03  /  QWEN VOCABULARY  /  CLIP RETRIEVAL ON OBSERVED OBJECTS";
            GUI.Label(new Rect(40, 50, left - 370, 22), subtitle, tinyBoldAccent());
            DrawTabRow(left - 332f, 26f, width);
        }

        private GUIStyle tinyBoldAccent()
        {
            return tinyBold;
        }

        private void DrawBottomChrome(float left, float width, float height)
        {
            Fill(new Rect(0, height - 56, left, 56), new Color(0.035f, 0.068f, 0.111f, 0.95f));
            string line;
            if (Mode == LabView.Map)
            {
                line = Map.ScopeReady
                    ? $"{Map.Voxels.Count:N0} coloured voxels   ·   {Map.Objects.Count} observed object nodes   ·   {Map.ObservedFreeArea:0.0} m² observed free area   /   F9 export"
                    : "Waiting for the first RGB-D frame…   /   F9 export";
            }
            else if (Mode == LabView.Explore)
            {
                line = exploring
                    ? $"{Phase}   ·   ×{Speed} sim speed   ·   {Map.ObservedFreeArea:0.0} m² observed free   ·   {Map.SafeCellCount} safe path cells   /   F9 export"
                    : $"{Phase}   ·   ×{Speed} speed   ·   {Map.ObservedFreeArea:0.0} m² observed free   /   Unknown is never treated as free";
            }
            else
            {
                line = queryActive
                    ? $"Query: {LastQueryText}   ·   {MatchedObjectCount} matched   ·   colour = cosine mapped {LowCosine:0.00} → {HighCosine:0.00}   /   F9 export"
                    : "No retrieval shown yet   ·   colour threshold is an absolute cosine range, not a probability   /   F9 export";
            }
            GUI.Label(new Rect(23, height - 37, left - 46, 26), line, small);
        }

        private void DrawTabRow(float x, float y, float logicalWidth)
        {
            var entries = new[]
            {
                (LabView.Manual, "MANUAL", 65f), (LabView.Map, "MAP", 48f),
                (LabView.Explore, "EXPLORE", 77f), (LabView.Query, "QUERY", 58f)
            };
            LabView? requested = null;
            float cursor = x;
            foreach (var entry in entries)
            {
                bool active = entry.Item1 == Mode;
                if (DrawButton(new Rect(cursor, y, entry.Item3, 29), entry.Item2, active, true, Accent)) requested = entry.Item1;
                cursor += entry.Item3 + 5f;
            }
            if (requested.HasValue && !automationRunning) SetMode(requested.Value);
        }

        private void PrepareStyles()
        {
            if (pixel != null) return;
            pixel = Texture2D.whiteTexture;
            dynamicFont = Font.CreateDynamicFontFromOSFont("Microsoft YaHei UI", 16);
            if (dynamicFont == null) dynamicFont = Font.CreateDynamicFontFromOSFont("Microsoft YaHei", 16);
            heading = Style(29, true, TextMain);
            number = Style(19, true, TextMain);
            bigNumber = Style(31, true, TextMain);
            body = Style(13, false, TextMain);
            bodyBold = Style(13, true, TextMain);
            tiny = Style(11, false, TextDim);
            tinyBold = Style(11, true, Accent);
            small = Style(12, false, TextMain);
            smallRight = Style(12, false, TextDim);
            smallRight.alignment = TextAnchor.MiddleRight;
            tinyRight = Style(11, false, TextDim);
            tinyRight.alignment = TextAnchor.MiddleRight;
            buttonStyle = Style(12, true, TextMain);
            buttonStyle.alignment = TextAnchor.MiddleCenter;
            buttonActiveStyle = Style(12, true, new Color32(9, 25, 36, 255));
            buttonActiveStyle.alignment = TextAnchor.MiddleCenter;
            buttonDisabledStyle = Style(12, true, new Color32(83, 106, 126, 255));
            buttonDisabledStyle.alignment = TextAnchor.MiddleCenter;
            badgeStyle = Style(11, false, TextMain);
            wrapStyle = Style(12, false, TextDim);
            wrapStyle.wordWrap = true;
            fieldStyle = new GUIStyle(GUI.skin.textField)
            {
                font = dynamicFont, fontSize = 14, alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(10, 8, 6, 6), clipping = TextClipping.Clip, border = new RectOffset(0, 0, 0, 0)
            };
            fieldStyle.normal.background = Texture2D.whiteTexture;
            fieldStyle.focused.background = Texture2D.whiteTexture;
            fieldStyle.hover.background = Texture2D.whiteTexture;
            fieldStyle.active.background = Texture2D.whiteTexture;
            fieldStyle.normal.textColor = TextMain;
            fieldStyle.focused.textColor = TextMain;
            fieldStyle.hover.textColor = TextMain;
            fieldStyle.active.textColor = TextMain;
        }

        private GUIStyle Style(int size, bool bold, Color color)
        {
            var style = new GUIStyle(GUI.skin.label)
            {
                font = dynamicFont, fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, wordWrap = false,
                padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0)
            };
            style.normal.textColor = color;
            return style;
        }

        private void Fill(Rect rect, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, pixel);
            GUI.color = old;
        }

        private bool DrawButton(Rect rect, string text, bool active, bool enabled, Color accent)
        {
            bool hover = enabled && rect.Contains(Event.current.mousePosition);
            if (active) Fill(rect, accent);
            else Fill(rect, enabled ? (hover ? InkCardHover : ButtonBg) : new Color32(21, 33, 48, 255));
            if (hover && !active) Fill(new Rect(rect.x, rect.y, rect.width, 2), accent);
            bool clicked = enabled && GUI.Button(rect, GUIContent.none, GUIStyle.none);
            GUI.Label(rect, text, !enabled ? buttonDisabledStyle : active ? buttonActiveStyle : buttonStyle);
            return clicked;
        }

        private void DrawSection(string text, float x, float y, float width)
        {
            GUI.Label(new Rect(x, y, width, 20), text, tinyBold);
            Fill(new Rect(x, y + 21, width, 1), new Color(0.16f, 0.25f, 0.33f, 0.9f));
        }

        private void DrawMetricRow(float x, float y, float width, string label, string value, Color valueColor)
        {
            GUI.Label(new Rect(x, y, width - 150, 22), label, tiny);
            var style = Style(12, true, valueColor);
            style.alignment = TextAnchor.MiddleRight;
            GUI.Label(new Rect(x + width - 170, y, 170, 22), value, style);
        }

        private GUIStyle ValueStyle(Color color)
        {
            var style = Style(12, true, color);
            style.alignment = TextAnchor.MiddleRight;
            return style;
        }

        private Rect Fit(Rect box, float aspect)
        {
            float width = box.width, height = width / aspect;
            if (height > box.height) { height = box.height; width = height * aspect; }
            return new Rect(box.x + (box.width - width) * 0.5f, box.y + (box.height - height) * 0.5f, width, height);
        }

        private void DrawRgbWithDetections(Rect area, RgbdFrame frame)
        {
            if (demo.RgbTexture == null || frame == null) return;
            GUI.DrawTexture(area, demo.RgbTexture, ScaleMode.StretchToFill, true);
            float ratio = area.width / RgbdFrame.Width;
            foreach (var box in frame.detections)
            {
                if (box.visiblePixels < 25) continue;
                float bx = area.x + box.x * ratio;
                float by = area.yMax - (box.y + box.height) * ratio;
                float bw = box.width * ratio, bh = box.height * ratio;
                Color color = SemanticIndex.Palette[(int)box.category];
                color.a = 0.95f;
                Fill(new Rect(bx, by, bw, 1.25f), color);
                Fill(new Rect(bx, by + bh - 1.25f, bw, 1.25f), color);
                Fill(new Rect(bx, by, 1.25f, bh), color);
                Fill(new Rect(bx + bw - 1.25f, by, 1.25f, bh), color);
            }
        }

        private void DrawMapConsole(float x, float w, float h)
        {
            GUI.Label(new Rect(x, 13, w, 29), "OBSERVED MAP", number);
            GUI.Label(new Rect(x, 42, w, 20), "ONLINE RGB-D  /  WORLD COORDINATES  /  NO SCENE TRAVERSAL", tiny);

            Fill(new Rect(x, 69, w, 77), InkCard);
            Fill(new Rect(x, 69, 3, 77), Accent);
            GUI.Label(new Rect(x + 13, 75, w - 20, 20), "OBSERVED FREE AREA", tiny);
            GUI.Label(new Rect(x + 13, 92, w - 20, 37), Map.ScopeReady ? $"{Map.ObservedFreeArea:0.0} m²" : "— m²", bigNumber);
            GUI.Label(new Rect(x + 13, 127, w - 20, 18), "ray-evidenced cells × 0.25 m × 0.25 m", tiny);

            float y = 157;
            DrawMetricRow(x, y, w, "COLOURED VOXELS  /  0.10 m", Map.Voxels.Count.ToString("N0", CultureInfo.InvariantCulture), TextMain); y += 21;
            DrawMetricRow(x, y, w, "OBSERVED OBJECT NODES", Map.Objects.Count.ToString(), Accent); y += 21;
            DrawMetricRow(x, y, w, "OCCUPIED CELLS  /  0.25 m", Map.OccupiedCellCount.ToString(), Warn); y += 21;
            DrawMetricRow(x, y, w, "SAFE A* CELLS  /  0.75 m CLEARANCE", Map.SafeCellCount.ToString(), Good);

            DrawSection("LIVE SENSOR EVIDENCE  /  SIMULATION GROUND TRUTH", x, 244, w);
            GUI.Label(new Rect(x, 270, 228, 17), "RGB + VISIBLE BOXES", tiny);
            GUI.Label(new Rect(x + 240, 270, 139, 17), "INSTANCE MASK", tiny);
            var rgbRect = new Rect(x, 289, 228, 128.25f);
            Fill(new Rect(rgbRect.x - 1, rgbRect.y - 1, rgbRect.width + 2, rgbRect.height + 2), InkLine);
            DrawRgbWithDetections(rgbRect, demo.LatestFrame);
            var maskRect = new Rect(x + 240, 289, 139, 78.1875f);
            Fill(new Rect(maskRect.x - 1, maskRect.y - 1, maskRect.width + 2, maskRect.height + 2), InkLine);
            if (demo.ClassTexture != null) GUI.DrawTexture(maskRect, demo.ClassTexture, ScaleMode.StretchToFill, true);
            GUI.Label(new Rect(x + 240, 372, 139, 17), demo.LatestFrame != null ? $"frame #{demo.LatestFrame.sequence:D4}" : "waiting", tiny);
            GUI.Label(new Rect(x + 240, 389, 139, 36), "GT masks colour instances\nfor association only", wrapStyle);

            DrawSection("OBJECT NODES  /  OBSERVED BOUNDS ONLY", x, 430, w);
            int rows = 0;
            for (int i = Map.Objects.Count - 1; i >= 0 && rows < 6; i--, rows++)
            {
                var obj = Map.Objects[i];
                float ry = 456 + rows * 24f;
                if ((rows & 1) == 0) Fill(new Rect(x, ry, w, 21), new Color(1f, 1f, 1f, 0.035f));
                Color category = SemanticIndex.Palette[(int)obj.category]; category.a = 1f;
                Fill(new Rect(x, ry + 5, 3, 12), category);
                GUI.Label(new Rect(x + 10, ry, w - 128, 21), "#" + obj.instanceId + "  " + obj.groundTruthLabel, small);
                GUI.Label(new Rect(x + w - 118, ry, 118, 21), $"{obj.observations} obs · {obj.lastVisiblePixels} px", tinyRight);
            }
            if (Map.Objects.Count == 0) GUI.Label(new Rect(x + 2, 459, w - 4, 40), "No object has been observed yet. Walk the corridor or start exploration.", wrapStyle);
            GUI.Label(new Rect(x, 612, w, 38), Map.ScopeReady
                ? $"Scope  x {Map.MinX:0.0}…{Map.MaxX:0.0} m  /  z {Map.MinZ:0.0}…{Map.MaxZ:0.0} m\nOnly valid depth 0.03–15 m and visible instance masks are accumulated."
                : "Waiting for depth, camera pose and instance masks.", wrapStyle);

            float by = Mathf.Min(h - 58, 714);
            DrawSection("MAP ACTIONS", x, by - 33, w);
            if (DrawButton(new Rect(x, by, 148, 32), "CLEAR MAP", false, true, AccentWarm)) ClearMap();
            if (DrawButton(new Rect(x + 156, by, 134, 32), "RESET RUN  R", false, true, AccentWarm)) demo.ResetRun();
            if (DrawButton(new Rect(x + 298, by, 81, 32), "EXPORT F9", true, true, Accent)) demo.ExportSnapshotFromButton();
            GUI.Label(new Rect(x, by + 37, w, 18), "Clearing the map keeps the robot and the finite planning scope.", tiny);
        }

        private void DrawExploreConsole(float x, float w, float h)
        {
            GUI.Label(new Rect(x, 13, w, 29), "FRONTIER EXPLORATION", number);
            GUI.Label(new Rect(x, 42, w, 20), "OBSERVED FREE SPACE  /  A*  /  LITE3 SetControlInput", tiny);

            Color phaseColor = Phase == ExplorerPhase.Driving ? Good :
                Phase == ExplorerPhase.Paused ? Warn : Phase == ExplorerPhase.Complete ? Accent :
                Phase == ExplorerPhase.Blocked ? Bad : TextDim;
            Fill(new Rect(x, 67, w, 86), InkCard);
            Fill(new Rect(x, 67, 3, 86), phaseColor);
            GUI.Label(new Rect(x + 13, 73, w - 20, 28), Phase == ExplorerPhase.Idle && !exploring ? "READY · PAUSED" : Phase.ToString().ToUpperInvariant(), number);
            string stateLine;
            if (!Map.ScopeReady) stateLine = "waiting for an observed RGB-D frame";
            else if (Phase == ExplorerPhase.Complete) stateLine = $"{explorerPlanCount()} frontiers remain · route finished at ×{Speed}";
            else if (Phase == ExplorerPhase.Blocked) stateLine = "low progress threshold reached · stopped safely";
            else if (exploring && Phase == ExplorerPhase.Driving) stateLine = $"driving · ×{Speed} simulation speed · planning every 0.80 s sim";
            else stateLine = $"{Map.Frontiers.Count} reachable edge clusters · {Map.SafeCellCount} safe cells · ×{Speed} selected";
            GUI.Label(new Rect(x + 13, 103, w - 22, 21), stateLine, tiny);
            GUI.Label(new Rect(x + 13, 123, w - 22, 19), "target = minimum A* cost frontier reachable through observed free cells", tiny);

            float by = 164f;
            string primary = !exploring ? (Phase == ExplorerPhase.Complete || Phase == ExplorerPhase.Blocked ? "RESTART EXPLORATION" : "START EXPLORATION") :
                Phase == ExplorerPhase.Paused ? "RESUME EXPLORATION" : "PAUSE EXPLORATION";
            if (!automationRunning && DrawButton(new Rect(x, by, 244, 35), primary, !exploring || Phase == ExplorerPhase.Paused, true, Accent)) ToggleStartPause();
            if (!automationRunning && DrawButton(new Rect(x + 252, by, 127, 35), "STOP + MANUAL", false, exploring || Mode == LabView.Explore, AccentWarm)) StopExplorationToManual();

            GUI.Label(new Rect(x, 212, 77, 28), "SIM SPEED", tiny);
            float sx = x + 78;
            foreach (int value in new[] { 1, 2, 4 })
            {
                if (!automationRunning && DrawButton(new Rect(sx, 208, 54, 28), "×" + value, Speed == value, true, Accent)) SetSpeed(value);
                sx += 61;
            }
            GUI.Label(new Rect(sx + 4, 212, w - (sx - x) - 4, 20), Mode == LabView.Explore && exploring && Phase == ExplorerPhase.Driving ? "active" : "selected", tinyRight);

            DrawSection("LIVE PLAN  /  OBSERVED METRICS", x, 247, w);
            float y = 275;
            DrawMetricRow(x, y, w, "ROBOT POSITION", $"{robot.Position.x:0.00}, {robot.Position.z:0.00} m", TextMain); y += 21;
            DrawMetricRow(x, y, w, "FRONTIER CLUSTERS", Map.Frontiers.Count.ToString(), Map.Frontiers.Count > 0 ? Accent : TextDim); y += 21;
            DrawMetricRow(x, y, w, "CURRENT A* COST", currentPlan != null ? PlanCost.ToString("0.0", CultureInfo.InvariantCulture) : "—", currentPlan != null ? AccentWarm : TextDim); y += 21;
            DrawMetricRow(x, y, w, "OBSERVED FREE AREA", $"{Map.ObservedFreeArea:0.0} m²", TextMain); y += 21;
            DrawMetricRow(x, y, w, "OCCUPIED / SAFE CELLS", $"{Map.OccupiedCellCount} / {Map.SafeCellCount}", TextMain); y += 21;
            DrawMetricRow(x, y, w, "GRID FRAME", $"{Map.Cols} × {Map.Rows} × 0.25 m", TextMain); y += 21;
            string target = currentPlan != null && currentPlan.waypoints != null && currentPlan.waypoints.Length > 0
                ? "(" + currentPlan.waypoints[^1].x.ToString("0.0", CultureInfo.InvariantCulture) + ", " + currentPlan.waypoints[^1].z.ToString("0.0", CultureInfo.InvariantCulture) + ")"
                : "no target";
            DrawMetricRow(x, y, w, "SELECTED FRONTIER", target, currentPlan != null ? Accent : TextDim);

            DrawSection("PLANNER  /  SAFETY POLICY", x, 428, w);
            string policy =
                "•  Free cells require repeated depth-ray evidence.\n" +
                "•  Occupied cells are inflated by 0.75 m for body clearance.\n" +
                "•  Unknown cells are never assumed traversable; no full SLAM.\n" +
                "•  Low progress → stop → avoid that goal → replan; 3 stalls → hand back.";
            GUI.Label(new Rect(x, 455, w, 78), policy, wrapStyle);

            DrawSection("EXPLORATION LOG  /  LATEST EVENTS", x, 543, w);
            int start = Mathf.Max(0, explorerLog.Count - 6);
            for (int i = start; i < explorerLog.Count; i++)
                GUI.Label(new Rect(x, 568 + (i - start) * 20f, w, 20), explorerLog[i], tiny);
            GUI.Label(new Rect(x, 692, w, 32), "The plan is discarded when the observed free space changes.\nTabs switch views; F9 still exports the current capture.", wrapStyle);
            GUI.Label(new Rect(x, 736, w, 22), Mode == LabView.Explore && exploring ? "Time scale is tied to simulation time; sensor Hz stays in sim time." : "Press START to resume observation-driven exploration.", tiny);
        }

        private int explorerPlanCount()
        {
            return currentPlan?.waypoints?.Length ?? 0;
        }

        private void DrawQueryConsole(float x, float w, float h)
        {
            GUI.Label(new Rect(x, 13, w, 29), "TEXT → OBSERVED OBJECTS", number);
            GUI.Label(new Rect(x, 42, w, 20), "QWEN REWRITES  /  CLIP ENCODES  /  COSINE ON OBSERVED CROPS", tiny);

            // Model status strip
            bool ready = Models != null && Models.ServiceReady;
            Color statusColor = ready ? Good : (Models != null && Models.StatusText.StartsWith("START")) ? Warn : Bad;
            Fill(new Rect(x, 66, w, 54), InkCard);
            Fill(new Rect(x, 66, 3, 54), statusColor);
            Fill(new Rect(x + 13, 82, 7, 7), statusColor);
            GUI.Label(new Rect(x + 27, 74, w - 36, 20), Models != null ? Models.StatusText : "MODEL CLIENT MISSING", small);
            string detail = Models != null ? Models.DetailText : "";
            if (Models != null && !ready && !string.IsNullOrEmpty(Models.LastError)) detail = Models.LastError;
            if (detail.Length > 64) detail = detail.Substring(0, 61) + "…";
            GUI.Label(new Rect(x + 27, 94, w - 36, 17), detail, tiny);

            // Search field
            Rect fieldRect = new Rect(x, 132, w - 98, 35);
            bool fieldFocused = false;
            Color oldBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.12f, 0.20f, 0.29f, 1f);
            GUI.SetNextControlName("PavilionQueryField");
            queryInput = GUI.TextField(fieldRect, queryInput ?? "", 90, fieldStyle);
            if (string.IsNullOrEmpty(queryInput)) GUI.Label(new Rect(fieldRect.x + 11, fieldRect.y, fieldRect.width - 14, fieldRect.height), "type in English or 中文…", Style(13, false, TextMuted));
            GUI.backgroundColor = oldBg;
            fieldFocused = GUI.GetNameOfFocusedControl() == "PavilionQueryField";
            Event current = Event.current;
            bool enterPressed = current.type == EventType.KeyDown && (current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter) && fieldFocused;
            GUI.Label(new Rect(x + w - 90, 132, 16, 35), "", tiny);
            if (DrawButton(new Rect(x + w - 80, 132, 80, 35), QueryPending ? "RUN…" : "SEARCH", true, !QueryPending, Accent)) RunQuery(queryInput);
            if (enterPressed) RunQuery(queryInput);
            IsEditingText = fieldFocused;

            // Preset chips
            float[] chipWidths = { 48f, 42f, 47f, 45f, 110f, 44f };
            float cx = x;
            for (int i = 0; i < PresetQueries.Length; i++)
            {
                if (DrawButton(new Rect(cx, 174, chipWidths[i], 26), PresetQueries[i], queryInput == PresetQueries[i], !QueryPending, Accent)) RunPresetQuery(PresetQueries[i]);
                cx += chipWidths[i] + 5f;
            }

            DrawSection("QWEN → CLIP VOCABULARY", x, 210, w);
            float vy = 235f;
            if (QueryPending)
            {
                GUI.Label(new Rect(x, vy, w, 22), "Qwen is producing terms · CLIP is embedding prompts…", small);
            }
            else if (!string.IsNullOrEmpty(QueryError))
            {
                GUI.Label(new Rect(x, vy, w, 22), "QUERY FAILED", Style(12, true, Bad));
                GUI.Label(new Rect(x, vy + 20, w, 38), QueryError, wrapStyle);
            }
            else if (LastQueryReply != null && queryActive)
            {
                string terms = LastQueryReply.terms == null ? "" : string.Join(" · ", LastQueryReply.terms);
                if (terms.Length > 71) terms = terms.Substring(0, 68) + "…";
                GUI.Label(new Rect(x, vy, w, 20), "TERMS  " + terms, small);
                string prompt = LastQueryReply.prompts != null && LastQueryReply.prompts.Length > 0 ? "\"" + LastQueryReply.prompts[0] + "\"" : "";
                if (prompt.Length > 76) prompt = prompt.Substring(0, 73) + "…\"";
                GUI.Label(new Rect(x, vy + 20, w, 20), "CLIP  " + prompt, tiny);
                GUI.Label(new Rect(x, vy + 39, w, 18), $"{LastQueryReply.prompts?.Length ?? 0} prompts · Qwen {(LastQueryReply.llmUsed ? "used" : "fallback")} · {LastQueryReply.seconds:0.00} s", tiny);
            }
            else
            {
                GUI.Label(new Rect(x, vy, w, 48), queryMessage, wrapStyle);
            }

            DrawSection("TOP-K OBSERVED OBJECTS  /  COSINE SIMILARITY", x, 293, w);
            int matched = 0;
            int row = 0;
            if (queryActive && queryHits.Count > 0)
            {
                for (int i = 0; i < queryHits.Count && row < MaxTopK; i++)
                {
                    var hit = queryHits[i];
                    if (!hit.matched) continue;
                    matched++;
                    float ry = 318 + row * 25f;
                    bool isSelected = SelectedObjectId == hit.obj.instanceId;
                    bool hover = new Rect(x, ry, w, 23).Contains(Event.current.mousePosition);
                    Fill(new Rect(x, ry, w, 23), isSelected ? new Color(0.20f, 0.36f, 0.44f, 1f) : hover ? InkCardHover : new Color(1f, 1f, 1f, 0.035f));
                    Fill(new Rect(x, ry + 4, 4, 15), MapVisualizer.SimilarityColor(hit.display));
                    GUI.Label(new Rect(x + 13, ry, 42, 23), "#" + rankLabel(hit.obj.instanceId, queryHits, row + 1), Style(11, true, TextDim));
                    GUI.Label(new Rect(x + 58, ry, w - 138, 23), hit.obj.groundTruthLabel, small);
                    GUI.Label(new Rect(x + w - 78, ry, 70, 23), hit.cosine.ToString("0.000", CultureInfo.InvariantCulture), ValueStyle(TextMain));
                    if (GUI.Button(new Rect(x, ry, w, 23), GUIContent.none, GUIStyle.none)) SelectObject(hit.obj.instanceId);
                    row++;
                }
            }
            if (row == 0)
            {
                string empty = !queryActive ? "No query yet · click a preset or press Enter in the field." :
                    queryHits.Count == 0 ? "Waiting for CLIP embeddings of observed object crops." :
                    $"NO RESULT ABOVE {MatchCosine:0.000}";
                Fill(new Rect(x, 318, w, 45), InkCard);
                Fill(new Rect(x, 318, 3, 45), queryHits.Count == 0 ? TextMuted : Warn);
                GUI.Label(new Rect(x + 13, 322, w - 22, 20), empty, Style(12, true, queryHits.Count == 0 ? TextDim : Warn));
                GUI.Label(new Rect(x + 13, 341, w - 22, 19), queryActive && queryHits.Count > 0 ? $"Best cosine {queryHits[0].cosine:0.000}; low scores are allowed to return nothing." : queryMessage, tiny);
            }
            else
            {
                GUI.Label(new Rect(x, 494, w, 18), $"{MatchedObjectCount} matched · {EmbeddedObjectCount} embedded · maximum {MaxTopK} rows shown · click a row", tiny);
            }

            DrawSection("SELECTED EVIDENCE  /  FIRST-PERSON OBSERVATION", x, 518, w);
            Fill(new Rect(x, 543, w, 153), InkCard);
            var selected = SelectedObjectId != 0 ? Map.FindObject(SelectedObjectId) : null;
            if (selected != null)
            {
                var cropRect = new Rect(x + 9, 553, 172, 132);
                Fill(new Rect(cropRect.x - 1, cropRect.y - 1, cropRect.width + 2, cropRect.height + 2), InkLine);
                Fill(new Rect(cropRect.x, cropRect.y, cropRect.width, cropRect.height), new Color(0.035f, 0.055f, 0.08f, 1f));
                var texture = EnsureSelectedCropTexture(selected);
                if (texture != null) GUI.DrawTexture(Fit(new Rect(cropRect.x + 3, cropRect.y + 3, cropRect.width - 6, cropRect.height - 6), (float)texture.width / texture.height), texture, ScaleMode.StretchToFill, true);
                float tx = x + 193f, tw = w - 201f;
                GUI.Label(new Rect(tx, 551, tw, 22), "#" + selected.instanceId + "  " + selected.groundTruthLabel, bodyBold);
                float cosine = selected.querySimilarity;
                GUI.Label(new Rect(tx, 576, tw, 27), queryActive ? cosine.ToString("0.000", CultureInfo.InvariantCulture) : "not queried", Style(20, true, queryActive ? MapVisualizer.SimilarityColor(displaySimilarities.TryGetValue(selected.instanceId, out float sv) ? sv : 0f) : TextDim));
                GUI.Label(new Rect(tx, 604, tw, 17), "cosine · not probability", Style(10, false, TextDim));
                GUI.Label(new Rect(tx, 623, tw, 18), $"seen {selected.observations}× · {selected.totalPixels:N0} px", tiny);
                Vector3 size = selected.Size;
                GUI.Label(new Rect(tx, 641, tw, 18), $"3D {size.x:0.00}×{size.y:0.00}×{size.z:0.00} m", tiny);
                GUI.Label(new Rect(tx, 660, tw, 18), "GT label shown, never sent to CLIP", tiny);
            }
            else
            {
                GUI.Label(new Rect(x + 15, 565, w - 30, 22), "No matched object selected", bodyBold);
                GUI.Label(new Rect(x + 15, 593, w - 34, 72), "A row appears only when an observed object's CLIP crop embedding is available and its cosine clears the threshold. The map does not list unseen objects.", wrapStyle);
            }

            DrawLegend(x, 711, w);
        }

        private static string rankLabel(ushort id, List<QueryHit> hits, int rank)
        {
            return id.ToString();
        }

        private void DrawLegend(float x, float y, float w)
        {
            const int segments = 36;
            float barWidth = 226f;
            for (int i = 0; i < segments; i++)
            {
                Fill(new Rect(x + i * barWidth / segments, y, barWidth / segments + 0.3f, 9f), MapVisualizer.SimilarityColor(i / (float)(segments - 1)));
            }
            GUI.Label(new Rect(x, y + 11, 80, 18), $"LOW {LowCosine:0.00}", tiny);
            GUI.Label(new Rect(x + 82, y + 11, 80, 18), "COSINE", tiny);
            GUI.Label(new Rect(x + 149, y + 11, 80, 18), $"HIGH {HighCosine:0.00}", tiny);
            GUI.Label(new Rect(x + 236, y - 3, w - 236, 18), "blue → yellow", tinyRight);
            GUI.Label(new Rect(x + 236, y + 11, w - 236, 18), "similarity, not confidence", tinyRight);
        }

        private Texture2D EnsureSelectedCropTexture(ObservedObject selected)
        {
            if (selected == null || selected.cropRgb == null) return null;
            if (selectedCropTexture != null && selectedCropId == selected.instanceId && selectedCropVersion == selected.cropVersion)
                return selectedCropTexture;
            if (selectedCropTexture != null) Destroy(selectedCropTexture);
            selectedCropTexture = TopDownRgbTexture(selected.cropRgb, selected.cropWidth, selected.cropHeight);
            selectedCropId = selected.instanceId;
            selectedCropVersion = selected.cropVersion;
            return selectedCropTexture;
        }

        private static Texture2D TopDownRgbTexture(byte[] topDownRgb, int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false, false) { filterMode = FilterMode.Bilinear };
            var bottomUp = new byte[topDownRgb.Length];
            int rowBytes = width * 3;
            for (int row = 0; row < height; row++)
                Buffer.BlockCopy(topDownRgb, (height - 1 - row) * rowBytes, bottomUp, row * rowBytes, rowBytes);
            texture.LoadRawTextureData(bottomUp);
            texture.Apply(false, false);
            return texture;
        }

        // ---------------------------------------------------------------------------------
        // F9 semantic appendix + export
        // ---------------------------------------------------------------------------------

        public void ExportSemantic(string folder)
        {
            if (Map == null || string.IsNullOrWhiteSpace(folder)) return;
            try
            {
                Directory.CreateDirectory(folder);
                var export = new SemanticExport
                {
                    simulatorFrames = Map.FramesSeen, scopeMinX = Map.ScopeReady ? Map.MinX : 0f,
                    scopeMaxX = Map.ScopeReady ? Map.MaxX : 0f, scopeMinZ = Map.ScopeReady ? Map.MinZ : 0f,
                    scopeMaxZ = Map.ScopeReady ? Map.MaxZ : 0f, gridColumns = Map.Cols, gridRows = Map.Rows,
                    observedFreeAreaSquareMetres = Map.ObservedFreeArea, occupiedCells = Map.OccupiedCellCount,
                    voxels = Map.Voxels.Count
                };
                var objects = new SemanticExportObject[Map.Objects.Count];
                for (int i = 0; i < Map.Objects.Count; i++)
                {
                    var obj = Map.Objects[i];
                    objects[i] = new SemanticExportObject
                    {
                        instanceId = obj.instanceId, semanticClass = obj.category.ToString(), groundTruthLabel = obj.groundTruthLabel,
                        observations = obj.observations, totalVisiblePixels = obj.totalPixels,
                        observedMin = obj.boundsMin, observedMax = obj.boundsMax, clipEmbedded = obj.HasEmbedding,
                        queryCosine = obj.querySimilarity, matched = obj.queryMatched
                    };
                }
                export.objects = objects;
                File.WriteAllText(Path.Combine(folder, "semantic_map.json"), JsonUtility.ToJson(export, true));
                if (Map.ScopeReady)
                {
                    var cells = new byte[Map.CellCount];
                    for (int i = 0; i < cells.Length; i++) cells[i] = (byte)Map.CellStates[i];
                    File.WriteAllBytes(Path.Combine(folder, "occupancy.u8"), cells);
                }
                string cropFolder = Path.Combine(folder, "semantic_objects");
                Directory.CreateDirectory(cropFolder);
                foreach (var obj in Map.Objects)
                {
                    if (obj.cropRgb == null) continue;
                    var texture = TopDownRgbTexture(obj.cropRgb, obj.cropWidth, obj.cropHeight);
                    try { File.WriteAllBytes(Path.Combine(cropFolder, $"object_{obj.instanceId:D5}.png"), texture.EncodeToPNG()); }
                    finally { Destroy(texture); }
                }
                File.WriteAllText(Path.Combine(folder, "semantic_query.json"),
                    JsonUtility.ToJson(new ExportQuery
                    {
                        query = LastQueryText, active = queryActive, threshold = MatchCosine, low = LowCosine, high = HighCosine,
                        error = QueryError, matched = MatchedObjectCount, embedded = EmbeddedObjectCount,
                        terms = LastQueryReply?.terms ?? Array.Empty<string>(), prompts = LastQueryReply?.prompts ?? Array.Empty<string>(),
                        llmUsed = LastQueryReply != null && LastQueryReply.llmUsed,
                        modelStatus = Models != null ? Models.StatusText : "",
                        hits = queryHits.Take(12).Select(hit => new ExportHit
                        {
                            instanceId = hit.obj.instanceId, gtLabel = hit.obj.groundTruthLabel,
                            cosine = hit.cosine, display = hit.display, matched = hit.matched
                        }).ToArray()
                    }, true));
            }
            catch (Exception error)
            {
                Debug.LogWarning("[Pavilion Lab] Semantic export failed: " + error.Message);
            }
        }

        [Serializable]
        private sealed class ExportQuery
        {
            public string query, error, modelStatus;
            public bool active, llmUsed;
            public float threshold, low, high;
            public int matched, embedded;
            public string[] terms, prompts;
            public ExportHit[] hits;
        }

        [Serializable]
        private sealed class ExportHit
        {
            public ushort instanceId;
            public string gtLabel;
            public float cosine, display;
            public bool matched;
        }

        private void OnDestroy()
        {
            Time.timeScale = 1f;
            if (selectedCropTexture != null) Destroy(selectedCropTexture);
            if (demo != null)
            {
                demo.FrameReady -= OnFrameReady;
                demo.RunReset -= OnRunReset;
            }
        }

        // ---------------------------------------------------------------------------------
        // Command-line acceptance run (optional, see README); normal startup never uses it.
        // ---------------------------------------------------------------------------------

        private IEnumerator AutomatedDemo(string folder)
        {
            Directory.CreateDirectory(folder);
            automationRunning = true;
            // This routine is intentionally light: it invokes the same UI actions and waits
            // for the same map states that an operator sees. No scene objects are queried.
            yield return new WaitForSecondsRealtime(1.3f);
            while (demo.LatestFrame == null && Time.realtimeSinceStartup < 30f) yield return new WaitForSecondsRealtime(0.2f);
            if (demo.LatestFrame == null) { File.WriteAllText(Path.Combine(folder, "result.txt"), "FAIL no_frame"); Application.Quit(2); yield break; }
            AddExplorerLog("AUTO acceptance · observed frames only");

            // Wait briefly for CLIP image indexing once exploration has collected objects.
            SetMode(LabView.Explore);
            SetSpeed(4);
            yield return new WaitForSecondsRealtime(0.2f);
            StartExploration();
            float firstPlanDeadline = Time.realtimeSinceStartup + 3f;
            while (exploring && currentPlan == null && Time.realtimeSinceStartup < firstPlanDeadline) yield return null;
            yield return new WaitForSecondsRealtime(1.2f);
            yield return CaptureRoutine(Path.Combine(folder, "02_explore_running.png"));
            float wallLimit = Time.realtimeSinceStartup + 150f;
            while (exploring && Time.realtimeSinceStartup < wallLimit) yield return new WaitForSecondsRealtime(0.5f);
            bool reachedComplete = Phase == ExplorerPhase.Complete || Phase == ExplorerPhase.Blocked;
            if (!reachedComplete)
            {
                File.WriteAllText(Path.Combine(folder, "result.txt"), "FAIL exploration phase=" + Phase + " pos=" + robot.Position + " fps=" + (1f / Mathf.Max(0.0001f, Time.smoothDeltaTime)));
                yield return CaptureRoutine(Path.Combine(folder, "failure.png"));
                ExportSemantic(Path.Combine(folder, "failure_map"));
                Application.Quit(3);
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.35f);
            yield return CaptureRoutine(Path.Combine(folder, "03_explore_finished.png"));
            SetMode(LabView.Map);
            yield return new WaitForSecondsRealtime(0.25f);
            yield return CaptureRoutine(Path.Combine(folder, "01_map.png"));
            SetMode(LabView.Query);
            yield return new WaitForSecondsRealtime(0.2f);

            // Wait for embeddings, unless the optional sidecar is unavailable.
            float embedDeadline = Time.realtimeSinceStartup + 40f;
            while (Models != null && Models.ServiceReady && EmbeddedObjectCount < Map.Objects.Count && Time.realtimeSinceStartup < embedDeadline)
                yield return new WaitForSecondsRealtime(0.25f);

            string[] queries = { "椅子", "table", "display stand" };
            foreach (string query in queries)
            {
                queryInput = query;
                RunQuery(query);
                float deadline = Time.realtimeSinceStartup + 30f;
                while (Models.QueryPending && Time.realtimeSinceStartup < deadline) yield return new WaitForSecondsRealtime(0.1f);
                yield return new WaitForSecondsRealtime(0.2f);
                queryInput = query;
                string safe = query == "椅子" ? "chair_zh" : query == "display stand" ? "display_stand" : query;
                yield return CaptureRoutine(Path.Combine(folder, "04_query_" + safe + ".png"));
            }

            // Also prove the manual tab remains functional and F9-style appendix export works.
            SetMode(LabView.Manual);
            yield return new WaitForSecondsRealtime(0.2f);
            demo.ResetRun();
            yield return new WaitForSecondsRealtime(0.55f);
            yield return CaptureRoutine(Path.Combine(folder, "05_manual_preserved.png"));
            demo.ExportSnapshotFromButton();
            string summary = $"{(reachedComplete ? "PASS" : "FAIL")} exploration={Phase} frames={Map.FramesSeen} voxels={Map.Voxels.Count} objects={Map.Objects.Count} embedded={EmbeddedObjectCount} matched={MatchedObjectCount} query=\"{LastQueryText}\" timeScale={Time.timeScale}";
            File.WriteAllText(Path.Combine(folder, "result.txt"), summary);
            Debug.Log("[Pavilion Lab] AUTO " + summary);
            yield return new WaitForSecondsRealtime(0.4f);
            Application.Quit(0);
        }

        private IEnumerator CaptureRoutine(string path)
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full) ?? Application.persistentDataPath);
            try { if (File.Exists(full)) File.Delete(full); }
            catch (Exception error) { Debug.LogWarning("[Pavilion Lab] Could not clear old screenshot: " + error.Message); }
            yield return new WaitForEndOfFrame();
            try { ScreenCapture.CaptureScreenshot(full); }
            catch (Exception error) { Debug.LogWarning("[Pavilion Lab] Screenshot failed: " + error.Message); yield break; }
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!File.Exists(full) && Time.realtimeSinceStartup < deadline) yield return null;
            // The file appears at the end of the capture frame; wait one more
            // rendered frame so the next UI state change cannot race the save.
            yield return new WaitForEndOfFrame();
            yield return null;
        }
    }
}
