using System;
using System.Collections.Generic;
using UnityEngine;

namespace PavilionLab
{
    public enum OccupancyState : byte { Unknown = 0, Free = 1, Occupied = 2 }

    public sealed class Voxel
    {
        public Vector3 position;
        public float r, g, b;
        public int count;
        public ushort owner;
        public Color BaseColor => new Color(Mathf.Clamp01(r / count), Mathf.Clamp01(g / count), Mathf.Clamp01(b / count), 1f);
    }

    public sealed class ObservedObject
    {
        public ushort instanceId;
        public SemanticClass category;
        public string groundTruthLabel = "";
        public int observations, totalPixels, lastVisiblePixels;
        public double firstSeenSeconds, lastSeenSeconds;
        public int firstFrame, lastFrame;
        public Vector3 boundsMin, boundsMax;
        public byte[] cropRgb;
        public int cropWidth, cropHeight, cropSourcePixels, cropVersion;
        public float[] embedding;
        public int embeddingVersion;
        public float querySimilarity;
        public bool queryMatched;
        public Vector3 Center => (boundsMin + boundsMax) * 0.5f;
        public Vector3 Size => boundsMax - boundsMin;
        public bool HasEmbedding => embedding != null && embedding.Length > 0;
    }

    public sealed class FrontierCluster
    {
        public readonly List<int> cells = new();
        public Vector3 world;
        public int representativeCell;
    }

    public sealed class ExplorationPlan
    {
        public int[] path;
        public Vector3[] waypoints;
        public int goalCell;
        public float cost;
    }

    /// <summary>
    /// Pure online map: every voxel, cell and object comes from RgbdFrame observations.
    /// The only configured inputs are the finite box in which this demo explores.
    /// </summary>
    public sealed class ObservedSemanticMap
    {
        public const float CellSize = 0.25f;
        public const float VoxelSize = 0.10f;
        public const float FloorY = 0.40f;
        public const int SampleStride = 3;
        // Low plinths and stand bases block the legs even when the body would fit
        // above them. The floor itself is at 0.40 m, so 0.46 m rejects floor hits
        // without letting those shallow obstacles be mistaken for free space.
        private const float ObstacleLowY = FloorY + 0.06f;
        private const float ObstacleHighY = FloorY + 0.96f;
        private const float VisualLowY = FloorY - 0.04f;
        private const float VisualHighY = 3.15f;
        // Three 0.25 m cells (cardinal / diagonal reach at squared radius 10)
        // keep the 0.55 m wide body away from cell corners, not just cell centres.
        private const int ClearanceRadiusCellsSquared = 10;
        private const int ClearanceReachCells = 3;
        private const int FreeEvidenceCap = 24;
        private const int OccupiedEvidenceCap = 36;

        public bool ScopeReady { get; private set; }
        public float MinX { get; private set; }
        public float MaxX { get; private set; }
        public float MinZ { get; private set; }
        public float MaxZ { get; private set; }
        public int Cols { get; private set; }
        public int Rows { get; private set; }
        public int CellCount => Cols * Rows;

        public readonly List<Voxel> Voxels = new();
        public readonly List<ObservedObject> Objects = new();
        public readonly List<FrontierCluster> Frontiers = new();
        public OccupancyState[] CellStates { get; private set; }
        public bool[] SafeCells { get; private set; }

        public int FramesSeen { get; private set; }
        public int VoxelRevision { get; private set; }
        public int ObjectRevision { get; private set; }
        public int PlanningRevision { get; private set; }
        public int OccupiedCellCount { get; private set; }
        public int FreeCellCount { get; private set; }
        public int SafeCellCount { get; private set; }
        public float ObservedFreeArea => FreeCellCount * CellSize * CellSize;
        public int LastFrameSequence { get; private set; }
        public double LastFrameSeconds { get; private set; }
        public Vector3 LastRobotPosition { get; private set; }

        private readonly Dictionary<VoxelKey, Voxel> voxelsByKey = new();
        private readonly Dictionary<ushort, ObservedObject> objectsById = new();
        private int[] freeEvidence, occupiedEvidence, clusterOfCell;
        private byte[] frontierCandidate;
        private bool[] inflated;
        private int[] astarParent, astarGeneration;
        private float[] astarCost;
        private int generation;

