using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Bootstrap;

namespace ShortMenuLoader
{
	internal sealed class ModFiles
	{
		private static readonly string Root = Path.Combine(Paths.GameRootPath, "Mod");
		private static IntPtr _notification;
		private static int _revision;
		private static ModFiles _last;
		private static object _fileSystem;
		private static object _quickMod;
		private static string[] _maidPaths;
		private readonly int _version;
		internal readonly Dictionary<string, string> Menus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		internal readonly List<string> Packages = new List<string>();

		// Unity 5 Mono implements FileSystemWatcher by periodically walking the entire tree.
		// A Win32 change notification coalesces events and needs no thread or polling scan.
		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
		private static extern IntPtr FindFirstChangeNotificationW(string path, bool subtree, NotifyFilters filters);

		[DllImport("kernel32.dll")]
		private static extern bool FindNextChangeNotification(IntPtr notification);

		[DllImport("kernel32.dll")]
		private static extern bool FindCloseChangeNotification(IntPtr notification);

		[DllImport("kernel32.dll")]
		private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);

		internal static void Watch()
		{
			if (Environment.OSVersion.Platform != PlatformID.Win32NT || !Directory.Exists(Root)) return;
			try
			{
				_notification = FindFirstChangeNotificationW(Root, true,
					NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size);
				if (_notification == new IntPtr(-1)) _notification = IntPtr.Zero;
			}
			catch (Exception error)
			{
				ShortMenuLoader.PLogger.LogWarning("Using fresh Mod scans: " + error.Message);
			}
		}

		private static bool CheckForChanges()
		{
			if (_notification == IntPtr.Zero) return false;
			const uint timeout = 258;
			var state = WaitForSingleObject(_notification, 0);
			if (state == timeout) return true;
			_revision++;
			if (state == 0 && FindNextChangeNotification(_notification)) return true;
			Stop();
			return false;
		}

		internal static void Stop()
		{
			if (_notification != IntPtr.Zero) FindCloseChangeNotification(_notification);
			_notification = IntPtr.Zero;
		}

		// Maid Loader 1.5.1 publishes a whole Directory.GetFiles array on startup and RefreshMod.
		// Its QuickMod collection is separate and must never replace the standard Mod tree.
		internal static string[] MaidPaths(out object quickMod)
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

		internal static bool UnchangedSinceStartup => CheckForChanges() && _revision == 0;

		internal static System.Collections.IEnumerator Prepare()
		{
			var watch = CheckForChanges();
			var version = _revision;
			var paths = MaidPaths(out var quick);
			var same = ReferenceEquals(_fileSystem, GameUty.FileSystemMod) && ReferenceEquals(_maidPaths, paths)
				&& ReferenceEquals(_quickMod, quick);
			if (watch && same && _last != null && _last._version == version)
			{
				ShortMenuLoader.PLogger.LogInfo("Reusing session Mod index");
				yield break;
			}

			var refreshed = _last != null && !ReferenceEquals(_maidPaths, paths);
			var shared = watch && version == 0 && (_last == null || refreshed) ? paths : null;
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

		// Unity's Windows Mono can enumerate a long path and still fail to stat or open it.
		// Keep the original spelling for priority, cache keys and diagnostics.
		internal static string ReadPath(string path)
		{
			if (path.Length < 260 || Path.DirectorySeparatorChar != '\\') return path;
			var windows = path.Replace('/', '\\');
			if (windows.StartsWith(@"\\?\", StringComparison.Ordinal) || windows.StartsWith(@"\\.\", StringComparison.Ordinal)) return windows;
			if (windows.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + windows.Substring(2);
			return windows[1] == ':' && windows[2] == '\\' ? @"\\?\" + windows : path;
		}

		internal bool IsCurrent => ReferenceEquals(_last, this) && CheckForChanges() && _version == _revision;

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
