using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PavilionLab
{
    /// <summary>Renders only what ObservedSemanticMap has accumulated. Never inspects scene objects.</summary>
    public sealed class MapVisualizer : MonoBehaviour
    {
        private const int MapLayer = 9;
        private ObservedSemanticMap map;
        private Mesh mesh;
        private Material voxelMaterial, lineMaterial, alwaysMaterial, selectedMaterial;
        private readonly List<Vector3> vertexBuffer = new(65536);
        private readonly List<Color> colorBuffer = new(65536);
        private readonly List<int> indexBuffer = new(65536);
        private readonly Dictionary<ushort, LineRenderer> boxes = new();
        private readonly List<Vector3> trailPoints = new();
        private LineRenderer trailLine, selectedLine, gridLine, scopeLine, pathLine, targetLine, frontierLine, frontierAlwaysLine, robotMarker;
        private bool hasScope;
        private float scopeMinX, scopeMinZ, scopeMaxX, scopeMaxZ;
        private int lastVoxelRevision = -1;
        private bool lastQueryActive;
        private int lastScoreSignature;
        private readonly Dictionary<ushort, Color> boxColors = new();

        public static Color SimilarityColor(float value)
        {
            float t = Mathf.Clamp01(value);
            Color low = new Color(0.12f, 0.30f, 0.94f, 1f);
            Color mid = new Color(0.10f, 0.72f, 0.82f, 1f);
            Color high = new Color(1.00f, 0.83f, 0.17f, 1f);
            return t < 0.5f ? Color.Lerp(low, mid, t * 2f) : Color.Lerp(mid, high, (t - 0.5f) * 2f);
        }

        public void Initialize(ObservedSemanticMap observedMap)
        {
            map = observedMap;
            gameObject.layer = MapLayer;
            voxelMaterial = new Material(Resources.Load<Shader>("VoxelPoints") ?? Shader.Find("Sprites/Default"));
            voxelMaterial.SetFloat("_Size", 0.078f);
            lineMaterial = new Material(Resources.Load<Shader>("VertexColor") ?? Shader.Find("Sprites/Default"));
            alwaysMaterial = new Material(Resources.Load<Shader>("VertexColorAlways") ?? Shader.Find("Sprites/Default"));
            selectedMaterial = new Material(alwaysMaterial);
            mesh = new Mesh { name = "Observed colored voxels (LIVE)", indexFormat = IndexFormat.UInt32 };
            mesh.MarkDynamic();
            var points = new GameObject("Colored voxel splats · observed only");
            points.transform.SetParent(transform, false);
            points.layer = MapLayer;
            points.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = points.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = voxelMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.allowOcclusionWhenDynamic = false;

            selectedLine = MakeLine("Selected object outline", selectedMaterial, 0.055f, false, MapLayer);
            selectedLine.positionCount = 24;
            selectedLine.enabled = false;
            SetColor(selectedLine, new Color(1f, 0.98f, 0.88f, 0.98f));
            trailLine = MakeLine("Observed robot trail", lineMaterial, 0.075f, false, MapLayer);
            gridLine = MakeLine("Scope grid (not observed geometry)", lineMaterial, 0.022f, false, MapLayer);
            scopeLine = MakeLine("Search scope boundary", lineMaterial, 0.05f, false, MapLayer);
            pathLine = MakeLine("A* plan · observed free space", lineMaterial, 0.08f, false, MapLayer);
            frontierLine = MakeLine("Reachable frontier markers", lineMaterial, 0.06f, false, MapLayer);
            frontierAlwaysLine = MakeLine("Frontier marker top", alwaysMaterial, 0.035f, false, MapLayer);
            targetLine = MakeLine("Frontier goal ring", alwaysMaterial, 0.065f, false, MapLayer);
            robotMarker = MakeLine("Robot pose marker", alwaysMaterial, 0.085f, true, MapLayer);
        }

        private LineRenderer MakeLine(string name, Material material, float width, bool closed, int layer)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.layer = layer;
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.loop = closed;
            line.widthMultiplier = width;
            line.startWidth = width;
            line.endWidth = width;
            line.numCornerVertices = 1;
            line.numCapVertices = 1;
            line.alignment = LineAlignment.View;
            line.textureMode = LineTextureMode.Stretch;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.lightProbeUsage = LightProbeUsage.Off;
            line.positionCount = 0;
            return line;
        }

        private static void SetColor(LineRenderer line, Color color)
        {
            line.startColor = color;
            line.endColor = color;
        }

        public void SyncFromMap(Dictionary<ushort, float> displaySimilarity, bool queryActive, ObservedObject selected, int scoreSignature)
        {
            if (map == null) return;
            EnsureScopeVisuals();
            if (lastVoxelRevision != map.VoxelRevision || lastQueryActive != queryActive || lastScoreSignature != scoreSignature)
            {
                RebuildMesh(queryActive, displaySimilarity);
                lastVoxelRevision = map.VoxelRevision;
                lastQueryActive = queryActive;
                lastScoreSignature = scoreSignature;
            }
            SyncBoxes(queryActive, displaySimilarity);
            if (selected != null && map.FindObject(selected.instanceId) != null)
            {
                SetBoxPositions(selectedLine, selected.boundsMin, selected.boundsMax);
                SetColor(selectedLine, new Color(1f, 0.98f, 0.88f, 0.98f));
                selectedLine.enabled = true;
            }
            else selectedLine.enabled = false;
        }

        private void EnsureScopeVisuals()
        {
            if (!map.ScopeReady) return;
            if (hasScope && Mathf.Approximately(scopeMinX, map.MinX) && Mathf.Approximately(scopeMinZ, map.MinZ) &&
                Mathf.Approximately(scopeMaxX, map.MaxX) && Mathf.Approximately(scopeMaxZ, map.MaxZ)) return;
            hasScope = true;
            scopeMinX = map.MinX; scopeMinZ = map.MinZ; scopeMaxX = map.MaxX; scopeMaxZ = map.MaxZ;
            var positions = new List<Vector3>();
            float y = ObservedSemanticMap.FloorY + 0.035f;
            for (int ix = 0; ix <= map.Cols; ix++)
            {
                float x = map.MinX + ix * ObservedSemanticMap.CellSize;
                positions.Add(new Vector3(x, y, map.MinZ));
                positions.Add(new Vector3(x, y, map.MaxZ));
            }
            for (int iz = 0; iz <= map.Rows; iz++)
            {
                float z = map.MinZ + iz * ObservedSemanticMap.CellSize;
                positions.Add(new Vector3(map.MinX, y, z));
                positions.Add(new Vector3(map.MaxX, y, z));
            }
            gridLine.positionCount = positions.Count;
            gridLine.SetPositions(positions.ToArray());
            SetColor(gridLine, new Color(0.15f, 0.27f, 0.41f, 0.28f));
            positions.Clear();
            Vector3 a = new(map.MinX, y + 0.015f, map.MinZ), b = new(map.MaxX, y + 0.015f, map.MinZ);
            Vector3 c = new(map.MaxX, y + 0.015f, map.MaxZ), d = new(map.MinX, y + 0.015f, map.MaxZ);
            positions.AddRange(new[] { a, b, c, d });
            scopeLine.positionCount = 4;
            scopeLine.SetPositions(positions.ToArray());
            scopeLine.loop = true;
            SetColor(scopeLine, new Color(0.20f, 0.55f, 0.66f, 0.62f));
        }

        private void RebuildMesh(bool queryActive, Dictionary<ushort, float> scores)
        {
            vertexBuffer.Clear();
            colorBuffer.Clear();
            indexBuffer.Clear();
            if (map != null)
            {
                var voxels = map.Voxels;
                for (int i = 0; i < voxels.Count; i++)
                {
                    var voxel = voxels[i];
                    Color baseColor = voxel.BaseColor;
                    baseColor.a = 1f;
                    Color color;
                    if (queryActive)
                    {
                        if (voxel.owner != 0 && scores != null && scores.TryGetValue(voxel.owner, out float similarity))
                        {
                            color = SimilarityColor(similarity);
                            color = Color.Lerp(color, baseColor, 0.10f);
                        }
                        else
                        {
                            float gray = baseColor.grayscale;
                            color = new Color(gray * 0.28f + 0.045f, gray * 0.34f + 0.06f, gray * 0.43f + 0.08f, 1f);
                        }
                    }
                    else
                    {
                        color = Color.Lerp(baseColor, new Color(1f, 1f, 1f, 1f), 0.04f) * 0.94f;
                        color.a = 1f;
                    }
                    vertexBuffer.Add(voxel.position);
                    colorBuffer.Add(color);
                    indexBuffer.Add(i);
                }
                mesh.Clear();
                mesh.indexFormat = IndexFormat.UInt32;
                if (vertexBuffer.Count > 0)
                {
                    mesh.SetVertices(vertexBuffer);
                    mesh.SetColors(colorBuffer);
                    mesh.SetIndices(indexBuffer, MeshTopology.Points, 0, true);
                    mesh.bounds = new Bounds(new Vector3((map.MinX + map.MaxX) * 0.5f, 1.6f, (map.MinZ + map.MaxZ) * 0.5f),
                        new Vector3(map.MaxX - map.MinX + 2f, 8f, map.MaxZ - map.MinZ + 2f));
                }
                else mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 0.01f);
            }
        }

        private void SyncBoxes(bool queryActive, Dictionary<ushort, float> scores)
        {
            var wanted = new HashSet<ushort>();
            foreach (var obj in map.Objects)
            {
                wanted.Add(obj.instanceId);
                if (!boxes.TryGetValue(obj.instanceId, out var line))
                {
                    line = MakeLine("Object node #" + obj.instanceId, lineMaterial, 0.028f, false, MapLayer);
                    line.positionCount = 24;
                    boxes.Add(obj.instanceId, line);
                }
                SetBoxPositions(line, obj.boundsMin, obj.boundsMax);
                Color color;
                if (queryActive)
                {
                    color = scores != null && scores.TryGetValue(obj.instanceId, out float similarity)
                        ? SimilarityColor(similarity)
                        : new Color(0.27f, 0.37f, 0.51f, 0.52f);
                }
                else color = SemanticIndex.Palette[(int)obj.category];
                color.a = queryActive ? 0.95f : 0.86f;
                SetColor(line, color);
                boxColors[obj.instanceId] = color;
                line.enabled = true;
            }
            if (boxes.Count != wanted.Count)
            {
                var remove = new List<ushort>();
                foreach (var pair in boxes) if (!wanted.Contains(pair.Key)) remove.Add(pair.Key);
                foreach (ushort id in remove)
                {
                    Destroy(boxes[id].gameObject);
                    boxes.Remove(id);
                    boxColors.Remove(id);
                }
            }
        }

        private static readonly int[] EdgeOrder = { 0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7 };

        private static void SetBoxPositions(LineRenderer line, Vector3 min, Vector3 max)
        {
            const float pad = 0.035f;
            Vector3 center = (min + max) * 0.5f;
            Vector3 half = Vector3.Max((max - min) * 0.5f + Vector3.one * pad, Vector3.one * 0.085f);
            Vector3 lo = center - half, hi = center + half;
            var corners = new[]
            {
                new Vector3(lo.x, lo.y, lo.z), new Vector3(hi.x, lo.y, lo.z),
                new Vector3(lo.x, hi.y, lo.z), new Vector3(hi.x, hi.y, lo.z),
                new Vector3(lo.x, lo.y, hi.z), new Vector3(hi.x, lo.y, hi.z),
                new Vector3(lo.x, hi.y, hi.z), new Vector3(hi.x, hi.y, hi.z)
            };
            for (int i = 0; i < EdgeOrder.Length; i++) line.SetPosition(i, corners[EdgeOrder[i]]);
        }

        public void SetExplorationOverlay(Vector3[] path, Vector3 goal, bool hasGoal, IList<Vector3> frontierCenters)
        {
            if (path != null && path.Length > 1)
            {
                var positions = new Vector3[path.Length];
                for (int i = 0; i < path.Length; i++) positions[i] = new Vector3(path[i].x, ObservedSemanticMap.FloorY + 0.10f, path[i].z);
                pathLine.positionCount = positions.Length;
                pathLine.SetPositions(positions);
                SetColor(pathLine, new Color(1f, 0.69f, 0.24f, 0.92f));
            }
            else pathLine.positionCount = 0;

            if (hasGoal)
            {
                float y = ObservedSemanticMap.FloorY + 0.12f;
                var ring = new Vector3[25];
                for (int i = 0; i < ring.Length; i++)
                {
                    float angle = i / 24f * Mathf.PI * 2f;
                    ring[i] = new Vector3(goal.x + Mathf.Cos(angle) * 0.30f, y, goal.z + Mathf.Sin(angle) * 0.30f);
                }
                targetLine.positionCount = ring.Length;
                targetLine.SetPositions(ring);
                SetColor(targetLine, new Color(0.38f, 1f, 0.87f, 0.95f));
            }
            else targetLine.positionCount = 0;

            int count = frontierCenters == null ? 0 : Mathf.Min(frontierCenters.Count, 80);
            var marks = new Vector3[count * 4];
            var marksAlways = new Vector3[count * 2];
            float markY = ObservedSemanticMap.FloorY + 0.09f;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = frontierCenters[i];
                marks[i * 4] = new Vector3(p.x - 0.18f, markY, p.z);
                marks[i * 4 + 1] = new Vector3(p.x + 0.18f, markY, p.z);
                marks[i * 4 + 2] = new Vector3(p.x, markY, p.z - 0.18f);
                marks[i * 4 + 3] = new Vector3(p.x, markY, p.z + 0.18f);
                marksAlways[i * 2] = new Vector3(p.x, markY + 0.10f, p.z);
                marksAlways[i * 2 + 1] = new Vector3(p.x + 0.07f, markY + 0.10f, p.z);
            }
            if (count > 0)
            {
                frontierLine.positionCount = marks.Length;
                frontierLine.SetPositions(marks);
                SetColor(frontierLine, new Color(0.2f, 0.86f, 0.9f, 0.82f));
                frontierAlwaysLine.positionCount = marksAlways.Length;
                frontierAlwaysLine.SetPositions(marksAlways);
                SetColor(frontierAlwaysLine, new Color(0.48f, 1f, 0.93f, 0.90f));
            }
            else
            {
                frontierLine.positionCount = 0;
                frontierAlwaysLine.positionCount = 0;
            }
        }

        public void AddTrailPoint(Vector3 point)
        {
            if (trailPoints.Count > 0 && (trailPoints[^1] - point).sqrMagnitude < 0.12f * 0.12f) return;
            trailPoints.Add(point);
            trailLine.positionCount = trailPoints.Count;
            for (int i = 0; i < trailPoints.Count; i++) trailLine.SetPosition(i, new Vector3(trailPoints[i].x, ObservedSemanticMap.FloorY + 0.13f, trailPoints[i].z));
            SetColor(trailLine, new Color(0.22f, 0.95f, 0.86f, 0.90f));
        }

        public void ClearTrail() { trailPoints.Clear(); trailLine.positionCount = 0; }

        public void SetRobotMarker(Vector3 position, Vector3 forward)
        {
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float y = Mathf.Max(position.y + 0.42f, 1.34f);
            Vector3 center = new Vector3(position.x, y, position.z);
            robotMarker.positionCount = 4;
            robotMarker.SetPosition(0, center + forward * 0.33f);
            robotMarker.SetPosition(1, center - forward * 0.18f - right * 0.21f);
            robotMarker.SetPosition(2, center - forward * 0.18f + right * 0.21f);
            robotMarker.SetPosition(3, center + forward * 0.33f);
            SetColor(robotMarker, new Color(0.44f, 1f, 0.94f, 1f));
        }

        public void ResetForMapClear()
        {
            foreach (var pair in boxes) Destroy(pair.Value.gameObject);
            boxes.Clear();
            boxColors.Clear();
            ClearTrail();
            SetExplorationOverlay(null, Vector3.zero, false, null);
            selectedLine.positionCount = 0;
            selectedLine.enabled = false;
            lastVoxelRevision = -1;
            lastScoreSignature = 0;
            lastQueryActive = false;
        }

        private void OnDestroy()
        {
            if (mesh) Destroy(mesh);
            if (voxelMaterial) Destroy(voxelMaterial);
            if (lineMaterial) Destroy(lineMaterial);
            if (alwaysMaterial) Destroy(alwaysMaterial);
            if (selectedMaterial) Destroy(selectedMaterial);
        }
    }
}