        private readonly struct VoxelKey : IEquatable<VoxelKey>
        {
            private readonly int x, y, z;
            public VoxelKey(int x, int y, int z) { this.x = x; this.y = y; this.z = z; }
            public bool Equals(VoxelKey other) => x == other.x && y == other.y && z == other.z;
            public override bool Equals(object obj) => obj is VoxelKey other && Equals(other);
            public override int GetHashCode() => unchecked((x * 73856093) ^ (y * 19349663) ^ (z * 83492791));
        }

        public void InitializeScope(Vector3 robotStart)
        {
            if (ScopeReady) return;
            Cols = 80;
            Rows = 76;
            MinX = robotStart.x - 6.5f;
            MinZ = robotStart.z - 9.5f;
            MaxX = MinX + Cols * CellSize;
            MaxZ = MinZ + Rows * CellSize;
            ScopeReady = true;
            AllocateGrid();
        }

        private void AllocateGrid()
        {
            int count = CellCount;
            freeEvidence = new int[count];
            occupiedEvidence = new int[count];
            CellStates = new OccupancyState[count];
            SafeCells = new bool[count];
            inflated = new bool[count];
            frontierCandidate = new byte[count];
            clusterOfCell = new int[count];
            astarParent = new int[count];
            astarGeneration = new int[count];
            astarCost = new float[count];
        }

        public void ClearAll()
        {
            if (!ScopeReady) return;
            Array.Clear(freeEvidence, 0, freeEvidence.Length);
            Array.Clear(occupiedEvidence, 0, occupiedEvidence.Length);
            Array.Clear(CellStates, 0, CellStates.Length);
            Array.Clear(SafeCells, 0, SafeCells.Length);
            Array.Clear(astarGeneration, 0, astarGeneration.Length);
            generation = 0;
            voxelsByKey.Clear();
            Voxels.Clear();
            objectsById.Clear();
            Objects.Clear();
            Frontiers.Clear();
            FramesSeen = 0;
            OccupiedCellCount = FreeCellCount = SafeCellCount = 0;
            VoxelRevision++;
            ObjectRevision++;
            PlanningRevision++;
        }

        public ObservedObject FindObject(ushort instanceId)
        {
            objectsById.TryGetValue(instanceId, out var value);
            return value;
        }

        public bool ProcessFrame(RgbdFrame frame)
        {
            InitializeScope(frame.robotPosition);
            FramesSeen++;
            LastFrameSequence = frame.sequence;
            LastFrameSeconds = frame.seconds;
            LastRobotPosition = frame.robotPosition;
            AccumulateFrame(frame);
            UpdateObjects(frame);
            RebuildPlanning();
            return true;
        }

        private void AccumulateFrame(RgbdFrame frame)
        {
            int width = RgbdFrame.Width, height = RgbdFrame.Height;
            Vector3 camera = frame.cameraPosition;
            Quaternion rotation = frame.cameraRotation;
            var rgb = frame.rgb;
            var depth = frame.depthMm;
            var instances = frame.instances;
            bool voxelChanged = false;
            MarkRobotFootprint(frame.robotPosition);

            for (int py = 1; py < height; py += SampleStride)
            {
                for (int px = 1; px < width; px += SampleStride)
                {
                    int pixel = py * width + px;
                    ushort millimetres = depth[pixel];
                    if (millimetres == 0) continue;
                    float z = millimetres * 0.001f;
                    if (z < 0.10f || z > RgbdFrame.FarMetres) continue;
                    Vector3 local = new Vector3((px + 0.5f - frame.cx) * z / frame.fx, (py + 0.5f - frame.cy) * z / frame.fy, z);
                    Vector3 world = camera + rotation * local;
                    MarkFreeRay(camera, world);
                    if (InScopeXZ(world.x, world.z, 0f))
                    {
                        if (world.y >= ObstacleLowY && world.y <= ObstacleHighY)
                        {
                            int cell = CellIndexForWorld(world.x, world.z);
                            if (cell >= 0 && occupiedEvidence[cell] < OccupiedEvidenceCap)
                                occupiedEvidence[cell] = Mathf.Min(OccupiedEvidenceCap, occupiedEvidence[cell] + 3);
                        }
                        if (world.y >= VisualLowY && world.y <= VisualHighY)
                        {
                            AddVoxel(world, rgb[pixel * 3] / 255f, rgb[pixel * 3 + 1] / 255f, rgb[pixel * 3 + 2] / 255f, instances[pixel]);
                            voxelChanged = true;
                        }
                    }
                }
            }
            if (voxelChanged) VoxelRevision++;
        }

