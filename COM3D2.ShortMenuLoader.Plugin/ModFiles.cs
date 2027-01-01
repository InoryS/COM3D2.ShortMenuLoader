using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Bootstrap;

namespace ShortMenuLoader
{
	internal sealed class ModFiles
	{
		private static readonly string Root = Path.Combine(Paths.GameRootPath, "Mod");
		private static FileSystemWatcher _watcher;
		private static int _revision;
		private static ModFiles _last;
		private static object _fileSystem;
		private static object _quickMod;
		private static string[] _maidPaths;
		private readonly int _version;
		internal readonly Dictionary<string, string> Menus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		internal readonly List<string> Packages = new List<string>();

		internal static void Watch()
		{
			if (!Directory.Exists(Root)) return;
			try
			{
				_watcher = new FileSystemWatcher(Root)
				{
					IncludeSubdirectories = true,
					NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
				};
				_watcher.Created += Changed;
				_watcher.Deleted += Changed;
				_watcher.Changed += Changed;
				_watcher.Renamed += Changed;
				_watcher.Error += (sender, args) =>
				{
					Interlocked.Increment(ref _revision);
					_watchFailed = true;
				};
				_watcher.EnableRaisingEvents = true;
			}
			catch (Exception error)
			{
				Stop();
				ShortMenuLoader.PLogger.LogWarning("Using fresh Mod scans: " + error.Message);
			}
		}

		private static volatile bool _watchFailed;

		private static void Changed(object sender, FileSystemEventArgs args)
		{
			Interlocked.Increment(ref _revision);
		}

		internal static void Stop()
		{
			_watcher?.Dispose();
			_watcher = null;
		}

		// Maid Loader 1.5.1 publishes a whole Directory.GetFiles array on startup and RefreshMod.
		// Its QuickMod collection is separate and must never replace the standard Mod tree.
		private static string[] MaidPaths(out object quickMod)
		{
			quickMod = null;
			try
			{
				if (!Chainloader.PluginInfos.TryGetValue("COM3D2.MaidLoader", out var plugin) || plugin.Instance == null) return null;
				var type = plugin.Instance.GetType();
				const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
				var priority = type.Assembly.GetType("COM3D2.MaidLoader.ModPriority");
				quickMod = priority?.GetField("isExistentFileQuickModCache", flags)?.GetValue(null);
				var root = type.GetProperty("ModPath", flags)?.GetValue(null, null) as string;
				if (root == null || !string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Root, StringComparison.OrdinalIgnoreCase)) return null;
				var paths = priority?.GetField("modCache", flags)?.GetValue(null) as string[];
				return paths != null && paths.Length > 0 ? paths : null;
			}
			catch (Exception error)
			{
				ShortMenuLoader.PLogger.LogWarning("Maid Loader index unavailable: " + error.Message);
				return null;
			}
		}

		internal static System.Collections.IEnumerator Prepare()
		{
			var version = Interlocked.CompareExchange(ref _revision, 0, 0);
			var paths = MaidPaths(out var quick);
			var watch = _watcher != null && !_watchFailed;
			var same = ReferenceEquals(_fileSystem, GameUty.FileSystemMod) && ReferenceEquals(_maidPaths, paths)
				&& ReferenceEquals(_quickMod, quick);
			if (watch && same && _last != null && _last._version == version)
			{
				ShortMenuLoader.PLogger.LogInfo("Reusing session Mod index");
				yield break;
			}

			var shared = watch && version == 0 && (_last == null || !ReferenceEquals(_maidPaths, paths)) ? paths : null;
			_fileSystem = GameUty.FileSystemMod;
			_maidPaths = paths;
			_quickMod = quick;
			_last = null;
			var scan = Task.Factory.StartNew(() => new ModFiles(version, shared));
			while (!scan.IsCompleted) yield return null;
			if (scan.IsFaulted)
			{
				ShortMenuLoader.PLogger.LogError(scan.Exception);
				yield break;
			}
			_last = scan.Result;
		}

		internal static ModFiles Current => _last;

		private ModFiles(int version, string[] paths)
		{
			_version = version;
			var timer = Stopwatch.StartNew();
			var source = paths == null ? "disk" : "Maid Loader";
			if (paths == null) paths = Directory.Exists(Root) ? Directory.GetFiles(Root, "*.*", SearchOption.AllDirectories) : new string[0];
			var duplicates = 0;
			foreach (var path in paths)
			{
				if (path.EndsWith(".mod", StringComparison.OrdinalIgnoreCase)) Packages.Add(path);
				if (!path.EndsWith(".menu", StringComparison.OrdinalIgnoreCase)) continue;
				var name = Path.GetFileName(path).ToLower();
				if (!Menus.ContainsKey(name)) Menus.Add(name, path);
				else if (++duplicates <= 5) ShortMenuLoader.PLogger.LogWarning($"Duplicate {path}, using {Menus[name]}");
			}
			ShortMenuLoader.PLogger.LogInfo($"Mod index ({source}): {paths.Length} files, {Menus.Count} menus, {Packages.Count} packages, {duplicates} duplicates in {timer.ElapsedMilliseconds} ms");
		}
	}
}
