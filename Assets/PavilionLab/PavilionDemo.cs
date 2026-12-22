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
    public sealed class PavilionDemo : MonoBehaviour
    {
        [SerializeField] private RobotDogController robot;
        [SerializeField] private Camera followCamera;
        [SerializeField] private Shader sensorShader;
        [SerializeField] private Material trailMaterial;
        [SerializeField, Range(1, 15)] private int sensorHz = 5;

        private readonly List<PoseSample> trajectory = new();
        private readonly List<Rect> drawnLabels = new(6);
        private RgbdCapture sensor;
        private LineRenderer trail;
        private Texture2D pixel;
        private GUIStyle heading, subtitle, small, number, badge;
        private PavilionSemanticLab semanticLab;
        private double nextCaptureSimTime;
        private float travelled;
        private int sequence;
        private Vector3 startPosition;
        private Quaternion startRotation;
        private string notice = "F9  Export a synchronized sample";
        private bool smoothFollow;

        public RobotPlatform Robot => robot;
        public RgbdFrame LatestFrame { get; private set; }
        public event Action<RgbdFrame> FrameReady;
        public event Action RunReset;
        public Texture2D RgbTexture => sensor?.Rgb;
        public Texture2D DepthTexture => sensor?.Depth;
        public Texture2D ClassTexture => sensor?.Classes;
        public Camera FollowCamera => followCamera;
        public float Travelled => travelled;
        public int PoseCount => trajectory.Count;
        public string Notice => notice;
        public bool IsEditingText => semanticLab != null && semanticLab.IsEditingText;

        [Serializable]
        private struct PoseSample
        {
            public double seconds;
            public Vector3 position;
            public Quaternion rotation;
        }

        [Serializable]
        private sealed class ExportMetadata
        {
            public int schemaVersion = 1;
            public string source = "simulation_ground_truth";
            public string rawRowOrder = "bottom_left";
            public int width = RgbdFrame.Width, height = RgbdFrame.Height;
            public float nearMetres = RgbdFrame.NearMetres, farMetres = RgbdFrame.FarMetres;
            public float rgbFarMetres = RgbdFrame.RgbFarMetres;
            public int sequence;
            public double seconds;
            public float fx, fy, cx, cy;
            public Vector3 cameraPosition, robotPosition;
            public Quaternion cameraRotation, robotRotation;
            public string[] classes;
            public Detection[] detections;
        }

        private void Start()
        {
            startPosition = robot.Position;
            startRotation = robot.transform.rotation;
            robot.SetStanding(true);
            var camera = robot.EnsureOnboardCamera();
            camera.enabled = false;
            // Layer 7 is the robot/trail and layer 9 is the semantic map overlay;
            // neither may contaminate the first-person RGB observation.
            camera.cullingMask &= ~((1 << 7) | (1 << 9));
            var labels = new SemanticIndex(gameObject.scene);
            string smokePath = ArgumentAfter("-pavilionSmoke");
            try { sensor = new RgbdCapture(camera, labels, sensorShader); }
            catch (InvalidOperationException error)
            {
                notice = error.Message;
                Debug.LogError(error);
                if (smokePath != null) Application.Quit(1);
            }
            trail = new GameObject("Trajectory · world space").AddComponent<LineRenderer>();
            trail.transform.SetParent(transform, false);
            trail.sharedMaterial = trailMaterial;
            trail.startColor = trail.endColor = new Color(0.15f, 0.92f, 0.87f);
            trail.startWidth = trail.endWidth = 0.053f;
            trail.numCornerVertices = 3;
            trail.numCapVertices = 3;
            trail.useWorldSpace = true;
            trail.gameObject.layer = 7;
            AddPose(true);
            UpdateFollow();
            semanticLab = gameObject.AddComponent<PavilionSemanticLab>();
            semanticLab.Initialize(this, robot);
            if (smokePath != null && sensor != null) StartCoroutine(Smoke(smokePath));
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.R) && !IsEditingText && (semanticLab == null || !semanticLab.AutomationInputLocked)) ResetRun();
            if (Input.GetKeyDown(KeyCode.F9)) ExportSnapshotFromButton();
        }

        /// <summary>F9 and the HUD button share this export; the original capture schema is unchanged.</summary>
        public void ExportSnapshotFromButton()
        {
            if (LatestFrame == null)
            {
                notice = "No sensor frame to export yet";
                return;
            }
            try
            {
                string folder = Path.Combine(Application.persistentDataPath, "Captures", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                Export(folder);
                notice = "Saved capture · " + Path.GetFileName(folder);
                Debug.Log("[Pavilion Lab] Capture: " + folder);
            }
            catch (IOException error) { notice = error.Message; Debug.LogException(error); }
            catch (UnauthorizedAccessException error) { notice = error.Message; Debug.LogException(error); }
        }

        private void LateUpdate()
        {
            if (!trail) return;
            UpdateFollow();
            AddPose(false);
            if (sensor == null || Time.timeAsDouble < nextCaptureSimTime) return;
            // Schedule in simulation time, not wall time, so x2/x4 speed keeps the
            // same 5 Hz spatial sampling relative to robot motion.
            nextCaptureSimTime = Time.timeAsDouble + 1.0 / sensorHz;
            LatestFrame = sensor.Capture(++sequence, robot.transform, robot.Position);
            FrameReady?.Invoke(LatestFrame);
        }

        public void ResetRun()
        {
            robot.ResetPlatform(startPosition, startRotation);
            robot.SetStanding(true);
            trajectory.Clear();
            travelled = 0;
            trail.positionCount = 0;
            AddPose(true);
            smoothFollow = false;
            nextCaptureSimTime = 0;
            RunReset?.Invoke();
        }

        private void AddPose(bool force)
        {
            var sample = new PoseSample { seconds = Time.timeAsDouble, position = robot.Position, rotation = robot.transform.rotation };
            if (trajectory.Count != 0)
            {
                float distance = Vector3.Distance(sample.position, trajectory[^1].position);
                if (!force && distance < 0.12f) return;
                travelled += distance;
            }
            trajectory.Add(sample);
            trail.positionCount = trajectory.Count;
            trail.SetPosition(trajectory.Count - 1, sample.position - Vector3.up * 0.37f);
        }

        private void UpdateFollow()
        {
            Vector3 forward = robot.PlanarForward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 target = robot.Position + Vector3.up * 0.22f + forward * 1.35f;
            Vector3 position = robot.Position - forward * 3.1f + Vector3.up * 2.0f + right * 0.75f;
            Vector3 arm = position - target;
            if (Physics.SphereCast(target, 0.12f, arm.normalized, out var barrier, arm.magnitude, ~(1 << 7), QueryTriggerInteraction.Ignore))
                position = target + arm.normalized * Mathf.Max(0.22f, barrier.distance - 0.12f);
            float blend = smoothFollow ? 1f - Mathf.Exp(-10f * Time.unscaledDeltaTime) : 1f;
            Vector3 next = Vector3.Lerp(followCamera.transform.position, position, blend);
            followCamera.transform.SetPositionAndRotation(next, Quaternion.LookRotation(target - next));
            smoothFollow = true;
        }

        private void OnGUI()
        {
            if (semanticLab != null) semanticLab.DrawHud();
        }

        public void DrawManualHud()
        {
            if (Event.current.type != EventType.Repaint) return;
            PrepareStyles();
            float scale = Mathf.Min(Screen.width / 1280f, Screen.height / 800f);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            float width = Screen.width / scale;
            float height = Screen.height / scale;
            float side = 415f;
            float left = width - side;
            followCamera.rect = new Rect(0, 0, left / width, 1);
            var ink = new Color32(10, 19, 31, 255);
            var panel = new Color32(17, 29, 45, 255);
            var mint = new Color32(102, 235, 220, 255);
            Fill(new Rect(0, 0, left, 93), new Color32(9, 19, 32, 232));
            Fill(new Rect(23, 21, 4, 51), mint);
            GUI.Label(new Rect(39, 15, left - 50, 36), "PAVILION LAB", heading);
            GUI.Label(new Rect(40, 52, left - 50, 24), "LITE3  /  EXHIBITION PAVILION  /  MANUAL LAB", subtitle);
            Fill(new Rect(0, height - 89, left, 89), new Color32(9, 19, 32, 235));
            GUI.Label(new Rect(23, height - 79, left - 30, 29), $"{travelled:0.0} m    /    {trajectory.Count} pose samples", number);
            GUI.Label(new Rect(23, height - 49, left - 30, 22), "WASD  Move     Q / E  Turn     SPACE  Stand / lie     R  Reset", small);
            GUI.Label(new Rect(23, height - 26, left - 30, 22), notice, subtitle);

            Fill(new Rect(left, 0, side, height), ink);
            Fill(new Rect(left, 0, 2, height), new Color32(44, 67, 86, 255));
            float x = left + 18;
            GUI.Label(new Rect(x, 12, side - 35, 30), "SENSOR CONSOLE", number);
            GUI.Label(new Rect(x, 41, side - 35, 23), $"SIMULATION GT    /    {sensorHz} Hz target    /    320 x 180", subtitle);
            float rowHeight = Mathf.Min(188f, (height - 224f) / 3f);
            float row = 72;
            if (sensor != null && LatestFrame != null)
            {
                Rect rgb = Panel(x, row, side - 36, rowHeight, "01  RGB  +  VISIBLE BOXES", $"{LatestFrame.detections.Length} instances", sensor.Rgb, panel);
                DrawBoxes(rgb, LatestFrame.detections);
                Panel(x, row + rowHeight + 8, side - 36, rowHeight, "02  METRIC DEPTH", "0.03 - 15 m", sensor.Depth, panel);
                Panel(x, row + 2 * (rowHeight + 8), side - 36, rowHeight, "03  SEMANTIC MASK", "class IDs", sensor.Classes, panel);
            }
            else GUI.Label(new Rect(x, row, side - 36, 24), "Waiting for sensor frame…", small);

            float legendY = row + 3 * (rowHeight + 8);
            for (int index = 1; index < SemanticIndex.Palette.Length; index++)
            {
                int slot = index - 1;
                float legendX = x + slot % 4 * 94;
                float lineY = legendY + slot / 4 * 22;
                Fill(new Rect(legendX, lineY + 6, 9, 9), SemanticIndex.Palette[index]);
                GUI.Label(new Rect(legendX + 13, lineY, 82, 20), ((SemanticClass)index).ToString(), small);
            }
            GUI.Label(new Rect(x, legendY + 51, side - 35, 20), robot ?
                $"POSE   {robot.Position.x:0.00}   {robot.Position.y:0.00}   {robot.Position.z:0.00} m" : string.Empty, subtitle);
            GUI.Label(new Rect(x, legendY + 73, side - 35, 20), LatestFrame != null ?
                $"FRAME  {LatestFrame.sequence:D5}   /   {LatestFrame.seconds:0.00} s   /   {robot.PostureState}" : "FRAME  --", small);
            GUI.matrix = old;
        }

        private Rect Panel(float x, float y, float width, float height, string title, string detail, Texture texture, Color panel)
        {
            Fill(new Rect(x, y, width, height), panel);
            GUI.Label(new Rect(x + 10, y + 2, width - 15, 24), title, small);
            GUI.Label(new Rect(x + width - 109, y + 2, 105, 24), detail, badge);
            float imageHeight = height - 28;
            float imageWidth = imageHeight * RgbdFrame.Width / RgbdFrame.Height;
            var draw = new Rect(x + (width - imageWidth) * 0.5f, y + 25, imageWidth, imageHeight);
            GUI.DrawTexture(draw, texture, ScaleMode.StretchToFill);
            return draw;
        }

        private void DrawBoxes(Rect area, Detection[] detections)
        {
            float ratio = area.width / RgbdFrame.Width;
            drawnLabels.Clear();
            foreach (var box in detections)
            {
                if (box.visiblePixels < 30) continue;
                float left = area.x + box.x * ratio;
                float top = area.yMax - (box.y + box.height) * ratio;
                float width = box.width * ratio;
                float height = box.height * ratio;
                var color = SemanticIndex.Palette[(int)box.category];
                Fill(new Rect(left, top, width, 1.25f), color);
                Fill(new Rect(left, top + height - 1.25f, width, 1.25f), color);
                Fill(new Rect(left, top, 1.25f, height), color);
                Fill(new Rect(left + width - 1.25f, top, 1.25f, height), color);
                if (box.visiblePixels < 155 || drawnLabels.Count >= 6) continue;
                var name = new GUIContent(box.label + " #" + box.instanceId);
                float textWidth = Mathf.Min(badge.CalcSize(name).x + 8, area.width);
                float textX = Mathf.Min(left, area.xMax - textWidth);
                float textY = Mathf.Max(top - 16, area.y);
                var labelRect = new Rect(textX, textY, textWidth, 16);
                if (drawnLabels.Exists(previous => previous.Overlaps(labelRect))) continue;
                drawnLabels.Add(labelRect);
                Fill(labelRect, new Color32(12, 22, 36, 234));
                GUI.Label(new Rect(textX + 3, textY, textWidth, 16), name, badge);
            }
        }

        private void PrepareStyles()
        {
            if (pixel) return;
            pixel = Texture2D.whiteTexture;
            heading = Style(29, true, new Color32(238, 246, 254, 255));
            number = Style(19, true, new Color32(238, 246, 254, 255));
            small = Style(13, false, new Color32(217, 231, 244, 255));
            subtitle = Style(12, true, new Color32(124, 210, 211, 255));
            badge = Style(11, false, new Color32(204, 223, 235, 255));
        }

        private static GUIStyle Style(int size, bool bold, Color color)
        {
            var style = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft };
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

        private void Export(string folder)
        {
            var frame = LatestFrame;
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "rgb.png"), sensor.Rgb.EncodeToPNG());
            File.WriteAllBytes(Path.Combine(folder, "semantic.png"), sensor.Classes.EncodeToPNG());
            File.WriteAllBytes(Path.Combine(folder, "depth_preview.png"), sensor.Depth.EncodeToPNG());
            WriteU16(Path.Combine(folder, "depth_mm.u16"), frame.depthMm);
            WriteU16(Path.Combine(folder, "instances.u16"), frame.instances);
            File.WriteAllBytes(Path.Combine(folder, "classes.u8"), frame.classes);
            var metadata = new ExportMetadata
            {
                sequence = frame.sequence, seconds = frame.seconds, fx = frame.fx, fy = frame.fy, cx = frame.cx, cy = frame.cy,
                cameraPosition = frame.cameraPosition, cameraRotation = frame.cameraRotation,
                robotPosition = frame.robotPosition, robotRotation = frame.robotRotation,
                classes = Enum.GetNames(typeof(SemanticClass)), detections = frame.detections
            };
            File.WriteAllText(Path.Combine(folder, "frame.json"), JsonUtility.ToJson(metadata, true));
            var csv = new StringBuilder("seconds,x_m,y_m,z_m,qx,qy,qz,qw\n");
            foreach (var sample in trajectory)
            {
                var point = sample.position;
                var rotation = sample.rotation;
                csv.AppendLine(FormattableString.Invariant($"{sample.seconds:F5},{point.x:F5},{point.y:F5},{point.z:F5},{rotation.x:F6},{rotation.y:F6},{rotation.z:F6},{rotation.w:F6}"));
            }
            File.WriteAllText(Path.Combine(folder, "trajectory.csv"), csv.ToString());
            semanticLab?.ExportSemantic(folder);
        }

        private static void WriteU16(string path, ushort[] values)
        {
            using var writer = new BinaryWriter(File.Create(path));
            foreach (ushort value in values) writer.Write(value);
        }

        private IEnumerator Smoke(string folder)
        {
            Directory.CreateDirectory(folder);
            robot.SetManualControlEnabled(false);
            yield return new WaitForSeconds(1.1f);
            if (LatestFrame == null) { Application.Quit(2); yield break; }
            Export(Path.Combine(folder, "start"));
            Vector3 before = robot.Position;
            robot.SetControlInput(1f, 0f, 0f);
            yield return new WaitForSeconds(3f);
            robot.StopControl();
            yield return new WaitForSeconds(0.35f);
            float distance = Vector3.Distance(before, robot.Position);
            bool boxesValid = LatestFrame.detections.Length > 0 && LatestFrame.detections.All(box => box.x >= 0 && box.y >= 0 &&
                box.x + box.width <= RgbdFrame.Width && box.y + box.height <= RgbdFrame.Height && box.visiblePixels >= 12);
            bool ok = distance > 0.55f && trajectory.Count > 5 && LatestFrame.sequence > 3 && boxesValid &&
                LatestFrame.depthMm.Count(depth => depth != 0) > 1000 && Mathf.Abs(robot.Position.y - startPosition.y) < 0.2f;
            Export(Path.Combine(folder, "walk"));
            bool visible = CaptureChase(Path.Combine(folder, "chase.png"));
            ok &= visible;
            string result = string.Format(CultureInfo.InvariantCulture,
                "{0} displacement={1:F3}m trajectory={2} frames={3} boxes={4} validDepth={5} chaseRender={6}",
                ok ? "PASS" : "FAIL", distance, trajectory.Count, LatestFrame.sequence, LatestFrame.detections.Length,
                LatestFrame.depthMm.Count(depth => depth != 0), visible);
            File.WriteAllText(Path.Combine(folder, "result.txt"), result);
            Debug.Log("[Pavilion Lab] " + result);
            Application.Quit(ok ? 0 : 1);
        }

        private bool CaptureChase(string path)
        {
            var previous = RenderTexture.active;
            var previousTarget = followCamera.targetTexture;
            Rect previousRect = followCamera.rect;
            var target = RenderTexture.GetTemporary(1000, 900, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                followCamera.targetTexture = target;
                followCamera.rect = new Rect(0, 0, 1, 1);
                followCamera.ResetAspect();
                followCamera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                File.WriteAllBytes(path, image.EncodeToPNG());
                var colors = image.GetRawTextureData<byte>();
                int low = 255, high = 0;
                for (int index = 0; index < colors.Length; index += 127)
                {
                    low = Mathf.Min(low, colors[index]);
                    high = Mathf.Max(high, colors[index]);
                }
                return high - low > 32;
            }
            finally
            {
                followCamera.targetTexture = previousTarget;
                followCamera.rect = previousRect;
                followCamera.ResetAspect();
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Destroy(image);
            }
        }

        private static string ArgumentAfter(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, key);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private void OnDestroy() => sensor?.Dispose();
    }
}