        private void MarkRobotFootprint(Vector3 robot)
        {
            int cx = Mathf.FloorToInt((robot.x - MinX) / CellSize);
            int cz = Mathf.FloorToInt((robot.z - MinZ) / CellSize);
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int ix = cx + dx, iz = cz + dz;
                if (!InGrid(ix, iz)) continue;
                if ((dx * dx + dz * dz) > 1 && Mathf.Abs(dx) + Mathf.Abs(dz) > 1 && dx != 0 && dz != 0) continue;
                AddFreeEvidence(iz * Cols + ix, 3);
            }
            AddFreeEvidence(ClampCell(cx, cz), 3);
        }

        private int ClampCell(int cx, int cz)
        {
            cx = Mathf.Clamp(cx, 0, Cols - 1);
            cz = Mathf.Clamp(cz, 0, Rows - 1);
            return cz * Cols + cx;
        }

        private bool InGrid(int ix, int iz) => ix >= 0 && ix < Cols && iz >= 0 && iz < Rows;
        private bool InScopeXZ(float x, float z, float margin) =>
            x >= MinX - margin && x <= MaxX + margin && z >= MinZ - margin && z <= MaxZ + margin;

        public int CellIndexForWorld(float x, float z)
        {
            int ix = Mathf.FloorToInt((x - MinX) / CellSize);
            int iz = Mathf.FloorToInt((z - MinZ) / CellSize);
            return InGrid(ix, iz) ? iz * Cols + ix : -1;
        }

        public Vector3 CellCenterWorld(int cell)
        {
            int ix = cell % Cols, iz = cell / Cols;
            return new Vector3(MinX + (ix + 0.5f) * CellSize, FloorY + 0.03f, MinZ + (iz + 0.5f) * CellSize);
        }

        private void MarkFreeRay(Vector3 from, Vector3 to)
        {
            float dx = to.x - from.x, dz = to.z - from.z;
            float distance = Mathf.Sqrt(dx * dx + dz * dz);
            if (distance < CellSize * 0.6f) return;
            float usable = distance - 0.14f;
            float increment = CellSize * 0.45f;
            for (float d = increment * 0.5f; d < usable; d += increment)
            {
                float t = d / distance;
                int cell = CellIndexForWorld(from.x + dx * t, from.z + dz * t);
                if (cell >= 0) AddFreeEvidence(cell, 1);
            }
        }

        private void AddFreeEvidence(int cell, int amount)
        {
            if (freeEvidence[cell] >= FreeEvidenceCap) return;
            freeEvidence[cell] = Mathf.Min(FreeEvidenceCap, freeEvidence[cell] + amount);
        }

        private void AddVoxel(Vector3 world, float r, float g, float b, ushort owner)
        {
            int ix = Mathf.FloorToInt(world.x / VoxelSize);
            int iy = Mathf.FloorToInt(world.y / VoxelSize);
            int iz = Mathf.FloorToInt(world.z / VoxelSize);
            var key = new VoxelKey(ix, iy, iz);
            if (voxelsByKey.TryGetValue(key, out var voxel))
            {
                // Very frequent surface voxels need only a few colour samples; fresh ones
                // continue contributing so later viewpoints can refine their colour.
                if (voxel.count < 16)
                {
                    voxel.r += r; voxel.g += g; voxel.b += b; voxel.count++;
                }
                else if (voxel.count < 64) voxel.count++;
                if (owner != 0) voxel.owner = owner;
                return;
            }
            voxel = new Voxel
            {
                position = new Vector3((ix + 0.5f) * VoxelSize, (iy + 0.5f) * VoxelSize, (iz + 0.5f) * VoxelSize),
                r = r, g = g, b = b, count = 1, owner = owner
            };
            voxelsByKey.Add(key, voxel);
            Voxels.Add(voxel);
        }

