using System;
using System.IO;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;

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
				harmony.CreateProcessor(build).AddILManipulator(AccessTools.Method(typeof(LegacyIndex), nameof(ReplaceScan))).Patch();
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

		private static void ReplaceScan(ILContext context)
		{
			// A HarmonyX transpiler round trip can retarget the native try/finally's
			// leave to the start of the legacy branch. Preserve the original control
			// flow and exception regions by changing just the existing call operand.
			Instruction scan = null;
			foreach (var instruction in context.Body.Instructions)
			{
				if (instruction.OpCode != OpCodes.Call || !(instruction.Operand is MethodReference method)) continue;
				if (method.FullName != "System.String[] System.IO.Directory::GetFiles(System.String,System.String,System.IO.SearchOption)") continue;
				if (scan != null) return;
				scan = instruction;
			}
			if (scan != null) scan.Operand = context.Import(AccessTools.Method(typeof(LegacyIndex), nameof(GetFiles)));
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
