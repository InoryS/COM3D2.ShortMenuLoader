using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;

namespace ShortMenuLoader.Loaders
{
	internal class GsModMenuLoad
	{
		private static readonly string CacheFile = Path.Combine(BepInEx.Paths.CachePath, "ShortMenuLoaderCache.names.v5.bin");
		private static readonly string LegacyFile = Path.Combine(BepInEx.Paths.CachePath, "ShortMenuLoaderCache.names.v4.json");
		private static Task<Dictionary<string, MenuStub>> _initialCache;
		private static Dictionary<string, MenuStub> _cache;
		private static ModFiles _validated;
		private static List<KeyValuePair<string, string>> _failed;

		private static Dictionary<string, MenuStub> ImportJson()
		{
			var serializer = new JsonSerializer { CheckAdditionalContent = true };
			serializer.Converters.Add(new Newtonsoft.Json.Converters.StringEnumConverter { AllowIntegerValues = false });
			using (var reader = File.OpenText(LegacyFile))
			using (var json = new JsonTextReader(reader))
				return serializer.Deserialize<Dictionary<string, MenuStub>>(json)
					?? throw new InvalidDataException("Missing menu cache");
		}

		internal static void LoadCache()
		{
			_validated = null;
			_initialCache = Task.Factory.StartNew(() =>
			{
				var timer = Stopwatch.StartNew();
				try
				{
					if (File.Exists(CacheFile)) return MenuCache.Read(CacheFile);
					// Publish the migration only after checking the current Mod snapshot.
					_retryWrite = true;
					if (File.Exists(LegacyFile)) return ImportJson();
				}
				catch (Exception error)
				{
					_retryWrite = true;
					ShortMenuLoader.PLogger.LogWarning($"Rebuilding unreadable menu cache: {error.Message}");
				}
				finally { ShortMenuLoader.PLogger.LogInfo($"Menu cache read: {timer.ElapsedMilliseconds} ms"); }
				return new Dictionary<string, MenuStub>();
			});
		}

		private static readonly object WriteLock = new object();
		private static Dictionary<string, MenuStub> _pending;
		private static volatile bool _retryWrite;

		private static void SaveCache(Dictionary<string, MenuStub> cache)
		{
			// Workers build a fresh dictionary. A pending writer owns an immutable snapshot.
			System.Threading.Interlocked.Exchange(ref _pending, cache);
			_retryWrite = false;
			Task.Factory.StartNew(() =>
			{
				lock (WriteLock)
				{
					if (!ReferenceEquals(cache, _pending)) return;
					var timer = Stopwatch.StartNew();
					var temporary = CacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
					try
					{
						MenuCache.Write(temporary, cache);
						if (File.Exists(CacheFile)) File.Replace(temporary, CacheFile, null);
						else File.Move(temporary, CacheFile);
						System.Threading.Interlocked.CompareExchange(ref _pending, null, cache);
						ShortMenuLoader.PLogger.LogInfo($"Menu cache saved in {timer.ElapsedMilliseconds} ms");
					}
					catch (Exception error)
					{
						_retryWrite = true;
						ShortMenuLoader.PLogger.LogWarning($"Cache write failed, retrying on next edit: {error.Message}");
						try { File.Delete(temporary); }
						catch (Exception cleanup) { ShortMenuLoader.PLogger.LogWarning(cleanup.Message); }
					}
				}
			});
		}

