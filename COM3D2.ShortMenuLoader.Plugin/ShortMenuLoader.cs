using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security;
using System.Security.Permissions;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using MaidStatus;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using ShortMenuLoader.Loaders;
using static SceneEdit;

[module: UnverifiableCode]
#if COM3D2
[assembly: SecurityPermission(SecurityAction.RequestMinimum, SkipVerification = true)]
#endif

namespace ShortMenuLoader
{
	[BepInPlugin(GUID, Name, PluginVersion)]
	[BepInDependency("ShortStartLoader", BepInDependency.DependencyFlags.SoftDependency)]
	[BepInDependency("ShortMenuVanillaDatabase", BepInDependency.DependencyFlags.SoftDependency)]
	internal class ShortMenuLoader : BaseUnityPlugin
	{
#if COM3D2
		public const string GUID = "ShortMenuLoader";
#else
		public const string GUID = "org.krypto5863.com3d2.shortmenuloader";
#endif
		public const string Name = "ShortMenuLoader";
		public const string PluginVersion = "1.10.4";

		// GameLibs publicizes these methods for compilation; Unity 2022 enforces
		// their original private visibility at runtime. Bind once for both editions.
		private static readonly Action<SceneEdit> InitCategoryList =
			AccessTools.MethodDelegate<Action<SceneEdit>>(AccessTools.Method(typeof(SceneEdit), "InitCategoryList"));
		private static readonly Func<SceneEdit, IEnumerator> CoLoadWait =
			AccessTools.MethodDelegate<Func<SceneEdit, IEnumerator>>(AccessTools.Method(typeof(SceneEdit), "CoLoadWait"));
		private static readonly Func<SceneEdit, SMenuItem, bool> AddMenuItemToList =
			AccessTools.MethodDelegate<Func<SceneEdit, SMenuItem, bool>>(AccessTools.Method(typeof(SceneEdit), "AddMenuItemToList"));
		private static readonly Func<SMenuItem, string> GetParentMenuFileName =
			AccessTools.MethodDelegate<Func<SMenuItem, string>>(AccessTools.Method(typeof(SceneEdit), "GetParentMenuFileName"));
		private static readonly Func<SceneEdit, bool> UpdatePanelCategory =
			AccessTools.MethodDelegate<Func<SceneEdit, bool>>(AccessTools.Method(typeof(SceneEdit), "UpdatePanel_Category"));

		private Harmony _harmony;
		public static ShortMenuLoader PlugInstance;
		public static SceneEdit SceneEditInstance;

		public static float Time;
		public static int ThreadsDone;

		public static BepInEx.Logging.ManualLogSource PLogger;

		public static Stopwatch WatchOverall = new Stopwatch();
		public static ConfigEntry<float> BreakInterval;
		public static ConfigEntry<bool> ChangeModPriority;
		public static ConfigEntry<bool> PutMenuFileNameInItemDescription;
		public static ConfigEntry<bool> UseIconPreloader;
		public static ConfigEntry<bool> WarnOnEmptyModDescription;

		private void Awake()
		{
			PLogger = Logger;
			WarnOnEmptyModDescription = Config.Bind("Logging", "Warn on Empty Mod Description", false,
				"Log a warning when a loose-Mod menu has an empty setumei command. Checked when menu files are parsed; cached menus are not reparsed when this option changes.");

			PLogger.LogDebug("Starting SML awake now...");

			PlugInstance = this;
			_harmony = Harmony.CreateAndPatchAll(typeof(ShortMenuLoader));
			_harmony.PatchAll(typeof(BackgroundIconLoader));
			_harmony.PatchAll(typeof(DeferredIconButtons));

			ModFiles.Watch();
			LegacyIndex.Install(_harmony);
			GsModMenuLoad.LoadCache();

			BreakInterval = Config.Bind("General", "Time Between Breaks in Seconds", 0.5f, "The break interval is the time between each break that the co-routine takes where it returns processing back to the main thread. After one frame, processing is given back to the co-routine. Higher values can help with low-end processing times but can cause instability if set too high. If after all of this you're still confused, leave it alone.");

			ChangeModPriority = Config.Bind("General", "Add 10,000 to Mod Item Priority", false, "SceneEditInstance option simply adds 10,000 priority to all mod items loaded. Handy if you don't want mod items mix and matching with vanilla stuff or appearing before the remove button.");

			PutMenuFileNameInItemDescription = Config.Bind("General", "Append Menu file Names to Descriptions", false, "SceneEditInstance option appends menu file names to the descriptions of the items. Useful for modders or for users looking to take out certain mods. Will not work if activated when already in edit mode.");

			UseIconPreloader = Config.Bind("General", "Whether to use the IconPreloader for mod files.", true, "In some users with weaker computers, this can cause massive slowdowns or ram over-usage. For these users, it might be more desirable to leave this off.");
		}

