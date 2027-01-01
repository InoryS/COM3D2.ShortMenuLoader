using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace ShortMenuLoader
{
	// ShortStartLoader 1.4.x has a single recursive scan in the legacy branch of
	// ModIndex.Build. Restrict the replacement to that call and the first mount.
	internal static class LegacyIndex
	{
		private static string[] _startupFiles;
		private static bool _started;

		internal static void Install(Harmony harmony)
		{
			if (!Chainloader.PluginInfos.TryGetValue("ShortStartLoader", out var plugin) || plugin.Instance == null) return;
			var version = plugin.Metadata.Version;
			if (version.Major != 1 || version.Minor != 4) return;
			try
			{
				var index = plugin.Instance.GetType().Assembly.GetType("ShortStartLoader.ModIndex");
				var build = index?.GetMethod("Build", BindingFlags.Static | BindingFlags.NonPublic, null,
					new[] { typeof(FileSystemWindows), typeof(string), typeof(bool) }, null);
				if (build == null) return;
				harmony.Patch(build, transpiler: new HarmonyMethod(typeof(LegacyIndex), nameof(ReplaceScan)));
				harmony.PatchAll(typeof(LegacyIndex));
			}
			catch (Exception error)
			{
				ShortMenuLoader.PLogger.LogWarning("ShortStartLoader index sharing unavailable: " + error.Message);
			}
		}

		[HarmonyPatch(typeof(GameUty), nameof(GameUty.UpdateFileSystemPath))]
		[HarmonyPrefix, HarmonyPriority(Priority.First)]
		private static void Capture()
		{
			if (_started) return;
			_started = true;
			if (ModFiles.UnchangedSinceStartup) Interlocked.Exchange(ref _startupFiles, ModFiles.MaidPaths(out _));
		}

		[HarmonyPatch(typeof(GameUty), nameof(GameUty.UpdateFileSystemPath))]
		[HarmonyFinalizer]
		private static void Release() => Interlocked.Exchange(ref _startupFiles, null);

		private static IEnumerable<CodeInstruction> ReplaceScan(IEnumerable<CodeInstruction> instructions)
		{
			var scan = AccessTools.Method(typeof(Directory), nameof(Directory.GetFiles),
				new[] { typeof(string), typeof(string), typeof(SearchOption) });
			var code = new List<CodeInstruction>(instructions);
			var calls = code.FindAll(instruction => instruction.Calls(scan));
			if (calls.Count == 1) calls[0].operand = AccessTools.Method(typeof(LegacyIndex), nameof(GetFiles));
			return code;
		}

		private static string[] GetFiles(string root, string pattern, SearchOption option)
		{
			var files = Interlocked.Exchange(ref _startupFiles, null);
			if (files == null || pattern != "*" || option != SearchOption.AllDirectories
				|| !string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
					Path.Combine(Paths.GameRootPath, "Mod"), StringComparison.OrdinalIgnoreCase))
				return Directory.GetFiles(root, pattern, option);

			ShortMenuLoader.PLogger.LogInfo($"ShortStartLoader legacy index: using {files.Length} Maid Loader paths");
			return files;
		}
	}
}
