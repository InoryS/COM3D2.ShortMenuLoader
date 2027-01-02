using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ShortMenuLoader
{
	// Sprite rects depend on the final dimensions: replace the Sprite on completion.
	[HarmonyPatch]
	internal static class DeferredIconButtons
	{
		private sealed class Binding
		{
			internal UIButton Button;
			internal Sprite Placeholder;
			internal GameObject Old;
			internal bool Small;
		}

		private static readonly Dictionary<string, List<Binding>> Pending = new Dictionary<string, List<Binding>>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<UIButton, Binding> Buttons = new Dictionary<UIButton, Binding>();
		private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
		private static int _bindingDepth;
		internal static bool IsBinding => _bindingDepth != 0;

		[HarmonyTargetMethods]
		private static IEnumerable<MethodBase> Targets()
		{
			foreach (var name in new[] { "MenuItemSet", "ColorItemSet" })
			{
				var type = AccessTools.Inner(typeof(SceneEdit), name);
				foreach (var constructor in AccessTools.GetDeclaredConstructors(type)) yield return constructor;
				if (name == "MenuItemSet") yield return AccessTools.Method(type, "ToSmall");
			}
		}

		[HarmonyPrefix]
		private static void BeginBinding(out bool __state)
		{
			__state = true;
			_bindingDepth++;
		}

		[HarmonyFinalizer]
		private static void EndBinding(bool __state)
		{
			if (__state) _bindingDepth--;
		}

		[HarmonyPostfix]
		private static void Bind(object __instance, MethodBase __originalMethod, UIButton ___gcBtn, SceneEdit.SMenuItem ___mi)
		{
			if (!(__originalMethod is ConstructorInfo))
			{
				if (Buttons.TryGetValue(___gcBtn, out var small)) small.Small = true;
				return;
			}
			if (___mi.m_texIcon != null || !BackgroundIconLoader.IsPending(___mi.m_nMenuFileRID, out var file)) return;
			if (!Pending.TryGetValue(file, out var bindings)) Pending.Add(file, bindings = new List<Binding>());
			var binding = new Binding
			{
				Button = ___gcBtn,
				Placeholder = ___gcBtn.normalSprite2D,
				Old = AccessTools.Field(__instance.GetType(), "goOld")?.GetValue(__instance) as GameObject
			};
			bindings.Add(binding);
			Buttons[___gcBtn] = binding;
		}

		internal static bool HasLiveButtons(string file) => Pending.TryGetValue(file, out var bindings)
			&& bindings.Exists(binding => binding.Button != null);

		internal static void Complete(string file, Texture2D texture)
		{
			if (!Pending.TryGetValue(file, out var bindings)) return;
			Pending.Remove(file);
			Sprite sprite = null;
			try
			{
				if (texture != null && !Sprites.TryGetValue(file, out sprite))
				{
					sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), default(Vector2));
					Sprites.Add(file, sprite);
				}
			}
			catch (Exception error) { ShortMenuLoader.PLogger.LogWarning($"Icon sprite {file}: {error.Message}"); }
			foreach (var binding in bindings)
			{
				Buttons.Remove(binding.Button);
				var releasePlaceholder = binding.Button == null;
				try
				{
					if (binding.Button != null && sprite != null)
					{
						binding.Button.normalSprite2D = sprite;
						releasePlaceholder = true;
						if (binding.Small && texture.width == 138 && texture.height == 200)
						{
							binding.Button.GetComponent<UI2DSprite>().SetDimensions(80, 116);
							binding.Button.GetComponent<BoxCollider>().size = new Vector3(80, 116, 0);
							if (binding.Old != null) binding.Old.GetComponent<UISprite>().ResetAnchors();
						}
					}
				}
				catch (Exception error) { ShortMenuLoader.PLogger.LogWarning($"Icon button {file}: {error.Message}"); }
				// Keep the fallback Sprite if the icon failed to load.
				if (releasePlaceholder && binding.Placeholder != null) Object.Destroy(binding.Placeholder);
			}
		}

		internal static void Clear()
		{
			foreach (var bindings in Pending.Values)
				foreach (var binding in bindings)
					if (binding.Placeholder != null) Object.Destroy(binding.Placeholder);
			foreach (var sprite in Sprites.Values)
				if (sprite != null) Object.Destroy(sprite);
			Pending.Clear();
			Buttons.Clear();
			Sprites.Clear();
		}
	}
}