		private void Start() => ItemManagerCompat.Install(_harmony);

		private void OnDestroy() => ModFiles.Stop();

		//Slightly out of scope but it serves to accomadate placing menu paths in descriptions. Silly kiss.
		[HarmonyPatch(typeof(ItemInfoWnd), nameof(ItemInfoWnd.Open))]
		[HarmonyPostfix]
		private static void GetInstance(UILabel ___m_uiInfo)
		{
			if (!PutMenuFileNameInItemDescription.Value)
			{
				return;
			}

			___m_uiInfo.overflowMethod = UILabel.Overflow.ResizeHeight;

			___m_uiInfo.Wrap(___m_uiInfo.text, out var wrapped);

			___m_uiInfo.text = wrapped;
		}

		[HarmonyPatch(typeof(SceneEdit), "Start")]
		[HarmonyPrefix]
		private static void GetInstance(ref SceneEdit __instance)
		{
			WatchOverall.Reset();

			WatchOverall.Start();
			SceneEditInstance = __instance;
		}

		// Unity 5 Mono can inline the small iterator factory in Start and bypass
		// its prefix. Keep the scene argument and the game's StartCoroutine call.
		[HarmonyPatch(typeof(SceneEdit), "Start")]
		[HarmonyILManipulator]
		private static void RedirectMenuCoroutine(ILContext context)
		{
			foreach (var instruction in context.Body.Instructions)
			{
				if (instruction.OpCode != OpCodes.Call || !(instruction.Operand is Mono.Cecil.MethodReference method)) continue;
				if (method.FullName != "System.Collections.IEnumerator SceneEdit::InitMenuNative()") continue;
				instruction.Operand = context.Import(AccessTools.Method(typeof(ShortMenuLoader), nameof(InitMenuNative)));
				return;
			}
			PLogger.LogWarning("SceneEdit.Start has no InitMenuNative call. Using the method prefix only.");
		}

		[HarmonyPatch(typeof(SceneEdit), nameof(SceneEdit.InitMenuNative))]
		[HarmonyPrefix]
		private static bool ReplaceMenuLoad(SceneEdit __instance, ref IEnumerator __result)
		{
			__result = InitMenuNative(__instance);
			return false;
		}

		private static IEnumerator InitMenuNative(SceneEdit scene)
		{
			SceneEditInstance = scene;
			var menuList = new List<SMenuItem>();
			var menuGroupMemberDic = new Dictionary<int, List<int>>();

			SceneEditInstance.m_menuRidDic = new Dictionary<int, SMenuItem>();

			//We set time so the co-routines to be called can coordinate themselves.
			Time = UnityEngine.Time.realtimeSinceStartup;

			ThreadsDone = 0;
			yield return SceneEditInstance.StartCoroutine(ModFiles.Prepare());
			InitCategoryList(SceneEditInstance);

			PLogger.LogInfo($"Files began loading at: {WatchOverall.Elapsed}");

			// Prepare files concurrently but register in SceneEdit order. Equal-priority
			// items and RID collisions must not depend on which worker finishes first.
			var vanillaDone = false;
			var menusDone = false;
			var packagesDone = false;
			var hasMods = ModFiles.Current != null;
			if (hasMods)
			{
				var menus = GsModMenuLoad.GsMenuLoadStart(menuList, menuGroupMemberDic, () => vanillaDone);
				var packages = ModMenuLoad.ModMenuLoadStart(menuList, menuGroupMemberDic, () => vanillaDone && menusDone);
				scene.StartCoroutine(RunLoader(menus, () => menusDone = true));
				scene.StartCoroutine(RunLoader(packages, () => packagesDone = true));
			}
			else ThreadsDone = 2;
			var vanilla = VanillaMenuLoad.VanillaMenuLoadStart(menuList, menuGroupMemberDic);
			scene.StartCoroutine(RunLoader(vanilla, () => vanillaDone = true));
			while (!vanillaDone || (hasMods && (!menusDone || !packagesDone))) yield return null;

			PLogger.LogInfo($"All loaders finished at: {WatchOverall.Elapsed}.");

			//Calls the final function to complete setting up menu items.
			yield return SceneEditInstance.StartCoroutine(FixedInitMenu(menuList, SceneEditInstance.m_menuRidDic, menuGroupMemberDic));

			//Does something...
			yield return SceneEditInstance.StartCoroutine(CoLoadWait(SceneEditInstance));

			if (UseIconPreloader.Value)
			{
				//QuickEdit.EngageModPreLoader();
				BackgroundIconLoader.EngageVanillaPreloader();
			}

			PLogger.LogInfo($"Loading completely done at: {WatchOverall.Elapsed}.");
		}

