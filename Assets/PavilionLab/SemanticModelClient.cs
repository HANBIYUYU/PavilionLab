using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using Debug = UnityEngine.Debug;

namespace PavilionLab
{
    /// <summary>
    /// Optional loopback client for Tools/SemanticService. CLIP only ever receives
    /// observed RGB crops; Qwen only receives the user's query text.
    /// </summary>
    public sealed class SemanticModelClient : MonoBehaviour
    {
        [Serializable]
        private sealed class HealthPayload
        {
            public bool ok, clipReady, llmReady;
            public string service, clipModel, llmModel, device, error;
            public int dim;
            public float uptimeSeconds;
        }

        [Serializable]
        private sealed class EmbedRequest
        {
            public string rgbBase64;
            public int width, height;
        }

        [Serializable]
        private sealed class EmbeddingReply
        {
            public bool ok, normalized;
            public string error;
            public float[] embedding;
            public int dim;
        }

        [Serializable]
        private sealed class QueryRequest
        {
            public string text;
        }

        [Serializable]
        public sealed class QueryReply
        {
            public bool ok, llmUsed;
            public string input, error, llmError, rawResponse;
            public string[] terms, captions, prompts;
            public float[] flatVectors;
            public int vectorCount, dim;
            public float seconds;
        }

        public bool ServiceReady { get; private set; }
        public bool QueryPending { get; private set; }
        public bool SidecarStartedByUs { get; private set; }
        public string StatusText { get; private set; } = "MODEL SERVICE OFFLINE";
        public string DetailText { get; private set; } = "waiting for optional local service";
        public string LastError { get; private set; } = "";
        public string ClipModel { get; private set; } = "";
        public string LlmModel { get; private set; } = "";
        public string ServiceLogPath { get; private set; } = "";
        public int EmbeddingsCompleted { get; private set; }
        public int EmbeddingFailures { get; private set; }

        private PavilionSemanticLab lab;
        private string baseUrl;
        private Process sidecar;
        private bool launchAttempted, launchFailed, autoStart;
        private bool embeddingLoopStarted;
        private float nextLaunchAttempt;
        private int healthChecks;
        private readonly HashSet<ushort> inFlight = new();
        private readonly Dictionary<ushort, float> retryAfter = new();
        private Action<QueryReply, string> queryCallback;

        public void Initialize(PavilionSemanticLab owner, int port, bool autoStartAllowed)
        {
            lab = owner;
            baseUrl = "http://127.0.0.1:" + port;
            autoStart = autoStartAllowed && !HasArgument("-pavilionNoModels");
            StartCoroutine(ServiceLoop());
        }

        private static string ArgumentAfter(string key)
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, key);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private static bool HasArgument(string key) => Array.IndexOf(Environment.GetCommandLineArgs(), key) >= 0;

        private void TryLaunchSidecar()
        {
            if (launchAttempted || SidecarStartedByUs) return;
            launchAttempted = true;
            try
            {
                string script = FindServiceScript();
                string models = FindModelsDirectory();
                if (script == null || models == null)
                {
                    launchFailed = true;
                    LastError = "local service script or Models directory not found";
                    StatusText = "MODEL SERVICE OFFLINE";
                    DetailText = "optional: weights not configured";
                    return;
                }
                string python = Environment.GetEnvironmentVariable("PAVILION_PYTHON");
                if (string.IsNullOrWhiteSpace(python)) python = "python";
                string logPath = ArgumentAfter("-pavilionServiceLog");
                if (string.IsNullOrWhiteSpace(logPath))
                    logPath = Path.Combine(Application.persistentDataPath, "semantic-service.log");
                ServiceLogPath = logPath;
                Directory.CreateDirectory(Path.GetDirectoryName(logPath) ?? Application.persistentDataPath);
                int port = 8765;
                string portText = ArgumentAfter("-pavilionModelPort");
                if (!string.IsNullOrWhiteSpace(portText) && int.TryParse(portText, out int parsedPort)) port = parsedPort;
                else
                {
                    int brace = baseUrl.LastIndexOf(':');
                    if (brace >= 0 && int.TryParse(baseUrl.Substring(brace + 1), out int urlPort)) port = urlPort;
                }

                var info = new ProcessStartInfo
                {
                    FileName = python, UseShellExecute = false, CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(script) ?? Application.dataPath,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    Arguments = "-u \"" + script + "\" --models \"" + models + "\" --clip-model \"" +
                        (ArgumentAfter("-pavilionClipModel") ?? "clip-vit-base-patch16") +
                        "\" --port " + port + " --log-file \"" + logPath + "\""
                };
                info.Environment["PYTHONIOENCODING"] = "utf-8";
                info.Environment["PYTHONUNBUFFERED"] = "1";
                var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                // Drain redirected pipes so a chatty model loader can never block on a full buffer.
                process.OutputDataReceived += (_, __) => { };
                process.ErrorDataReceived += (_, __) => { };
                if (!process.Start())
                {
                    launchFailed = true;
                    LastError = "python process did not start";
                    return;
                }
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                sidecar = process;
                SidecarStartedByUs = true;
                StatusText = "STARTING LOCAL MODELS";
                DetailText = "Qwen + CLIP loading on GPU";
                Debug.Log("[Pavilion Lab] Started optional model sidecar, pid " + process.Id + ", service log: " + logPath);
            }
            catch (Exception error)
            {
                launchFailed = true;
                LastError = error.GetType().Name + ": " + error.Message;
                StatusText = "MODEL SERVICE OFFLINE";
                DetailText = "python or Transformers unavailable";
                Debug.LogWarning("[Pavilion Lab] Model sidecar not started: " + LastError);
            }
        }

