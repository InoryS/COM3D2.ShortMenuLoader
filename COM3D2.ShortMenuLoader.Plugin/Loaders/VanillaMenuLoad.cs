using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace ShortMenuLoader.Loaders
{
	internal class VanillaMenuLoad
	{
		public static IEnumerator VanillaMenuLoadStart(List<SceneEdit.SMenuItem> menuList, Dictionary<int, List<int>> menuGroupMemberDic)
		{
			while (GameMain.Instance.CharacterMgr.IsBusy()) yield return null;
			var database = GameMain.Instance.MenuDataBase;
			var wait = Stopwatch.StartNew();
			while (!database.JobFinished()) yield return null;
			wait.Stop();
			var files = ModFiles.Current;
			if (!ReferenceEquals(files, _files) || files == null || !ReferenceEquals(GameUty.FileSystem, _archive))
			{
				_icons.Clear();
				_files = files;
				_archive = GameUty.FileSystem;
			}
			var mode = ShortMenuLoader.SceneEditInstance.modeType;
			var cafe = mode == SceneEdit.ModeType.MaidCafe || mode == SceneEdit.ModeType.MaidCafeAfter;
			var count = database.GetDataSize();
			var checks = 0;
			for (var index = 0; index < count; index++)
			{
				if (Time.realtimeSinceStartup - ShortMenuLoader.Time >= ShortMenuLoader.BreakInterval.Value)
				{
					yield return null;
					ShortMenuLoader.Time = Time.realtimeSinceStartup;
				}
				database.SetIndex(index);
				var name = database.GetMenuFileName();
				if (string.IsNullOrEmpty(name) || files?.Menus.ContainsKey(name) == true) continue;
#if COM3D25_UNITY_2022
				if (name.Contains("_crc") || name.Contains("crc_")) continue;
#endif
				if (!cafe && !GameMain.Instance.CharacterMgr.status.IsHavePartsItem(name)) continue;
				try
				{
					var item = new SceneEdit.SMenuItem { m_strMenuFileName = name, m_nMenuFileRID = name.GetHashCode() };
					ReadMenuItemDataFromNative(item, index, out var icon);
					if (item.m_bMan) continue;
					if (!string.IsNullOrEmpty(icon))
					{
						if (!_icons.TryGetValue(icon, out var exists))
						{
							exists = GameUty.FileSystem.IsExistentFile(icon);
							_icons.Add(icon, exists);
							checks++;
						}
						if (exists) BackgroundIconLoader.RegisterRidIcon(item.m_nMenuFileRID, icon);
					}
					if (ShortMenuLoader.SceneEditInstance.editItemTextureCache.IsRegister(item.m_nMenuFileRID))
						ShortMenuLoader.AddMenu(item, menuList, menuGroupMemberDic);
				}
				catch (Exception error) { ShortMenuLoader.PLogger.LogError($"Vanilla menu {name}: {error}"); }
			}
			ShortMenuLoader.PLogger.LogInfo($"Vanilla: {count} rows, {checks} icon queries, database wait {wait.ElapsedMilliseconds} ms, finished at {ShortMenuLoader.WatchOverall.Elapsed}");
		}

		private static readonly Dictionary<string, bool> _icons = new Dictionary<string, bool>();
		private static ModFiles _files;
		private static object _archive;

		public static void ReadMenuItemDataFromNative(SceneEdit.SMenuItem mi, int menuDataBaseIndex, out string iconStr)
		{
			var menuDataBase = GameMain.Instance.MenuDataBase;
			menuDataBase.SetIndex(menuDataBaseIndex);
			mi.m_strMenuName = menuDataBase.GetMenuName();
			mi.m_strInfo = menuDataBase.GetItemInfoText();
			mi.m_mpn = (MPN)menuDataBase.GetCategoryMpn();
			mi.m_strCateName = menuDataBase.GetCategoryMpnText();
			mi.m_eColorSetMPN = (MPN)menuDataBase.GetColorSetMpn();
			mi.m_strMenuNameInColorSet = menuDataBase.GetMenuNameInColorSet();
			mi.m_pcMultiColorID = (MaidParts.PARTS_COLOR)menuDataBase.GetMultiColorId();
			mi.m_boDelOnly = menuDataBase.GetBoDelOnly();
			mi.m_fPriority = menuDataBase.GetPriority();
			mi.m_bMan = menuDataBase.GetIsMan();
			mi.m_bOld = menuDataBase.GetVersion() < 2000;
			iconStr = menuDataBase.GetIconS();

			if (ShortMenuLoader.PutMenuFileNameInItemDescription.Value)
			{
				mi.m_strInfo += $"\n\n{menuDataBase.GetMenuFileName()}";
			}
		}
	}
}
