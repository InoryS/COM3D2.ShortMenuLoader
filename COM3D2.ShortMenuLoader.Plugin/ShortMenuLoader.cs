using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Permissions;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using MaidStatus;
using ShortMenuLoader.Loaders;
using static SceneEdit;

[module: UnverifiableCode]
#if COM3D2
[assembly: SecurityPermission(SecurityAction.RequestMinimum, SkipVerification = true)]
#endif

namespace ShortMenuLoader
{
	[BepInPlugin(GUID, Name, PluginVersion)]
	[BepInDependency("ShortMenuVanillaDatabase", BepInDependency.DependencyFlags.SoftDependency)]
	internal class ShortMenuLoader : BaseUnityPlugin
	{
#if COM3D2
		public const string GUID = "ShortMenuLoader";
#else
		public const string GUID = "org.krypto5863.com3d2.shortmenuloader";
#endif
		public const string Name = "ShortMenuLoader";
		public const string PluginVersion = "1.8.0";

		private Harmony _harmony;
		public static ShortMenuLoader PlugInstance;
		public static SceneEdit SceneEditInstance;

		public static float Time;
		public static int ThreadsDone;
		internal static string[] FilesInModFolder;

		public static BepInEx.Logging.ManualLogSource PLogger;

		public static Stopwatch WatchOverall = new Stopwatch();
		public static ConfigEntry<float> BreakInterval;
		public static ConfigEntry<int> TimeoutLimit;
		public static ConfigEntry<bool> ChangeModPriority;
		public static ConfigEntry<bool> PutMenuFileNameInItemDescription;
		public static ConfigEntry<bool> UseIconPreloader;

		private void Awake()
		{
			PLogger = Logger;

			PLogger.LogDebug("Starting SML awake now...");

			PlugInstance = this;
			_harmony = Harmony.CreateAndPatchAll(typeof(ShortMenuLoader));
			_harmony.PatchAll(typeof(BackgroundIconLoader));

			PlugInstance.StartCoroutine(GsModMenuLoad.LoadCache());

			BreakInterval = Config.Bind("General", "Time Between Breaks in Seconds", 0.5f, "The break interval is the time between each break that the co-routine takes where it returns processing back to the main thread. After one frame, processing is given back to the co-routine. Higher values can help with low-end processing times but can cause instability if set too high. If after all of this you're still confused, leave it alone.");

			TimeoutLimit = Config.Bind("General", "Mutex Timeout Limit", 50000, "The time in milliseconds to wait for a mutex to unlock before declaring it stalled and restarting the work task. Raise this if you're getting erroneous timed out waiting for mutex errors. Higher values are perfectly safe but you'll be waiting around longer if an error really does occur and the mutex never unlocks. Values below the default are not recommended, this can and will cause errors.");
			ChangeModPriority = Config.Bind("General", "Add 10,000 to Mod Item Priority", false, "SceneEditInstance option simply adds 10,000 priority to all mod items loaded. Handy if you don't want mod items mix and matching with vanilla stuff or appearing before the remove button.");

			PutMenuFileNameInItemDescription = Config.Bind("General", "Append Menu file Names to Descriptions", false, "SceneEditInstance option appends menu file names to the descriptions of the items. Useful for modders or for users looking to take out certain mods. Will not work if activated when already in edit mode.");

			UseIconPreloader = Config.Bind("General", "Whether to use the IconPreloader for mod files.", true, "In some users with weaker computers, this can cause massive slowdowns or ram over-usage. For these users, it might be more desirable to leave this off.");
		}
		//Slightly out of scope but it serves to accomadate placing menu paths in descriptions. Silly kiss.
		[HarmonyPatch(typeof(ItemInfoWnd), nameof(ItemInfoWnd.Open))]
		[HarmonyPostfix]
		private static void GetInstance(ref ItemInfoWnd __instance)
		{
			if (!PutMenuFileNameInItemDescription.Value)
			{
				return;
			}

			__instance.m_uiInfo.overflowMethod = UILabel.Overflow.ResizeHeight;

			__instance.m_uiInfo.Wrap(__instance.m_uiInfo.text, out var wrapped);

			__instance.m_uiInfo.text = wrapped;
		}

		[HarmonyPatch(typeof(SceneEdit), nameof(ItemInfoWnd.Start))]
		[HarmonyPrefix]
		private static void GetInstance(ref SceneEdit __instance)
		{
			WatchOverall.Reset();

			WatchOverall.Start();
			SceneEditInstance = __instance;
		}

		[HarmonyPatch(typeof(SceneEdit), nameof(SceneEdit.InitMenuNative))]
		[HarmonyPrefix]
		private static bool ReplaceMenuLoad(SceneEdit __instance, ref IEnumerator __result)
		{
			SceneEditInstance = __instance;
			__result = InitMenuNative();
			return false;
		}

		private static IEnumerator InitMenuNative()
		{
			var menuList = new List<SMenuItem>();
			var menuGroupMemberDic = new Dictionary<int, List<int>>();

			SceneEditInstance.m_menuRidDic = new Dictionary<int, SMenuItem>();

			//We set time so the co-routines to be called can coordinate themselves.
			Time = UnityEngine.Time.realtimeSinceStartup;

			//Setting threads back to 0 in-case last load had a higher number.
			ThreadsDone = 0;
			//Calling it directly after threads are refixed. It'll load the directory in the background while other things load.
			//Temporarily disabled. It's a wittle buggy.

			FilesInModFolder = Directory.GetFiles(Paths.GameRootPath + "\\Mod", "*.*", SearchOption.AllDirectories);

			SceneEditInstance.InitCategoryList();

			PLogger.LogInfo($"Files began loading at: {WatchOverall.Elapsed}");

			//These coroutines hold the loading code for each type of item related file.
			PlugInstance.StartCoroutine(GsModMenuLoad.GsMenuLoadStart(menuList, menuGroupMemberDic));
			PlugInstance.StartCoroutine(ModMenuLoad.ModMenuLoadStart(menuList, menuGroupMemberDic));
			PlugInstance.StartCoroutine(VanillaMenuLoad.VanillaMenuLoadStart(menuList, menuGroupMemberDic));

			//In a sorta async fashion, while the threads are no complete, the coroutine will pass on processing to someone else.
			while (ThreadsDone != 3)
			{
				yield return null;
			}

			PLogger.LogInfo($"All loaders finished at: {WatchOverall.Elapsed}.");

			//Calls the final function to complete setting up menu items.
			yield return SceneEditInstance.StartCoroutine(FixedInitMenu(menuList, SceneEditInstance.m_menuRidDic, menuGroupMemberDic));

			//Does something...
			yield return SceneEditInstance.StartCoroutine(SceneEditInstance.CoLoadWait());

			if (UseIconPreloader.Value)
			{
				//QuickEdit.EngageModPreLoader();
				BackgroundIconLoader.EngageVanillaPreloader();
			}

			PLogger.LogInfo($"Loading completely done at: {WatchOverall.Elapsed}.");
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

			var listCategory = SceneEditInstance.m_listCategory;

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
					SceneEditInstance.AddMenuItemToList(new SMenuItem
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
			SceneEditInstance.UpdatePanel_Category();

			PLogger.LogInfo($"FixedInitMenu done in {watch.Elapsed}");

			//AccessTools.Method(typeof(SceneEdit), "UpdatePanel_Category").Invoke(@this, null);
		}
	}
}