        private static string FindServiceScript()
        {
            var candidates = new List<string> { Path.Combine(Application.streamingAssetsPath, "SemanticService", "serve.py") };
            string data = Application.dataPath;
            for (var directory = new DirectoryInfo(data); directory != null; directory = directory.Parent)
                candidates.Add(Path.Combine(directory.FullName, "Tools", "SemanticService", "serve.py"));
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Tools", "SemanticService", "serve.py"));
            foreach (string candidate in candidates)
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            return null;
        }

        private static string FindModelsDirectory()
        {
            string explicitPath = ArgumentAfter("-pavilionModels");
            if (string.IsNullOrWhiteSpace(explicitPath)) explicitPath = Environment.GetEnvironmentVariable("PAVILION_MODELS_DIR");
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(explicitPath)) candidates.Add(explicitPath);
            string clip = ArgumentAfter("-pavilionClipModel") ?? "clip-vit-base-patch16";
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Models"));
            for (var directory = new DirectoryInfo(Application.dataPath); directory != null; directory = directory.Parent)
                candidates.Add(Path.Combine(directory.FullName, "Models"));
            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                if (File.Exists(Path.Combine(candidate, clip, "config.json")) &&
                    (File.Exists(Path.Combine(candidate, "Qwen2.5-0.5B-Instruct", "config.json")) ||
                     !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAVILION_LLM_MODEL"))))
                    return Path.GetFullPath(candidate);
            }
            return null;
        }

