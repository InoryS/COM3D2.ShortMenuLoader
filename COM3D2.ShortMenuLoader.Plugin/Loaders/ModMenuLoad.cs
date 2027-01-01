using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace ShortMenuLoader.Loaders
{
	internal class ModMenuLoad
	{

		public static IEnumerator ModMenuLoadStart(List<SceneEdit.SMenuItem> menuList, Dictionary<int, List<int>> menuGroupMemberDic)
		{
			var modIconLoads = new Dictionary<SceneEdit.SMenuItem, byte[]>();

			var loaderWorker = Task.Factory.StartNew(() =>
			{
				foreach (var mod in ShortMenuLoader.FilesInModFolder.Where(t => t.ToLower().EndsWith(".mod")))
				{
					var mi2 = new SceneEdit.SMenuItem();
					if (InitModMenuItemScript(mi2, mod, out var icon))
					{
						modIconLoads[mi2] = icon;
					}
				}
			});

			if (!loaderWorker.IsCompleted)
			{
				yield return new WaitUntil(() => loaderWorker.IsCompleted);
			}

			if (loaderWorker.IsFaulted)
			{
				ShortMenuLoader.PLogger.LogWarning($"Worker task failed due to an unexpected error! SceneEditInstance is considered a full failure: {loaderWorker.Exception?.InnerException?.Message}\n{loaderWorker.Exception.InnerException.StackTrace}\n\nwe will try restarting the load task...");

				yield return new WaitForSecondsRealtime(2);

				ShortMenuLoader.SceneEditInstance.StartCoroutine(ModMenuLoadStart(menuList, menuGroupMemberDic));

				yield break;
			}

			foreach (var kv in modIconLoads)
			{
				if (kv.Value == null || kv.Value.Length == 0) continue;
				var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
				if (texture.LoadImage(kv.Value)) kv.Key.m_texIcon = texture;
				else UnityEngine.Object.Destroy(texture);
				if (Time.realtimeSinceStartup - ShortMenuLoader.Time >= ShortMenuLoader.BreakInterval.Value)
				{
					yield return null;
					ShortMenuLoader.Time = Time.realtimeSinceStartup;
				}
			}

			//We wait until the manager is not busy because starting work while the manager is busy causes egregious bugs.
			if (GameMain.Instance.CharacterMgr.IsBusy())
			{
				yield return new WaitUntil(() => GameMain.Instance.CharacterMgr.IsBusy() == false);
			}

			foreach (var mi2 in modIconLoads.Keys)
			{
				//AccessTools.Method(typeof(SceneEdit), "AddMenuItemToList").Invoke(ShortMenuLoader.@this, new object[] { mi2 });
				ShortMenuLoader.SceneEditInstance.AddMenuItemToList(mi2);
				//this.AddMenuItemToList(mi2);
				menuList.Add(mi2);
				if (!ShortMenuLoader.SceneEditInstance.m_menuRidDic.ContainsKey(mi2.m_nMenuFileRID))
				{
					ShortMenuLoader.SceneEditInstance.m_menuRidDic.Add(mi2.m_nMenuFileRID, mi2);
				}
				else
				{
					ShortMenuLoader.SceneEditInstance.m_menuRidDic[mi2.m_nMenuFileRID] = mi2;
				}
				//string parentMenuName = AccessTools.Method(typeof(SceneEdit), "GetParentMenuFileName").Invoke(ShortMenuLoader.@this, new object[] { mi2 }) as string;
				var parentMenuName = SceneEdit.GetParentMenuFileName(mi2);
				//string parentMenuName = SceneEdit.GetParentMenuFileName(mi2);
				if (!string.IsNullOrEmpty(parentMenuName))
				{
					var hashCode = parentMenuName.GetHashCode();
					if (!menuGroupMemberDic.ContainsKey(hashCode))
					{
						menuGroupMemberDic.Add(hashCode, new List<int>());
					}
					menuGroupMemberDic[hashCode].Add(mi2.m_strMenuFileName.ToLower().GetHashCode());
				}
				else if (mi2.m_strCateName.IndexOf("set_", StringComparison.Ordinal) != -1 && mi2.m_strMenuFileName.IndexOf("_del", StringComparison.Ordinal) == -1)
				{
					mi2.m_bGroupLeader = true;
					mi2.m_listMember = new List<SceneEdit.SMenuItem> { mi2 };
				}

				if (ShortMenuLoader.BreakInterval.Value < Time.realtimeSinceStartup - ShortMenuLoader.Time)
				{
					yield return null;
					ShortMenuLoader.Time = Time.realtimeSinceStartup;
				}
			}
			ShortMenuLoader.ThreadsDone++;
			ShortMenuLoader.PLogger.LogInfo($".Mods finished loading at: {ShortMenuLoader.WatchOverall.Elapsed}");
		}

		public static bool InitModMenuItemScript(SceneEdit.SMenuItem mi, string fStrModFileName, out byte[] icon)
		{
			icon = null;

			try
			{
				using (var fileStream = File.OpenRead(fStrModFileName))
				using (var binaryReader = new BinaryReader(fileStream, Encoding.UTF8))
				{
					var text = binaryReader.ReadString();
					if (text != "CM3D2_MOD")
					{
						ShortMenuLoader.PLogger.LogError("InitModMenuItemScript (例外 : ヘッダーファイルが不正です。) The following header for this file indicates that this is not a mod file: " + text + " @ " + fStrModFileName);

						return false;
					}
					binaryReader.ReadInt32();
					var iconKey = binaryReader.ReadString();
					binaryReader.ReadString();
					var strMenuName = binaryReader.ReadString();
					var strCateName = binaryReader.ReadString();
					var text4 = binaryReader.ReadString();
					var text5 = binaryReader.ReadString();
					MPN mpn;

					try
					{
						mpn = (MPN)Enum.Parse(typeof(MPN), text5);
					}
					catch
					{
						ShortMenuLoader.PLogger.LogError("(カテゴリがありません。) There is no category called: " + text5 + " @ " + fStrModFileName);

						return false;
					}
					var text6 = string.Empty;

					if (mpn != MPN.null_mpn)
					{
						text6 = binaryReader.ReadString();
					}

					var s = binaryReader.ReadString();
					var resourceCount = binaryReader.ReadInt32();
					if (resourceCount < 0) throw new InvalidDataException("Invalid resource count");
					for (var i = 0; i < resourceCount; i++)
					{
						var key = binaryReader.ReadString();
						var count = binaryReader.ReadInt32();
						if (count < 0 || count > fileStream.Length - fileStream.Position)
							throw new InvalidDataException("Invalid resource length");
						if (key != iconKey || string.IsNullOrEmpty(iconKey))
						{
							fileStream.Seek(count, SeekOrigin.Current);
							continue;
						}
						icon = binaryReader.ReadBytes(count);
						if (icon.Length != count) throw new EndOfStreamException();
					}
					if (!string.IsNullOrEmpty(iconKey) && icon == null)
						throw new InvalidDataException("Missing icon " + iconKey);

					mi.m_bMod = true;
					mi.m_strMenuFileName = Path.GetFileName(fStrModFileName);
					mi.m_nMenuFileRID = mi.m_strMenuFileName.ToLower().GetHashCode();
					mi.m_strMenuName = strMenuName;
					mi.m_strInfo = text4.Replace("《改行》", "\n");
					mi.m_strCateName = strCateName;

					if (ShortMenuLoader.PutMenuFileNameInItemDescription.Value)
					{
						mi.m_strInfo += $"\n\n{Path.GetFileName(fStrModFileName)}";
					}

					try
					{
						mi.m_mpn = (MPN)Enum.Parse(typeof(MPN), mi.m_strCateName);
					}
					catch
					{
						ShortMenuLoader.PLogger.LogWarning("(カテゴリがありません。) There is no category called: " + mi.m_strCateName + " @ " + fStrModFileName);
						mi.m_mpn = MPN.null_mpn;
					}

					if (mpn != MPN.null_mpn)
					{
						mi.m_eColorSetMPN = mpn;
						if (!string.IsNullOrEmpty(text6))
						{
							mi.m_strMenuNameInColorSet = text6;
						}
					}

					mi.m_fPriority = 999f;

					using (var stringReader = new StringReader(s))
					{
						string text7;
						while ((text7 = stringReader.ReadLine()) != null)
						{
							var array = text7.Split(new[]
							{
					'\t',
					' '
							}, StringSplitOptions.RemoveEmptyEntries);
							if (array.Length > 0 && array[0] == "テクスチャ変更")
							{
								var pcMultiColorId = MaidParts.PARTS_COLOR.NONE;
								if (array.Length == 6)
								{
									var text8 = array[5];
									try
									{
										pcMultiColorId = (MaidParts.PARTS_COLOR)Enum.Parse(typeof(MaidParts.PARTS_COLOR), text8.ToUpper());
									}
									catch
									{
										ShortMenuLoader.PLogger.LogError("(無限色IDがありません。) There is no infinite color ID called: " + text8 + " @ " + fStrModFileName);
									}
									mi.m_pcMultiColorID = pcMultiColorId;
								}
							}
						}
					}
				}
			}
			catch (Exception ex)
			{
				ShortMenuLoader.PLogger.LogError("InitModMenuItemScript The following MOD item menu file could not be loaded (MODアイテムメニューファイルが読み込めませんでした。) : " + fStrModFileName + "\n\n" + ex.Message + "\n" + ex.StackTrace);
				return false;
			}
			return true;
		}
	}
}
