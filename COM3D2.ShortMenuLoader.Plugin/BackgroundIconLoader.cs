using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ShortMenuLoader
{
	internal static class BackgroundIconLoader
	{
		private static readonly Dictionary<int, string> Icons = new Dictionary<int, string>();
		private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<string, TextureResource> Sources = new Dictionary<string, TextureResource>(StringComparer.OrdinalIgnoreCase);
		private static readonly Queue<string> Requested = new Queue<string>();
		private static readonly HashSet<string> Queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private static Queue<string> _preload;
		private static long _buffered;
		private static bool _running;

		internal static void RegisterRidIcon(int rid, string fileName) => Icons[rid] = fileName;

		internal static bool IsPending(int rid, out string file) =>
			Icons.TryGetValue(rid, out file) && !Textures.ContainsKey(file);

		[HarmonyPatch(typeof(SceneEdit), "OnDestroy")]
		[HarmonyPostfix]
		private static void EndScene(SceneEdit __instance)
		{
			if (!ReferenceEquals(__instance, ShortMenuLoader.SceneEditInstance)) return;
			// The scene owns the worker coroutine and stops it on destruction.
			DeferredIconButtons.Clear();
			Icons.Clear();
			Sources.Clear();
			Requested.Clear();
			Queued.Clear();
			_preload = null;
			_buffered = 0;
			_running = false;
			foreach (var texture in Textures.Values)
				if (texture != null) Object.Destroy(texture);
			Textures.Clear();
		}

		internal static void EngageVanillaPreloader()
		{
			_preload = new Queue<string>(new HashSet<string>(Icons.Values, StringComparer.OrdinalIgnoreCase));
			EnsureWorker();
		}

		private static void EnsureWorker()
		{
			if (_running) return;
			_running = true;
			ShortMenuLoader.SceneEditInstance.StartCoroutine(LoadIcons());
		}

		private static IEnumerator LoadIcons()
		{
			// StartCoroutine runs immediately until its first yield. Defer the first
			// read as well, keeping it off the category-opening call stack.
			yield return null;
			var timer = System.Diagnostics.Stopwatch.StartNew();
			try
			{
				while (Requested.Count != 0 || (_preload != null && _preload.Count != 0))
				{
					if (Requested.Count != 0)
					{
						var file = Requested.Dequeue();
						Queued.Remove(file);
						// Switching categories can destroy all waiting buttons. Discard
						// those requests before touching the disk or allocating a texture.
						var texture = DeferredIconButtons.HasLiveButtons(file) ? GetTexture(file) : null;
						DeferredIconButtons.Complete(file, texture);
					}
					else
					{
						var file = _preload.Dequeue();
						if (!Textures.ContainsKey(file) && !Sources.ContainsKey(file))
						{
							var source = Read(file);
							var length = source?.data?.Length ?? 0;
							if (_buffered + length > 128L * 1024 * 1024) _preload.Clear();
							else { Sources[file] = source; _buffered += length; }
						}
					}
					// Reads, uploads and refreshes share one budget. One slow file can
					// exceed it, but a category cannot consume thousands in one frame.
					if (timer.ElapsedMilliseconds >= 3)
					{
						yield return null;
						timer.Reset();
						timer.Start();
					}
				}
			}
			finally { _running = false; }
		}

		private static TextureResource Read(string file)
		{
			try
			{
				// ImportCM has shared scratch buffers: read on the main thread and
				// retain an owned byte array rather than the game's pooled buffer.
				using (var stream = GameUty.FileOpen(file, GameUty.FileSystem))
					return ImportCM.LoadTextureFile(stream, false);
			}
			catch (Exception error)
			{
				ShortMenuLoader.PLogger.LogWarning($"Icon {file}: {error.Message}");
				return null;
			}
		}

		private static Texture2D GetTexture(string file)
		{
			// Remember failures too, avoiding a retry for every button or hover.
			if (Textures.TryGetValue(file, out var texture)) return texture;
			if (Sources.TryGetValue(file, out var source))
			{
				Sources.Remove(file);
				_buffered -= source?.data?.Length ?? 0;
			}
			else source = Read(file);
			try { texture = source?.CreateTexture2D(); }
			catch (Exception error) { ShortMenuLoader.PLogger.LogWarning($"Icon {file}: {error.Message}"); }
			Textures[file] = texture;
			return texture;
		}

		[HarmonyPatch(typeof(EditItemTextureCache), nameof(EditItemTextureCache.GetTexter))]
		[HarmonyPrefix]
		private static bool GetVanillaTextureByRid(ref Texture2D __result, int __0)
		{
			if (!Icons.TryGetValue(__0, out var file)) return true;
			if (Textures.TryGetValue(file, out __result)) return false;
			if (DeferredIconButtons.IsBinding)
			{
				if (Queued.Add(file)) Requested.Enqueue(file);
				EnsureWorker();
				__result = null; // SMenuItem supplies the game's notex fallback.
			}
			else __result = GetTexture(file);
			return false;
		}

		[HarmonyPatch(typeof(EditItemTextureCache), nameof(EditItemTextureCache.IsRegister))]
		[HarmonyPrefix]
		private static bool IsRegister(ref bool __result, int __0)
		{
			__result = Icons.ContainsKey(__0);
			return !__result;
		}
	}
}