		public static IEnumerator GsMenuLoadStart(List<SceneEdit.SMenuItem> menuList, Dictionary<int, List<int>> menuGroupMemberDic,
			Func<bool> canRegister = null)
		{
			var snapshot = ModFiles.Current;
			var files = snapshot.Menus;
			var wait = Stopwatch.StartNew();
			if (_initialCache != null)
			{
				while (!_initialCache.IsCompleted) yield return null;
				_cache = _initialCache.Result;
				_initialCache = null;
			}
			var cacheWait = wait.ElapsedMilliseconds;
			var previous = _cache;
			var next = previous;
			var sameSnapshot = ReferenceEquals(_validated, snapshot) && snapshot.IsCurrent;
			if (sameSnapshot && _failed.Count == 0)
			{
				if (_retryWrite) SaveCache(next);
				ShortMenuLoader.PLogger.LogInfo($"Reusing {next.Count} validated menus");
			}
			else
			{
				// Retry unreadable entries without re-statting every successful menu. Never mutate
				// the previous dictionary since an asynchronous writer can still be using it.
				var failures = new List<KeyValuePair<string, string>>();
				var retry = _failed;
				var hits = sameSnapshot ? previous.Count : 0;
				long workerEnd = 0;
				var worker = Task.Factory.StartNew(() =>
				{
					next = sameSnapshot ? new Dictionary<string, MenuStub>(previous) : new Dictionary<string, MenuStub>(previous.Count);
					IEnumerable<KeyValuePair<string, string>> pending = files;
					if (sameSnapshot) pending = retry;
					foreach (var pair in pending)
					{
						var name = pair.Key;
						if (IsVariant(name) || name.StartsWith("mod_", StringComparison.Ordinal)) continue;
						try
						{
							var info = new FileInfo(ModFiles.ReadPath(pair.Value));
							var modified = info.LastWriteTimeUtc;
							var length = info.Length;
							if (previous.TryGetValue(name, out var stub) && stub != null && stub.DateModified == modified
								&& stub.Length == length && string.Equals(stub.SourcePath, pair.Value, StringComparison.Ordinal))
							{
								next.Add(name, stub);
								hits++;
							}
							else if (!ReadMenu(next, name, pair.Value, modified, length)) failures.Add(pair);
						}
						catch (Exception error)
						{
							failures.Add(pair);
							ShortMenuLoader.PLogger.LogWarning($"Skipping {pair.Value}: {error.Message}");
						}
					}
					workerEnd = wait.ElapsedMilliseconds;
				});
				while (!worker.IsCompleted) yield return null;
				var resumed = wait.ElapsedMilliseconds;
				if (worker.IsFaulted) throw worker.Exception;
				_cache = next;
				_failed = failures;
				_validated = snapshot.IsCurrent ? snapshot : null;
				if (hits != previous.Count || hits != next.Count || _retryWrite) SaveCache(next);
				ShortMenuLoader.PLogger.LogInfo($"Menu worker: cache wait={cacheWait} ms, scan/parse={workerEnd - cacheWait} ms, resume={resumed - workerEnd} ms, hits={hits}, parsed={next.Count - hits}, failed={failures.Count}, session={sameSnapshot}");
			}
			while (canRegister != null && !canRegister()) yield return null;
			while (GameMain.Instance.CharacterMgr.IsBusy()) yield return null;
			foreach (var pair in next)
			{
				var stub = pair.Value;
				// Iconless menus are internal variants, not selectable items. Check the
				// metadata before registration so they cannot enter color or group lists,
				// including when reusing a cache or a RID registered by another menu.
				if (stub.ManMenu || string.IsNullOrEmpty(stub.Icon)) continue;
				var item = new SceneEdit.SMenuItem
				{
					m_strMenuFileName = pair.Key,
					m_nMenuFileRID = pair.Key.GetHashCode(),
					m_strMenuName = stub.Name ?? string.Empty,
					m_strInfo = stub.Description ?? string.Empty,
					m_strCateName = stub.CustomCategory ?? stub.Category.ToString(),
					m_mpn = stub.Category,
					m_eColorSetMPN = stub.ColorSetMpn,
					m_strMenuNameInColorSet = stub.ColorSetMenu,
					m_pcMultiColorID = stub.MultiColorId,
					m_boDelOnly = stub.DelMenu,
					m_collabo = stub.Collabo,
					m_fPriority = stub.Priority
				};
				if (ShortMenuLoader.PutMenuFileNameInItemDescription.Value && !item.m_strInfo.Contains("\n\n" + pair.Key))
					item.m_strInfo += "\n\n" + pair.Key;
				if (ShortMenuLoader.ChangeModPriority.Value)
					item.m_fPriority = 10000 + (item.m_fPriority <= 0 ? 1 : item.m_fPriority);
				BackgroundIconLoader.RegisterRidIcon(item.m_nMenuFileRID, stub.Icon);
				ShortMenuLoader.AddMenu(item, menuList, menuGroupMemberDic);
				if (Time.realtimeSinceStartup - ShortMenuLoader.Time >= ShortMenuLoader.BreakInterval.Value)
				{
					yield return null;
					ShortMenuLoader.Time = Time.realtimeSinceStartup;
				}
			}
			ShortMenuLoader.PLogger.LogInfo($"Standard mods finished loading at: {ShortMenuLoader.WatchOverall.Elapsed}");
		}

