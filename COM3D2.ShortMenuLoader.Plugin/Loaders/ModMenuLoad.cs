using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace ShortMenuLoader.Loaders
{
	internal class ModMenuLoad
	{

		// Only managed metadata and the embedded icon bytes survive a scene change.
		private sealed class Package
		{
			internal string FileName;
			internal string Name;
			internal string Description;
			internal string CategoryName;
			internal MPN Category;
			internal MPN ColorCategory;
			internal string ColorPattern;
			internal MaidParts.PARTS_COLOR MultiColor = MaidParts.PARTS_COLOR.NONE;
			internal byte[] Icon;
		}

		private static ModFiles _source;
		private static List<Package> _packages;

		public static IEnumerator ModMenuLoadStart(List<SceneEdit.SMenuItem> menuList, Dictionary<int, List<int>> menuGroupMemberDic,
			Func<bool> canRegister = null)
		{
			var snapshot = ModFiles.Current;
			var packages = _packages;
			if (!ReferenceEquals(snapshot, _source) || !snapshot.IsCurrent)
			{
				var worker = Task.Factory.StartNew(() =>
				{
					var loaded = new List<Package>(snapshot.Packages.Count);
					foreach (var path in snapshot.Packages)
					{
						var package = new Package();
						if (ReadPackage(package, path)) loaded.Add(package);
					}
					return loaded;
				});
				while (!worker.IsCompleted) yield return null;
				if (worker.IsFaulted) throw worker.Exception;
				packages = worker.Result;
				_source = packages.Count == snapshot.Packages.Count && snapshot.IsCurrent ? snapshot : null;
				_packages = _source == null ? null : packages;
			}
			else ShortMenuLoader.PLogger.LogInfo($"Reusing {packages.Count} MOD packages");

			while (canRegister != null && !canRegister()) yield return null;
			while (GameMain.Instance.CharacterMgr.IsBusy()) yield return null;
			foreach (var package in packages)
			{
				var item = new SceneEdit.SMenuItem
				{
					m_bMod = true,
					m_strMenuFileName = package.FileName,
					m_nMenuFileRID = package.FileName.ToLower().GetHashCode(),
					m_strMenuName = package.Name,
					m_strInfo = package.Description,
					m_strCateName = package.CategoryName,
					m_mpn = package.Category,
					m_eColorSetMPN = package.ColorCategory,
					m_strMenuNameInColorSet = package.ColorPattern,
					m_pcMultiColorID = package.MultiColor,
					m_fPriority = 999f
				};
				if (ShortMenuLoader.PutMenuFileNameInItemDescription.Value) item.m_strInfo += "\n\n" + package.FileName;
				if (package.Icon != null && package.Icon.Length > 0)
				{
					var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
					try
					{
						if (texture.LoadImage(package.Icon)) item.m_texIcon = texture;
					}
					catch (Exception error) { ShortMenuLoader.PLogger.LogWarning($"Icon {package.FileName}: {error.Message}"); }
					if (item.m_texIcon == null) UnityEngine.Object.Destroy(texture);
				}
				ShortMenuLoader.AddMenu(item, menuList, menuGroupMemberDic);
				if (Time.realtimeSinceStartup - ShortMenuLoader.Time >= ShortMenuLoader.BreakInterval.Value)
				{
					yield return null;
					ShortMenuLoader.Time = Time.realtimeSinceStartup;
				}
			}
			ShortMenuLoader.PLogger.LogInfo($"MOD packages finished at {ShortMenuLoader.WatchOverall.Elapsed}");
		}

		private static bool ReadPackage(Package package, string fStrModFileName)
		{

			try
			{
				using (var fileStream = File.OpenRead(ModFiles.ReadPath(fStrModFileName)))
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
						package.Icon = binaryReader.ReadBytes(count);
						if (package.Icon.Length != count) throw new EndOfStreamException();
					}
					if (!string.IsNullOrEmpty(iconKey) && package.Icon == null)
						throw new InvalidDataException("Missing icon " + iconKey);

					package.FileName = Path.GetFileName(fStrModFileName);
					package.Name = strMenuName;
					package.Description = text4.Replace("《改行》", "\n");
					package.CategoryName = strCateName;
					try
					{
						package.Category = (MPN)Enum.Parse(typeof(MPN), package.CategoryName);
					}
					catch
					{
						ShortMenuLoader.PLogger.LogWarning("(カテゴリがありません。) There is no category called: " + package.CategoryName + " @ " + fStrModFileName);
						package.Category = MPN.null_mpn;
					}

					if (mpn != MPN.null_mpn)
					{
						package.ColorCategory = mpn;
						if (!string.IsNullOrEmpty(text6))
						{
							package.ColorPattern = text6;
						}
					}

					using (var stringReader = new StringReader(s))
					{
						string text7;
						while ((text7 = stringReader.ReadLine()) != null)
						{
							var array = text7.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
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
									package.MultiColor = pcMultiColorId;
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
