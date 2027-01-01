using System;
using System.Collections.Generic;
using BepInEx.Bootstrap;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;

namespace ShortMenuLoader
{
	internal static class ItemManagerCompat
	{
		internal static void Install(Harmony harmony)
		{
			if (!Chainloader.PluginInfos.TryGetValue("net.perdition.com3d2.editmodeitemmanager", out var plugin)
				|| plugin.Instance == null || plugin.Metadata.Version != new Version(1, 1, 0)) return;
			try
			{
				var check = AccessTools.DeclaredMethod(plugin.Instance.GetType(), "CheckNewItems", new[] { typeof(SceneEdit) });
				if (check == null || !check.IsStatic) return;
				harmony.CreateProcessor(check).AddILManipulator(AccessTools.Method(typeof(ItemManagerCompat), nameof(IndexNames))).Patch();
			}
			catch (Exception error)
			{
				ShortMenuLoader.PLogger.LogWarning("EditModeItemManager optimization unavailable: " + error.Message);
			}
		}

		// CheckNewItems snapshots unique dictionary keys, removes each visible filename,
		// then visits the remaining items in dictionary order to update the unseen flags.
		private sealed class RemainingNames
		{
			private readonly List<string> _order;
			private readonly HashSet<string> _remaining;

			public RemainingNames(IEnumerable<string> keys)
			{
				_order = new List<string>(keys);
				_remaining = new HashSet<string>(_order, StringComparer.Ordinal);
			}

			public bool Remove(string name) => _remaining.Remove(name);

			public List<string>.Enumerator GetEnumerator()
			{
				_order.RemoveAll(name => !_remaining.Contains(name));
				return _order.GetEnumerator();
			}
		}

		private static void IndexNames(ILContext context)
		{
			// Only change the three operations on the first local in the known 1.1.0 layout.
			// Leave the original loops, item creation, save and UI events in place.
			var body = context.Body;
			var listType = context.Import(typeof(List<string>)).FullName;
			if (body.Variables.Count == 0 || body.Variables[0].VariableType.FullName != listType) return;
			Instruction copy = null, remove = null, enumerate = null;
			foreach (var instruction in body.Instructions)
			{
				if (!(instruction.Operand is MethodReference method)) continue;
				if (method is GenericInstanceMethod generic && method.Name == "ToList"
					&& method.DeclaringType.FullName == "System.Linq.Enumerable" && generic.GenericArguments[0].FullName == "System.String"
					&& instruction.Next?.OpCode == OpCodes.Stloc_0 && (instruction.Previous?.Operand as MethodReference)?.Name == "get_Keys")
					copy = instruction;
				if (method.DeclaringType.FullName != listType || instruction.OpCode != OpCodes.Callvirt) continue;
				if (method.Name == "Remove" && instruction.Previous?.Previous?.Previous?.OpCode == OpCodes.Ldloc_0) remove = instruction;
				if (method.Name == "GetEnumerator" && instruction.Previous?.OpCode == OpCodes.Ldloc_0) enumerate = instruction;
			}
			if (copy == null || remove == null || enumerate == null) return;

			var names = typeof(RemainingNames);
			body.Variables[0].VariableType = context.Import(names);
			copy.OpCode = OpCodes.Newobj;
			copy.Operand = context.Import(names.GetConstructor(new[] { typeof(IEnumerable<string>) }));
			remove.Operand = context.Import(names.GetMethod(nameof(RemainingNames.Remove)));
			enumerate.Operand = context.Import(names.GetMethod(nameof(RemainingNames.GetEnumerator)));
		}
	}
}
