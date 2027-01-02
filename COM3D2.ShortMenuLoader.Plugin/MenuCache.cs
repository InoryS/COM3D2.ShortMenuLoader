using System;
using System.Collections.Generic;
using System.IO;

namespace ShortMenuLoader
{
	internal static class MenuCache
	{
		internal static Dictionary<string, MenuStub> Read(string path)
		{
			return CacheStream.ReadCache(path, reader =>
			{
				var categories = new EnumNames<MPN>();
				var colors = new EnumNames<MaidParts.PARTS_COLOR>();
				var count = reader.ReadCount(36);
				var menus = new Dictionary<string, MenuStub>(count);
				for (var i = 0; i < count; i++)
				{
					var key = reader.ReadString();
					var item = new MenuStub
					{
						SourcePath = reader.ReadString(),
						Length = reader.ReadInt64(),
						DateModified = new DateTime(reader.ReadInt64(), DateTimeKind.Utc),
						Name = reader.ReadOptional(),
						Icon = reader.ReadOptional(),
						Description = reader.ReadOptional(),
						Category = categories.Read(reader),
						CustomCategory = reader.ReadOptional(),
						ColorSetMpn = categories.Read(reader),
						ColorSetMenu = reader.ReadOptional(),
						MultiColorId = colors.Read(reader),
						DelMenu = reader.ReadBoolean(),
						ManMenu = reader.ReadBoolean(),
						Priority = reader.ReadSingle(),
						Collabo = reader.ReadBoolean()
					};
					if (key.Length == 0 || item.SourcePath.Length == 0 || item.Length < 0)
						throw new InvalidDataException("Invalid menu record");
					menus.Add(key, item);
				}
				return menus;
			});
		}

		internal static void Write(string path, Dictionary<string, MenuStub> menus)
		{
			CacheStream.WriteCache(path, writer =>
			{
				var categories = new EnumNames<MPN>();
				var colors = new EnumNames<MaidParts.PARTS_COLOR>();
				writer.Write(menus.Count);
				foreach (var pair in menus)
				{
					var item = pair.Value;
					writer.Write(pair.Key);
					writer.Write(item.SourcePath);
					writer.Write(item.Length);
					writer.Write(item.DateModified.Ticks);
					CacheStream.WriteOptional(writer, item.Name);
					CacheStream.WriteOptional(writer, item.Icon);
					CacheStream.WriteOptional(writer, item.Description);
					categories.Write(writer, item.Category);
					CacheStream.WriteOptional(writer, item.CustomCategory);
					categories.Write(writer, item.ColorSetMpn);
					CacheStream.WriteOptional(writer, item.ColorSetMenu);
					colors.Write(writer, item.MultiColorId);
					writer.Write(item.DelMenu);
					writer.Write(item.ManMenu);
					writer.Write(item.Priority);
					writer.Write(item.Collabo);
				}
			});
		}
	}
}
