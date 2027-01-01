using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ShortMenuLoader
{
	internal static class BackgroundIconLoader
	{
		private static readonly Dictionary<int, string> Icons = new Dictionary<int, string>();
		private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
		private static readonly Dictionary<string, TextureResource> Sources = new Dictionary<string, TextureResource>();

		internal static void RegisterRidIcon(int rid, string fileName)
		{
			Icons[rid] = fileName;
		}

		[HarmonyPatch(typeof(SceneEdit), "OnDestroy")]
		[HarmonyPostfix]
		private static void EndScene(SceneEdit __instance)
		{
			if (!ReferenceEquals(__instance, ShortMenuLoader.SceneEditInstance)) return;
			Icons.Clear();
			Sources.Clear();
			foreach (var texture in Textures.Values)
				if (texture != null) Object.Destroy(texture);
			Textures.Clear();
		}

		internal static void EngageVanillaPreloader()
		{
			ShortMenuLoader.SceneEditInstance.StartCoroutine(Preload(new HashSet<string>(Icons.Values)));
		}

		private static IEnumerator Preload(HashSet<string> files)
		{
			long buffered = 0;
			var timer = System.Diagnostics.Stopwatch.StartNew();
			foreach (var file in files)
			{
				if (Textures.ContainsKey(file)) continue;
				var source = Read(file);
				if (source?.data != null)
				{
					buffered += source.data.Length;
					if (buffered > 128L * 1024 * 1024) yield break;
					Sources[file] = source;
				}
				if (timer.ElapsedMilliseconds >= 3)
				{
					yield return null;
					timer.Reset();
					timer.Start();
				}
			}
		}

		private static TextureResource Read(string file)
		{
			try
			{
				using (var stream = GameUty.FileOpen(file, GameUty.FileSystem))
					return ImportCM.LoadTextureFile(stream, false);
			}
			catch (System.Exception error)
			{
				ShortMenuLoader.PLogger.LogWarning($"Icon {file}: {error.Message}");
				return null;
			}
		}

		[HarmonyPatch(typeof(EditItemTextureCache), nameof(EditItemTextureCache.GetTexter))]
		[HarmonyPrefix]
		private static bool GetVanillaTextureByRid(ref Texture2D __result, int __0)
		{
			if (!Icons.TryGetValue(__0, out var file)) return true;
			if (!Textures.TryGetValue(file, out __result) || __result == null)
			{
				if (!Sources.TryGetValue(file, out var source)) source = Read(file);
				Sources.Remove(file);
				try { __result = source?.CreateTexture2D(); }
				catch (System.Exception ex) { ShortMenuLoader.PLogger.LogWarning($"Icon {file}: {ex.Message}"); }
				Textures[file] = __result;
			}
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