		private static IEnumerator RunLoader(IEnumerator loader, Action onComplete)
		{
			while (true)
			{
				try
				{
					if (!loader.MoveNext()) break;
				}
				catch (Exception error)
				{
					PLogger.LogError(error);
					break;
				}
				yield return loader.Current;
			}
			ThreadsDone++;
			onComplete();
		}

		internal static void AddMenu(SMenuItem item, List<SMenuItem> items, Dictionary<int, List<int>> groups)
		{
			try
			{
				AddMenuItemToList(SceneEditInstance, item);
				items.Add(item);
				SceneEditInstance.m_menuRidDic[item.m_nMenuFileRID] = item;
				var parent = GetParentMenuFileName(item);
				if (!string.IsNullOrEmpty(parent))
				{
					var id = parent.GetHashCode();
					if (!groups.TryGetValue(id, out var members)) groups.Add(id, members = new List<int>());
					members.Add(item.m_nMenuFileRID);
				}
				else if (item.m_strCateName.Contains("set_") && !item.m_strMenuFileName.Contains("_del"))
				{
					item.m_bGroupLeader = true;
					item.m_listMember = new List<SMenuItem> { item };
				}
			}
			catch (Exception error) { PLogger.LogError($"Failed to add {item.m_strMenuFileName}: {error}"); }
		}

		private static HashSet<List<SMenuItem>> _sortedColors;

		[HarmonyPatch(typeof(SMenuItem), nameof(SMenuItem.SortColorItem))]
		[HarmonyPrefix]
		private static bool SortOnce(SMenuItem __instance)
		{
			if (_sortedColors == null) return true;
			var colors = __instance.m_listColorSet;
			return colors != null && colors.Count > 1 && _sortedColors.Add(colors);
		}