        private IEnumerator ServiceLoop()
        {
            while (enabled)
            {
                HealthPayload health = null;
                string error = null;
                using (var request = UnityWebRequest.Get(baseUrl + "/health"))
                {
                    request.timeout = 2;
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success && request.responseCode == 200)
                    {
                        try
                        {
                            health = JsonUtility.FromJson<HealthPayload>(request.downloadHandler.text);
                        }
                        catch (Exception exception) { error = exception.Message; }
                    }
                    else error = request.error;
                }
                healthChecks++;
                bool ready = health != null && health.ok && health.clipReady && health.llmReady;
                if (ready)
                {
                    if (!ServiceReady)
                    {
                        Debug.Log("[Pavilion Lab] Model service ready: " + health.clipModel + " + " + health.llmModel + " on " + health.device);
                        lab?.OnModelServiceReady();
                    }
                    ServiceReady = true;
                    ClipModel = health.clipModel;
                    LlmModel = health.llmModel;
                    StatusText = "CLIP + QWEN READY";
                    DetailText = health.clipModel + " + " + health.llmModel + " / " + health.device;
                    LastError = "";
                    if (!embeddingLoopStarted) { embeddingLoopStarted = true; StartCoroutine(EmbeddingLoop()); }
                }
                else
                {
                    ServiceReady = false;
                    if (sidecar != null)
                    {
                        bool exited;
                        try { exited = sidecar.HasExited; }
                        catch { exited = false; }
                        if (exited)
                        {
                            launchFailed = true;
                            StatusText = "MODEL SERVICE FAILED";
                            DetailText = "see semantic-service.log";
                            LastError = ServiceLogPath;
                        }
                        else if (healthChecks <= 4) StatusText = "STARTING LOCAL MODELS";
                    }
                    else if (launchFailed)
                    {
                        StatusText = "MODEL SERVICE OFFLINE";
                        if (string.IsNullOrEmpty(LastError)) LastError = error ?? "not running";
                    }
                    else if (autoStart && (nextLaunchAttempt == 0f || Time.unscaledTime >= nextLaunchAttempt))
                    {
                        nextLaunchAttempt = Time.unscaledTime + 4f;
                        if (!launchAttempted) TryLaunchSidecar();
                    }
                }
                yield return new WaitForSecondsRealtime(ServiceReady ? 3f : 0.7f);
            }
        }

        private IEnumerator EmbeddingLoop()
        {
            while (enabled)
            {
                ObservedObject target = null;
                int version = 0;
                if (ServiceReady && !QueryPending && lab != null && lab.Map != null)
                {
                    var objects = lab.Map.Objects;
                    for (int i = 0; i < objects.Count; i++)
                    {
                        var candidate = objects[i];
                        if (candidate.cropRgb == null || candidate.cropWidth <= 0) continue;
                        if (candidate.HasEmbedding && candidate.embeddingVersion == candidate.cropVersion) continue;
                        if (inFlight.Contains(candidate.instanceId)) continue;
                        if (retryAfter.TryGetValue(candidate.instanceId, out float retry) && Time.unscaledTime < retry) continue;
                        target = candidate;
                        version = candidate.cropVersion;
                        break;
                    }
                }
                if (target == null)
                {
                    yield return new WaitForSecondsRealtime(0.12f);
                    continue;
                }
                inFlight.Add(target.instanceId);
                yield return SendEmbedding(target, version);
                inFlight.Remove(target.instanceId);
                yield return null;
            }
        }

        private IEnumerator SendEmbedding(ObservedObject target, int version)
        {
            var payload = new EmbedRequest
            {
                rgbBase64 = Convert.ToBase64String(target.cropRgb), width = target.cropWidth, height = target.cropHeight
            };
            byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
            using (var request = new UnityWebRequest(baseUrl + "/embed_image", "POST"))
            {
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = 20;
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success && request.responseCode == 200)
                {
                    EmbeddingReply reply = null;
                    try { reply = JsonUtility.FromJson<EmbeddingReply>(request.downloadHandler.text); }
                    catch (Exception error) { LastError = "embedding parse: " + error.Message; }
                    if (reply != null && reply.ok && reply.embedding != null && reply.embedding.Length == reply.dim)
                    {
                        target.embedding = reply.embedding;
                        target.embeddingVersion = version;
                        EmbeddingsCompleted++;
                        LastError = "";
                        lab?.OnEmbeddingUpdated(target);
                    }
                    else
                    {
                        EmbeddingFailures++;
                        LastError = reply?.error ?? "invalid embedding reply";
                        retryAfter[target.instanceId] = Time.unscaledTime + 2f;
                    }
                }
                else
                {
                    EmbeddingFailures++;
                    LastError = request.error;
                    retryAfter[target.instanceId] = Time.unscaledTime + 2f;
                }
            }
        }

        public void Query(string text, Action<QueryReply, string> callback)
        {
            if (QueryPending)
            {
                callback?.Invoke(null, "a query is already running");
                return;
            }
            if (!ServiceReady)
            {
                callback?.Invoke(null, string.IsNullOrEmpty(LastError) ? "local model service is offline" : LastError);
                return;
            }
            QueryPending = true;
            queryCallback = callback;
            StartCoroutine(QueryRoutine(text));
        }

        private IEnumerator QueryRoutine(string text)
        {
            var payload = new QueryRequest { text = text };
            byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
            QueryReply reply = null;
            string error = null;
            using (var request = new UnityWebRequest(baseUrl + "/query", "POST"))
            {
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = 45;
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success && request.responseCode == 200)
                {
                    try
                    {
                        reply = JsonUtility.FromJson<QueryReply>(request.downloadHandler.text);
                        if (reply == null || !reply.ok) error = reply?.error ?? "empty query reply";
                    }
                    catch (Exception exception) { error = "query reply parse: " + exception.Message; }
                }
                else error = request.error;
            }
            QueryPending = false;
            var callback = queryCallback;
            queryCallback = null;
            callback?.Invoke(error == null ? reply : null, error);
        }

        private void OnDestroy()
        {
            StopAllCoroutines();
            if (sidecar != null)
            {
                try
                {
                    if (SidecarStartedByUs && !sidecar.HasExited)
                    {
                        sidecar.Kill();
                        sidecar.WaitForExit(1500);
                    }
                }
                catch { /* the OS reclaims it if it has already exited */ }
                sidecar.Dispose();
                sidecar = null;
            }
        }
    }
}
