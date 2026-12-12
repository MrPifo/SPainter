using System.Collections.Concurrent;
using System.IO;
using UnityEditor;

namespace Sperlich.SPainterLink
{
    /// <summary>
    /// Unity only refreshes assets when it has focus. This watcher notices new manifests while you work in SPainter
    /// and refreshes in the background, so the result is ready when you switch back.
    /// </summary>
    [InitializeOnLoad]
    static class SPainterLinkWatcher
    {
        static readonly ConcurrentQueue<string> Changed = new();
        static FileSystemWatcher _watcher;
        static double _due;

        static SPainterLinkWatcher()
        {
            if (UnityEngine.Application.isBatchMode) return;
            _watcher = new FileSystemWatcher(Path.GetFullPath("Assets"), "*" + SPainterManifest.Suffix)
            { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
            _watcher.Changed += (_, e) => Changed.Enqueue(e.FullPath);
            _watcher.Created += (_, e) => Changed.Enqueue(e.FullPath);
            _watcher.Renamed += (_, e) => Changed.Enqueue(e.FullPath);
            _watcher.EnableRaisingEvents = true;
            EditorApplication.update += Tick;
        }

        static void Tick()
        {
            if (Changed.IsEmpty) return;
            var now = EditorApplication.timeSinceStartup;
            if (_due == 0) { _due = now + 0.3; return; } // debounce
            if (now < _due) return;
            _due = 0;
            while (Changed.TryDequeue(out _)) { }
            AssetDatabase.Refresh();
        }
    }
}