		private static IEnumerator FixedInitMenu(List<SMenuItem> menuList, IDictionary<int, SMenuItem> menuRidDic, Dictionary<int, List<int>> menuGroupMemberDic)
		{
			var watch = Stopwatch.StartNew();

			var time = UnityEngine.Time.realtimeSinceStartup;

			var listCategory = SceneEditInstance.CategoryList;

			foreach (var keyValuePair in menuGroupMemberDic)
			{
				if (menuRidDic.ContainsKey(keyValuePair.Key) && keyValuePair.Value != null && keyValuePair.Value.Count >= 1)
				{
					var sMenuItem = menuRidDic[keyValuePair.Key];
					sMenuItem.m_bGroupLeader = true;
					sMenuItem.m_listMember = new List<SMenuItem> { sMenuItem };

					foreach (var t in keyValuePair.Value)
					{
						sMenuItem.m_listMember.Add(menuRidDic[t]);
						sMenuItem.m_listMember[sMenuItem.m_listMember.Count - 1].m_bMember = true;
						sMenuItem.m_listMember[sMenuItem.m_listMember.Count - 1].m_leaderMenu = sMenuItem;
					}

					sMenuItem.m_listMember.Sort((x, y) => x.m_fPriority == y.m_fPriority ? 0 :
						x.m_fPriority < y.m_fPriority ? -1 :
						x.m_fPriority > y.m_fPriority ? 1 : 0);

					sMenuItem.m_listMember.Sort((x, y) => string.Compare(x.m_strMenuFileName, y.m_strMenuFileName, StringComparison.Ordinal));
				}
				else if (keyValuePair.Value == null)
				{
					PLogger.LogError("A key value in menuGroupMemberDic was nulled. SceneEditInstance value was skipped for processing as a result.");
				}
			}

			foreach (var keyValuePair2 in SceneEditInfo.m_dicPartsTypePair)
			{
				if (keyValuePair2.Value.m_eType == SceneEditInfo.CCateNameType.EType.Slider)
				{
					AddMenuItemToList(SceneEditInstance, new SMenuItem
					{
						m_mpn = keyValuePair2.Key,
						m_nSliderValue = 500,
						m_strCateName = keyValuePair2.Key.ToString(),
						m_strMenuName = keyValuePair2.Value.m_strBtnPartsTypeName,
						m_requestNewFace = keyValuePair2.Value.m_requestNewFace,
						m_requestFBFace = keyValuePair2.Value.m_requestFBFace,
#if COM3D25_UNITY_2022
						m_requestFBCres2Face = keyValuePair2.Value.m_requestFBCres2Face,
#endif
					});
				}
			}

			var grouped = watch.ElapsedMilliseconds;
			var matches = new Dictionary<MPN, Dictionary<string, List<SMenuItem>>>();
			foreach (var mi in menuList)
			{
				var category = mi.m_eColorSetMPN;
				if (category == MPN.null_mpn || !SceneEditInfo.m_dicPartsTypePair.ContainsKey(category)
					|| !SceneEditInstance.m_dicColor.TryGetValue(category, out var candidates)) continue;

				if (mi.m_strMenuNameInColorSet == null)
				{
					mi.m_listColorSet = candidates;
					continue;
				}

				if (!matches.TryGetValue(category, out var patterns))
					matches.Add(category, patterns = new Dictionary<string, List<SMenuItem>>());
				var pattern = mi.m_strMenuNameInColorSet.Replace("*", ".*");
				mi.m_strMenuNameInColorSet = pattern;
				if (!patterns.TryGetValue(pattern, out var colors))
				{
					try
					{
						var regex = new Regex(pattern);
						colors = candidates.FindAll(item => regex.IsMatch(item.m_strMenuFileName));
					}
					catch (ArgumentException error)
					{
						PLogger.LogWarning($"Invalid color pattern in {mi.m_strMenuFileName}: {error.Message}");
						colors = new List<SMenuItem>();
					}
					patterns.Add(pattern, colors);
				}
				// Filtered lists can be modified by other plugins after initialization.
				mi.m_listColorSet = new List<SMenuItem>(colors);
				if (BreakInterval.Value < UnityEngine.Time.realtimeSinceStartup - time)
				{
					yield return null;
					time = UnityEngine.Time.realtimeSinceStartup;
				}
			}

			var matched = watch.ElapsedMilliseconds;
			var costume = SceneEditInstance.modeType == ModeType.CostumeEdit;
			var hideProfile = costume || SceneEditInstance.maid.status.heroineType == HeroineType.Sub || SceneEditInstance.maid.boNPC;
			_sortedColors = new HashSet<List<SMenuItem>>();
			try
			{
				foreach (var category in listCategory)
				{
					category.SortPartsType();
					category.SortItem();
				}
			}
			finally { _sortedColors = null; }
			var sorted = watch.ElapsedMilliseconds;

			foreach (var category in listCategory)
			{
				switch (category.m_eCategory)
				{
					case SceneEditInfo.EMenuCategory.プロフィール:
						category.m_isEnabled = !hideProfile;
						break;
#if COM3D25_UNITY_2022
					case SceneEditInfo.EMenuCategory.ボディ選択:
#endif
					case SceneEditInfo.EMenuCategory.プリセット:
					case SceneEditInfo.EMenuCategory.ランダム:
						category.m_isEnabled = !costume;
						break;
					case SceneEditInfo.EMenuCategory.着衣設定:
						category.m_isEnabled = true;
						break;
					default:
						category.m_isEnabled = !(costume && category.m_eCategory == SceneEditInfo.EMenuCategory.セット)
							&& category.m_listPartsType.Exists(part => part.m_isEnabled);
						break;
				}
			}
			UpdatePanelCategory(SceneEditInstance);

			PLogger.LogInfo($"FixedInitMenu done in {watch.Elapsed} (groups={grouped} ms, colors={matched - grouped} ms, " +
				$"sort={sorted - matched} ms, panel={watch.ElapsedMilliseconds - sorted} ms)");
		}
	}
}