		private static bool IsVariant(string name)
		{
			return name.Contains("_zurashi") || name.Contains("_mekure");
		}

		private static bool ReadMenu(Dictionary<string, MenuStub> cache, string fStrMenuFileName, string path, DateTime modified, long length)
		{
			var text6 = string.Empty;
			var text7 = string.Empty;

			var cacheEntry = new MenuStub { MultiColorId = MaidParts.PARTS_COLOR.NONE };

			try
			{
				cacheEntry.DateModified = modified;
				cacheEntry.SourcePath = path;
				cacheEntry.Length = length;
				using (var binaryReader = new BinaryReader(File.OpenRead(ModFiles.ReadPath(path)), Encoding.UTF8))
				{
					var text = binaryReader.ReadString();

					if (text != "CM3D2_MENU")
					{
						ShortMenuLoader.PLogger.LogError("ProcScriptBin (例外 : ヘッダーファイルが不正です。) The header indicates a file type that is not a menu file!" + text + " @ " + fStrMenuFileName);

						return false;
					}

					binaryReader.ReadInt32();
					binaryReader.ReadString();
					binaryReader.ReadString();
					binaryReader.ReadString();
					binaryReader.ReadString();
					binaryReader.ReadInt32();
					string text5 = null;

					while (true)
					{
						int num4 = binaryReader.ReadByte();
						text7 = text6;
						text6 = string.Empty;
						if (num4 == 0)
						{
							break;
						}
						for (var i = 0; i < num4; i++)
						{
							text6 = text6 + "\"" + binaryReader.ReadString() + "\" ";
						}
						if (text6 != string.Empty)
						{
							var stringCom = UTY.GetStringCom(text6);
							var stringList = UTY.GetStringList(text6);
							switch (stringCom)
							{
								case "name" when stringList.Length > 1:
									{
										var text8 = stringList[1];
										var text9 = string.Empty;
										var j = 0;
										while (j < text8.Length && text8[j] != '\u3000' && text8[j] != ' ')
										{
											text9 += text8[j];
											j++;
										}
										while (j < text8.Length)
										{
											j++;
										}
										cacheEntry.Name = text9;
										break;
									}
								case "name":
									ShortMenuLoader.PLogger.LogWarning("Menu file has no name and an empty description will be used instead." + " @ " + fStrMenuFileName);

									cacheEntry.Name = "";
									break;

								case "setumei" when stringList.Length > 1:
									cacheEntry.Description = stringList[1].Replace("《改行》", "\n");
									break;

								case "setumei":
									if (ShortMenuLoader.WarnOnEmptyModDescription.Value)
										ShortMenuLoader.PLogger.LogWarning("Menu file has no description (setumei) and an empty description will be used instead." + " @ " + fStrMenuFileName);

									cacheEntry.Description = "";
									break;

								case "category" when stringList.Length > 1:
									{
										var strCateName = stringList[1].ToLowerInvariant();

										try
										{
											cacheEntry.Category = (MPN)Enum.Parse(typeof(MPN), strCateName, true);
											cacheEntry.CustomCategory = null;
										}
										catch (ArgumentException)
										{
											// Match SceneEdit for custom categories supplied by other plugins.
											cacheEntry.Category = MPN.null_mpn;
											cacheEntry.CustomCategory = strCateName;
											ShortMenuLoader.PLogger.LogWarning($"Unknown category {strCateName} in {fStrMenuFileName}");
										}

										break;
									}
								case "category":
									ShortMenuLoader.PLogger.LogWarning("The following menu file has a category parent with no category: " + fStrMenuFileName);
									return false;

								case "color_set" when stringList.Length > 1:
									{
										try
										{
											cacheEntry.ColorSetMpn = (MPN)Enum.Parse(typeof(MPN), stringList[1], true);
										}
										catch
										{
											ShortMenuLoader.PLogger.LogWarning($"Unknown color category {stringList[1]} in {fStrMenuFileName}");
										}
										if (stringList.Length >= 3)
										{
											cacheEntry.ColorSetMenu = stringList[2].ToLower();
										}

										break;
									}
								case "color_set":
									ShortMenuLoader.PLogger.LogWarning("A color_set entry exists but is otherwise empty" + " @ " + fStrMenuFileName);
									break;

								case "tex":
								case "テクスチャ変更":
									{
										if (stringList.Length == 6)
										{
											var text10 = stringList[5];
											MaidParts.PARTS_COLOR pcMultiColorId;
											try
											{
												pcMultiColorId = (MaidParts.PARTS_COLOR)Enum.Parse(typeof(MaidParts.PARTS_COLOR), text10.ToUpper());
											}
											catch
											{
												ShortMenuLoader.PLogger.LogWarning($"Unknown color ID {text10} in {fStrMenuFileName}");
												pcMultiColorId = MaidParts.PARTS_COLOR.NONE;
											}
											cacheEntry.MultiColorId = pcMultiColorId;
										}

										break;
									}
								case "icon":
								case "icons":
									{
										if (stringList.Length > 1)
										{
											text5 = stringList[1];
										}
										else
										{
											ShortMenuLoader.PLogger.LogError("The following menu file has an icon entry but no field set: " + fStrMenuFileName);

											return false;
										}

										break;
									}
								case "saveitem" when stringList.Length > 1:
									{
										var text11 = stringList[1];
										if (string.IsNullOrEmpty(text11))
										{
											ShortMenuLoader.PLogger.LogWarning("SaveItem is either null or empty." + " @ " + fStrMenuFileName);
										}

										break;
									}
								case "saveitem":
									ShortMenuLoader.PLogger.LogWarning("A saveitem entry exists with nothing set in the field @ " + fStrMenuFileName);
									break;

								case "collabo":
									cacheEntry.Collabo = true;
									break;

								case "unsetitem":
									cacheEntry.DelMenu = true;
									break;

								case "priority" when stringList.Length > 1:
									cacheEntry.Priority = float.Parse(stringList[1]);
									break;

								case "priority":
									ShortMenuLoader.PLogger.LogError("The following menu file has a priority entry but no field set. A default value of 10000 will be used: " + fStrMenuFileName);

									cacheEntry.Priority = 10000f;
									break;

								case "メニューフォルダ" when stringList.Length > 1:
									{
										if (stringList[1].ToLower() == "man")
										{
											cacheEntry.ManMenu = true;
										}

										break;
									}
								case "メニューフォルダ":
									ShortMenuLoader.PLogger.LogError("A a menu with a menu folder setting (メニューフォルダ) has an entry but no field set: " + fStrMenuFileName);

									return false;
							}
						}
					}

					if (!string.IsNullOrEmpty(text5)) cacheEntry.Icon = text5;
				}
			}
			catch (Exception ex2)
			{
				ShortMenuLoader.PLogger.LogError(string.Concat("Exception when reading: ", fStrMenuFileName, "\nThe line currently being processed, likely the issue (現在処理中だった行): ", text6, "\nPrevious line (以前の行): ", text7, "\n\n", ex2.Message, "\n", ex2.StackTrace));

				return false;
			}

			cache[fStrMenuFileName] = cacheEntry;

			return true;
		}
	}
}