        private void UpdateObjects(RgbdFrame frame)
        {
            bool changed = false;
            foreach (var detection in frame.detections)
            {
                if (detection.instanceId == 0) continue;
                bool exists = objectsById.TryGetValue((ushort)detection.instanceId, out var obj);
                Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                int valid = 0;
                int x0 = Mathf.Max(0, detection.x), x1 = Mathf.Min(RgbdFrame.Width, detection.x + detection.width);
                int y0 = Mathf.Max(0, detection.y), y1 = Mathf.Min(RgbdFrame.Height, detection.y + detection.height);
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int pixel = y * RgbdFrame.Width + x;
                    if (frame.instances[pixel] != detection.instanceId || frame.depthMm[pixel] == 0) continue;
                    if (!frame.TryUnproject(x, y, out var point)) continue;
                    if (!InScopeXZ(point.x, point.z, 1.2f)) continue;
                    if (point.y < FloorY - 0.25f || point.y > 4.0f) continue;
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                    valid++;
                }
                if (valid < 3) continue;

                if (!exists)
                {
                    obj = new ObservedObject
                    {
                        instanceId = (ushort)detection.instanceId, category = detection.category, groundTruthLabel = detection.label,
                        firstSeenSeconds = frame.seconds, firstFrame = frame.sequence, boundsMin = min, boundsMax = max
                    };
                    objectsById.Add(obj.instanceId, obj);
                    Objects.Add(obj);
                    changed = true;
                }
                else
                {
                    Vector3 previousMin = obj.boundsMin, previousMax = obj.boundsMax;
                    obj.boundsMin = Vector3.Min(obj.boundsMin, min);
                    obj.boundsMax = Vector3.Max(obj.boundsMax, max);
                    if ((previousMin - obj.boundsMin).sqrMagnitude > 0.0001f || (previousMax - obj.boundsMax).sqrMagnitude > 0.0001f) changed = true;
                }
                obj.lastSeenSeconds = frame.seconds;
                obj.lastFrame = frame.sequence;
                obj.lastVisiblePixels = detection.visiblePixels;
                obj.totalPixels += detection.visiblePixels;
                obj.observations++;
                obj.groundTruthLabel = detection.label;
                obj.category = detection.category;

                bool needCrop = obj.cropRgb == null || detection.visiblePixels > obj.cropSourcePixels * 1.18f + 16;
                if (needCrop)
                {
                    CropObject(frame, detection, obj);
                    obj.cropSourcePixels = detection.visiblePixels;
                    obj.cropVersion++;
                    changed = true;
                }
            }
            if (changed)
            {
                ObjectRevision++;
            }
        }

        private static void CropObject(RgbdFrame frame, Detection detection, ObservedObject obj)
        {
            int pad = Mathf.RoundToInt(Mathf.Max(detection.width, detection.height) * 0.24f) + 4;
            int left = Mathf.Max(0, detection.x - pad);
            int right = Mathf.Min(RgbdFrame.Width, detection.x + detection.width + pad);
            int bottom = Mathf.Max(0, detection.y - pad);
            int top = Mathf.Min(RgbdFrame.Height, detection.y + detection.height + pad);
            int width = right - left, height = top - bottom;
            var crop = new byte[width * height * 3];
            // Stored top-row first (the order PIL and Unity's PNG display expect).
            for (int row = 0; row < height; row++)
            {
                int sourceY = top - 1 - row;
                for (int col = 0; col < width; col++)
                {
                    int sourceX = left + col;
                    int source = sourceY * RgbdFrame.Width + sourceX;
                    int target = (row * width + col) * 3;
                    bool foreground = frame.instances[source] == detection.instanceId && frame.depthMm[source] != 0;
                    if (foreground)
                    {
                        crop[target] = frame.rgb[source * 3];
                        crop[target + 1] = frame.rgb[source * 3 + 1];
                        crop[target + 2] = frame.rgb[source * 3 + 2];
                    }
                    else
                    {
                        // A neutral mid-gray surrounding avoids CLIP reacting to dark
                        // borders or to unrelated background geometry behind the mask.
                        crop[target] = 124; crop[target + 1] = 126; crop[target + 2] = 130;
                    }
                }
            }
            obj.cropRgb = crop;
            obj.cropWidth = width;
            obj.cropHeight = height;
        }

        public void RebuildPlanning()
        {
            if (!ScopeReady) return;
            int count = CellCount;
            OccupiedCellCount = FreeCellCount = SafeCellCount = 0;
            for (int cell = 0; cell < count; cell++)
            {
                OccupancyState state = occupiedEvidence[cell] >= 2 ? OccupancyState.Occupied :
                    freeEvidence[cell] >= 2 ? OccupancyState.Free : OccupancyState.Unknown;
                CellStates[cell] = state;
                if (state == OccupancyState.Occupied) OccupiedCellCount++;
                else if (state == OccupancyState.Free) FreeCellCount++;
                inflated[cell] = false;
                frontierCandidate[cell] = 0;
                clusterOfCell[cell] = -1;
            }

            // Inflate observed occupancy by the robot's body clearance. Unknown cells
            // are not inflated: A* simply never accepts them as traversable.
            for (int iz = 0; iz < Rows; iz++)
            for (int ix = 0; ix < Cols; ix++)
            {
                int cell = iz * Cols + ix;
                if (CellStates[cell] != OccupancyState.Occupied) continue;
                int reach = ClearanceReachCells;
                for (int dz = -reach; dz <= reach; dz++)
                for (int dx = -reach; dx <= reach; dx++)
                {
                    if (dx * dx + dz * dz > ClearanceRadiusCellsSquared) continue;
                    int nx = ix + dx, nz = iz + dz;
                    if (InGrid(nx, nz)) inflated[nz * Cols + nx] = true;
                }
            }

            for (int iz = 1; iz < Rows - 1; iz++)
            for (int ix = 1; ix < Cols - 1; ix++)
            {
                int cell = iz * Cols + ix;
                bool safe = CellStates[cell] == OccupancyState.Free && !inflated[cell];
                SafeCells[cell] = safe;
                if (!safe) continue;
                SafeCellCount++;
                // The outer ring is an artificial plan boundary, never a frontier.
                for (int dz = -1; dz <= 1 && frontierCandidate[cell] == 0; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    if (CellStates[(iz + dz) * Cols + ix + dx] == OccupancyState.Unknown)
                    {
                        frontierCandidate[cell] = 1;
                        break;
                    }
                }
            }

            Frontiers.Clear();
            var queue = new Queue<int>();
            for (int start = 0; start < count; start++)
            {
                if (frontierCandidate[start] == 0 || clusterOfCell[start] >= 0) continue;
                int clusterId = Frontiers.Count;
                var cluster = new FrontierCluster();
                queue.Clear();
                queue.Enqueue(start);
                clusterOfCell[start] = clusterId;
                Vector3 sum = Vector3.zero;
                while (queue.Count > 0)
                {
                    int cell = queue.Dequeue();
                    cluster.cells.Add(cell);
                    sum += CellCenterWorld(cell);
                    int ix = cell % Cols, iz = cell / Cols;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int nx = ix + dx, nz = iz + dz;
                        if (!InGrid(nx, nz)) continue;
                        int next = nz * Cols + nx;
                        if (frontierCandidate[next] == 0 || clusterOfCell[next] >= 0) continue;
                        clusterOfCell[next] = clusterId;
                        queue.Enqueue(next);
                    }
                }
                if (cluster.cells.Count < 2) continue;
                cluster.world = sum / cluster.cells.Count;
                Frontiers.Add(cluster);
            }
            PlanningRevision++;
        }

        /// <summary>
        /// Finds the minimum A* cost frontier that is reachable through observed free,
        /// clearance-satisfying cells. Unknown space is never assumed traversable.
        /// </summary>
        public bool FindExplorationPlan(Vector3 robotPosition, HashSet<int> avoidedGoals, int preferredGoalCell, out ExplorationPlan result)
        {
            result = null;
            if (!ScopeReady || Frontiers.Count == 0) return false;
            int startCell = NearestSafeCell(robotPosition, 6);
            if (startCell < 0) return false;
            // Keep the committed frontier until it is reached or observed away.
            // Re-selecting the nearest frontier every tick makes the robot dither
            // between two equally close boundaries as the map grows.
            if (preferredGoalCell >= 0 && preferredGoalCell < CellCount &&
                frontierCandidate[preferredGoalCell] != 0 && SafeCells[preferredGoalCell] &&
                (avoidedGoals == null || !avoidedGoals.Contains(preferredGoalCell)))
            {
                var committedPath = AStar(startCell, preferredGoalCell);
                if (committedPath != null && committedPath.Count > 0)
                {
                    result = MakePlan(committedPath, preferredGoalCell);
                    return true;
                }
            }
            float bestCost = float.PositiveInfinity;
            var bestPath = (List<int>)null;
            int bestGoal = -1, sx = startCell % Cols, sz = startCell / Cols;

            foreach (var frontier in Frontiers)
            {
                int representative = -1;
                int bestDistance = int.MaxValue;
                foreach (int cell in frontier.cells)
                {
                    if (avoidedGoals != null && avoidedGoals.Contains(cell)) continue;
                    int dx = cell % Cols - sx, dz = cell / Cols - sz;
                    int distance = dx * dx + dz * dz;
                    // The frontier under the robot itself is not a navigation target.
                    // Requiring a little separation prevents one-cell/no-motion plans.
                    if (distance < 9) continue;
                    if (distance >= bestDistance) continue;
                    bestDistance = distance;
                    representative = cell;
                }
                if (representative < 0) continue;
                var path = AStar(startCell, representative);
                if (path == null) continue;
                if (path.Count < 3) continue;
                float cost = PathCost(path);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestPath = path;
                    bestGoal = representative;
                }
            }
            if (bestPath == null) return false;
            result = MakePlan(bestPath, bestGoal);
            return true;
        }

        private ExplorationPlan MakePlan(List<int> path, int goalCell)
        {
            var plan = new ExplorationPlan { path = path.ToArray(), goalCell = goalCell, cost = PathCost(path) };
            var waypoints = new List<Vector3>(path.Count);
            foreach (int cell in path) waypoints.Add(CellCenterWorld(cell));
            plan.waypoints = waypoints.ToArray();
            return plan;
        }

        private float PathCost(List<int> path)
        {
            float cost = 0f;
            for (int i = 1; i < path.Count; i++)
            {
                int ax = path[i - 1] % Cols, az = path[i - 1] / Cols, bx = path[i] % Cols, bz = path[i] / Cols;
                cost += (ax != bx && az != bz) ? 1.41421356f : 1f;
            }
            return cost;
        }

        public int NearestSafeCell(Vector3 position, int maxRadius)
        {
            int cx = Mathf.FloorToInt((position.x - MinX) / CellSize);
            int cz = Mathf.FloorToInt((position.z - MinZ) / CellSize);
            int best = -1, bestDistance = int.MaxValue;
            for (int radius = 0; radius <= maxRadius; radius++)
            {
                for (int dz = -radius; dz <= radius; dz++)
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != radius) continue;
                    int ix = cx + dx, iz = cz + dz;
                    if (!InGrid(ix, iz)) continue;
                    int cell = iz * Cols + ix;
                    if (!SafeCells[cell]) continue;
                    int distance = dx * dx + dz * dz;
                    if (distance < bestDistance) { bestDistance = distance; best = cell; }
                }
                if (best >= 0) return best;
            }
            return best;
        }

        public bool HasSafeLineOfSight(Vector3 from, Vector3 to)
        {
            float dx = to.x - from.x, dz = to.z - from.z;
            float distance = Mathf.Sqrt(dx * dx + dz * dz);
            int steps = Mathf.CeilToInt(distance / (CellSize * 0.25f));
            int previous = -1;
            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? 0f : i / (float)steps;
                int cell = CellIndexForWorld(from.x + dx * t, from.z + dz * t);
                if (cell < 0 || !SafeCells[cell]) return false;
                if (previous >= 0 && previous != cell)
                {
                    int px = previous % Cols, pz = previous / Cols, nx = cell % Cols, nz = cell / Cols;
                    if (px != nx && pz != nz && (!SafeCells[pz * Cols + nx] || !SafeCells[nz * Cols + px])) return false;
                }
                previous = cell;
            }
            return true;
        }

        private List<int> AStar(int start, int goal)
        {
            if (start == goal) return new List<int> { start };
            generation++;
            if (generation >= int.MaxValue) { Array.Clear(astarGeneration, 0, astarGeneration.Length); generation = 1; }
            var open = new MinHeap();
            astarGeneration[start] = generation;
            astarCost[start] = 0f;
            astarParent[start] = -1;
            open.Push(Heuristic(start, goal), start);
            int expansions = 0;
            while (open.Count > 0)
            {
                int current = open.Pop();
                if (astarGeneration[current] != generation) continue;
                if (current == goal) break;
                if (++expansions > CellCount * 2) break;
                int cx = current % Cols, cz = current / Cols;
                for (int direction = 0; direction < 8; direction++)
                {
                    int dx = Dx[direction], dz = Dz[direction];
                    int nx = cx + dx, nz = cz + dz;
                    if (nx < 1 || nx >= Cols - 1 || nz < 1 || nz >= Rows - 1) continue;
                    int next = nz * Cols + nx;
                    if (!SafeCells[next]) continue;
                    if (direction >= 4 && (!SafeCells[cz * Cols + nx] || !SafeCells[nz * Cols + cx])) continue;
                    float step = direction >= 4 ? 1.41421356f : 1f;
                    float nextCost = astarCost[current] + step;
                    if (astarGeneration[next] == generation && nextCost >= astarCost[next]) continue;
                    astarGeneration[next] = generation;
                    astarCost[next] = nextCost;
                    astarParent[next] = current;
                    open.Push(nextCost + Heuristic(next, goal), next);
                }
            }
            if (astarGeneration[goal] != generation) return null;
            var reversed = new List<int>();
            for (int cell = goal; cell >= 0; cell = astarParent[cell])
            {
                reversed.Add(cell);
                if (cell == start) break;
            }
            reversed.Reverse();
            return reversed[0] == start ? reversed : null;
        }

        private static readonly int[] Dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dz = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private float Heuristic(int cell, int goal)
        {
            int dx = Mathf.Abs(cell % Cols - goal % Cols), dz = Mathf.Abs(cell / Cols - goal / Cols);
            return Mathf.Max(dx, dz) + 0.41421356f * Mathf.Min(dx, dz);
        }

        private sealed class MinHeap
        {
            private readonly List<(float score, int cell)> items = new();
            public int Count => items.Count;
            public void Push(float score, int cell)
            {
                items.Add((score, cell));
                int index = items.Count - 1;
                while (index > 0)
                {
                    int parent = (index - 1) / 2;
                    if (items[parent].score <= items[index].score) break;
                    (items[parent], items[index]) = (items[index], items[parent]);
                    index = parent;
                }
            }
            public int Pop()
            {
                int result = items[0].cell;
                int last = items.Count - 1;
                items[0] = items[last];
                items.RemoveAt(last);
                int index = 0;
                while (true)
                {
                    int left = index * 2 + 1, right = left + 1, smallest = index;
                    if (left < items.Count && items[left].score < items[smallest].score) smallest = left;
                    if (right < items.Count && items[right].score < items[smallest].score) smallest = right;
                    if (smallest == index) break;
                    (items[smallest], items[index]) = (items[index], items[smallest]);
                    index = smallest;
                }
                return result;
            }
        }
    }
}
