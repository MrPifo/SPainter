using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Sperlich.SPainterLink
{
    /// <summary>
    /// Localhost channel for SPainter (127.0.0.1:47812): ping, reimport an export right away (also while Unity is in
    /// the background), and assign a material to the selected objects. Requests run on the main thread.
    /// </summary>
    [InitializeOnLoad]
    static class SPainterLinkServer
    {
        public const int Port = 47812;
        static HttpListener _listener;
        static readonly ConcurrentQueue<(string Path, string Body, TaskCompletionSource<string> Done)> Work = new();

        static SPainterLinkServer()
        {
            if (Application.isBatchMode) return;
            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
                _listener.Start();
                Task.Run(Loop);
                EditorApplication.update += Pump;
                AssemblyReloadEvents.beforeAssemblyReload += () => { try { _listener?.Stop(); } catch (Exception) { } };
            }
            catch (Exception e) { Debug.LogWarning($"SPainter Link: localhost channel not available ({e.Message}). File watching still works."); }
        }

        static async Task Loop()
        {
            while (_listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    string body;
                    using (var r = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) body = await r.ReadToEndAsync();
                    var done = new TaskCompletionSource<string>();
                    if (!string.IsNullOrEmpty(ctx.Request.Headers["Origin"])) { Reply(ctx, 403, "{\"error\":\"browser requests are not allowed\"}"); return; }
                    Work.Enqueue((ctx.Request.Url.AbsolutePath, body, done));
                    var result = await Task.WhenAny(done.Task, Task.Delay(30000)) == done.Task ? done.Task.Result : "{\"error\":\"timeout\"}";
                    Reply(ctx, 200, result);
                });
            }
        }

        static void Reply(HttpListenerContext ctx, int status, string json)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
            catch (Exception) { }
        }

        [Serializable] class PathRequest { public string manifest; public string material; }

        static void Pump()
        {
            while (Work.TryDequeue(out var w))
            {
                try { w.Done.SetResult(Handle(w.Path, w.Body)); }
                catch (Exception e) { w.Done.SetResult("{\"error\":" + Quote(e.Message) + "}"); }
            }
        }

        static string Handle(string path, string body)
        {
            switch (path.TrimEnd('/'))
            {
                case "/ping":
                    return "{\"unity\":" + Quote(Application.unityVersion) + ",\"project\":" + Quote(Path.GetFileName(Path.GetDirectoryName(Application.dataPath))) + ",\"assets\":" + Quote(Application.dataPath) + "}";
                case "/reimport":
                {
                    var req = JsonUtility.FromJson<PathRequest>(body);
                    var asset = ToAssetPath(req.manifest);
                    if (asset == null) return "{\"error\":\"manifest is not inside this project's Assets folder\"}";
                    var start = EditorApplication.timeSinceStartup;
                    var m = SPainterManifest.Load(asset);
                    if (m == null) return "{\"error\":\"manifest not readable\"}";
                    AssetDatabase.StartAssetEditing();
                    try
                    {
                        foreach (var map in m.maps) AssetDatabase.ImportAsset($"{m.Folder}/{map.file}", ImportAssetOptions.ForceUpdate);
                        AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceUpdate);
                    }
                    finally { AssetDatabase.StopAssetEditing(); }
                    var mat = SPainterMaterialBuilder.Build(asset);
                    var ms = (EditorApplication.timeSinceStartup - start) * 1000;
                    return "{\"ok\":true,\"material\":" + Quote(mat != null ? AssetDatabase.GetAssetPath(mat) : "") + ",\"ms\":" + ms.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "}";
                }
                case "/assign":
                {
                    var req = JsonUtility.FromJson<PathRequest>(body);
                    var mat = AssetDatabase.LoadAssetAtPath<Material>(ToAssetPath(req.material) ?? req.material);
                    if (mat == null) return "{\"error\":\"material not found\"}";
                    var n = 0;
                    foreach (var go in Selection.gameObjects)
                        foreach (var r in go.GetComponentsInChildren<Renderer>())
                        {
                            Undo.RecordObject(r, "Assign SPainter Material");
                            r.sharedMaterial = mat;
                            n++;
                        }
                    return "{\"ok\":true,\"renderers\":" + n + "}";
                }
                default:
                    return "{\"error\":\"unknown endpoint\"}";
            }
        }

        /// <summary>Absolute or asset path to "Assets/..." of this project, or null when outside.</summary>
        static string ToAssetPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            path = path.Replace('\\', '/');
            if (path.StartsWith("Assets/")) return path;
            var data = Application.dataPath.Replace('\\', '/');
            return path.StartsWith(data, StringComparison.OrdinalIgnoreCase) ? "Assets" + path.Substring(data.Length) : null;
        }

        static string Quote(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
