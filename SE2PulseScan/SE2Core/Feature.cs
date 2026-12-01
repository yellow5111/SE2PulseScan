using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Keen.VRage.Core;
using Keen.VRage.Library.Utils;

namespace SE2Core;

internal sealed class Feature
{
	private enum PatchKind
	{
		Prefix,
		Postfix
	}

	private sealed class PatchSpec(Type? target, string? targetTypeName, string method, Type hooks, string patch, PatchKind kind, Type[]? args, Func<MethodBase, bool>? pick, bool allOverloads)
	{
		public PatchKind Kind { get; } = kind;

		public List<MethodBase> Targets { get; } = new List<MethodBase>();

		public MethodInfo? PatchMethod { get; private set; }

		public void Resolve(List<string> missing)
		{
			Type type = target;
			if (type == null)
			{
				type = Bind.Type(targetTypeName, out string why);
				if (type == null)
				{
					missing.Add(why);
					return;
				}
			}
			if (allOverloads)
			{
				List<MethodBase> list = Bind.Methods(type, method, pick);
				if (list.Count == 0)
				{
					missing.Add(Bind.Short(type) + "." + method + " not found");
					return;
				}
				Targets.AddRange(list);
			}
			else
			{
				MethodBase methodBase = Bind.Method(type, method, args, pick, out string why2);
				if (methodBase == null)
				{
					missing.Add(why2);
					return;
				}
				Targets.Add(methodBase);
			}
			PatchMethod = hooks.GetMethod(patch, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (PatchMethod == null)
			{
				missing.Add($"patch method {hooks.Name}.{patch} not found (plugin bug)");
				return;
			}
			foreach (MethodBase target in Targets)
			{
				HashSet<string> hashSet = (from p in target.GetParameters()
					select p.Name).ToHashSet();
				ParameterInfo[] parameters = PatchMethod.GetParameters();
				for (int num = 0; num < parameters.Length; num++)
				{
					string text = parameters[num].Name ?? "";
					if (text.StartsWith("___"))
					{
						if (AccessTools.Field(target.DeclaringType, text.Substring(3)) == null)
						{
							missing.Add($"{Bind.Short(type)}.{target.Name}: field {text.Substring(3)} (used by {patch}) is gone");
						}
					}
					else if (!text.StartsWith("__") && !hashSet.Contains(text))
					{
						missing.Add($"{Bind.Short(type)}.{target.Name} no longer has parameter '{text}' (used by {patch})");
					}
				}
			}
		}
	}

	private static readonly List<Feature> Defined = new List<Feature>();

	private static readonly Dictionary<(Module, int), (Feature Owner, bool IsPrefix)> PatchOwners = new Dictionary<(Module, int), (Feature, bool)>();

	private static readonly HashSet<MethodBase> Guarded = new HashSet<MethodBase>();

	private static Harmony? _harmony;

	private readonly Action<Feature> _declare;

	private readonly Feature[] _dependsOn;

	private readonly List<string> _missing = new List<string>();

	private readonly List<PatchSpec> _specs = new List<PatchSpec>();

	private readonly List<(MethodBase Target, MethodInfo Patch)> _applied = new List<(MethodBase, MethodInfo)>();

	private int _errors;

	internal static readonly List<string> Unattributed = new List<string>();

	public static bool Offline { get; internal set; }

	public static IReadOnlyList<Feature> All => Defined;

	public string Name { get; }

	public bool On { get; private set; }

	public string? OffReason { get; private set; }

	internal bool Passes
	{
		get
		{
			if (_missing.Count == 0)
			{
				return DepsOn();
			}
			return false;
		}
	}

	public static event Action<string>? Notice;

	private Feature(string name, Action<Feature> declare, Feature[] dependsOn)
	{
		Name = name;
		_declare = declare;
		_dependsOn = dependsOn;
	}

	public static Feature Define(string name, Action<Feature> declare, params Feature[] dependsOn)
	{
		Feature feature = new Feature(name, declare, dependsOn);
		Defined.Add(feature);
		return feature;
	}

	public void Prefix(Type target, string method, Type hooks, string patch, Type[]? args = null, Func<MethodBase, bool>? pick = null, bool allOverloads = false)
	{
		Add(target, null, method, hooks, patch, PatchKind.Prefix, args, pick, allOverloads);
	}

	public void Prefix(string targetType, string method, Type hooks, string patch, Type[]? args = null, Func<MethodBase, bool>? pick = null, bool allOverloads = false)
	{
		Add(null, targetType, method, hooks, patch, PatchKind.Prefix, args, pick, allOverloads);
	}

	public void Postfix(Type target, string method, Type hooks, string patch, Type[]? args = null, Func<MethodBase, bool>? pick = null, bool allOverloads = false)
	{
		Add(target, null, method, hooks, patch, PatchKind.Postfix, args, pick, allOverloads);
	}

	public void Postfix(string targetType, string method, Type hooks, string patch, Type[]? args = null, Func<MethodBase, bool>? pick = null, bool allOverloads = false)
	{
		Add(null, targetType, method, hooks, patch, PatchKind.Postfix, args, pick, allOverloads);
	}

	public Type? NeedType(string names)
	{
		string why;
		return Track(Bind.Type(names, out why), why);
	}

	public FieldInfo? NeedField(Type? type, string names)
	{
		string why;
		return Track(Bind.Field(type, names, out why), why);
	}

	public FieldInfo? NeedField(string typeNames, string names)
	{
		return NeedField(NeedType(typeNames), names);
	}

	public PropertyInfo? NeedProperty(Type? type, string names)
	{
		string why;
		return Track(Bind.Property(type, names, out why), why);
	}

	public PropertyInfo? NeedProperty(string typeNames, string names)
	{
		return NeedProperty(NeedType(typeNames), names);
	}

	public MethodBase? NeedMethod(Type? type, string names, Type[]? args = null, Func<MethodBase, bool>? pick = null)
	{
		string why;
		return Track(Bind.Method(type, names, args, pick, out why), why);
	}

	public MethodBase? NeedMethod(string typeNames, string names, Type[]? args = null, Func<MethodBase, bool>? pick = null)
	{
		return NeedMethod(NeedType(typeNames), names, args, pick);
	}

	public void Need(string what, Func<bool> check)
	{
		try
		{
			if (!check())
			{
				_missing.Add(what);
			}
		}
		catch (Exception ex)
		{
			_missing.Add(what + ": " + Describe(ex));
		}
	}

	private T? Track<T>(T? found, string? why) where T : class
	{
		if (found == null && why != null)
		{
			_missing.Add(why);
		}
		return found;
	}

	public void Run(Action action)
	{
		if (!On)
		{
			return;
		}
		try
		{
			action();
		}
		catch (Exception ex)
		{
			Trip(ex, immediate: false);
		}
	}

	public T Run<T>(Func<T> action, T fallback)
	{
		if (!On)
		{
			return fallback;
		}
		try
		{
			return action();
		}
		catch (Exception ex)
		{
			Trip(ex, immediate: false);
			return fallback;
		}
	}

	public static void InstallAll(Harmony harmony)
	{
		_harmony = harmony;
		DeclareAndCheck();
		foreach (Feature item in Defined)
		{
			if (item._missing.Count == 0 && item._dependsOn.All((Feature d) => d.On))
			{
				item.Apply();
			}
		}
		foreach (Feature item2 in Defined.Where((Feature f) => !f.On && f.OffReason == null))
		{
			item2.OffReason = ((item2._missing.Count > 0) ? string.Join("; ", item2._missing) : item2.DepReason());
		}
		Log.Write(GameVersion.Describe());
		foreach (Feature item3 in Defined)
		{
			Log.Write(item3.On ? $"Feature \"{item3.Name}\": ON ({item3._applied.Count} hooks)" : ("Feature \"" + item3.Name + "\": OFF - " + item3.OffReason));
		}
		foreach (string item4 in Unattributed)
		{
			Log.Write("WARNING: uses " + item4 + ", which changed in this game build - that code will fail when it runs; rebuild the plugin for this build.");
		}
		List<Feature> list = Defined.Where((Feature f) => !f.On).ToList();
		if (Unattributed.Count > 0)
		{
			RaiseNotice(Log.Short + ": parts of it use game code that changed in this build - rebuild it for this game version. See the plugin log.");
		}
		if (list.Count > 0)
		{
			RaiseNotice($"{Log.Short}: {list.Count} of {Defined.Count} features unavailable on this game build ({string.Join(", ", list.Select((Feature f) => f.Name))}). See the plugin log.");
		}
		else if (GameVersion.IsNewerThanBuilt)
		{
			RaiseNotice(Log.Short + ": running on a newer game build than it was made for - all checks passed.");
		}
	}

	internal static void DeclareAndCheck()
	{
		if (Defined.Count == 0)
		{
			foreach (Type item in from t in typeof(Feature).Assembly.GetTypes()
				where t.GetCustomAttribute<FeatureDeclarationsAttribute>() != null
				select t)
			{
				MethodInfo method = item.GetMethod("Declare", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				if (method == null)
				{
					Log.Write(item.Name + " has [FeatureDeclarations] but no static Declare()");
					continue;
				}
				try
				{
					method.Invoke(null, null);
				}
				catch (TargetInvocationException ex)
				{
					Log.Write($"{item.Name}.Declare() failed: {ex.InnerException}");
				}
			}
		}
		foreach (Feature item2 in Defined)
		{
			try
			{
				item2._declare(item2);
			}
			catch (Exception ex2)
			{
				item2._missing.Add(Describe(ex2));
			}
			foreach (PatchSpec spec in item2._specs)
			{
				spec.Resolve(item2._missing);
			}
		}
		List<References.Broken> list;
		try
		{
			list = References.Check();
		}
		catch (Exception ex3)
		{
			References.Stats = "failed: " + ex3.GetType().Name + ": " + ex3.Message;
			Log.Write("Reference check skipped: " + ex3.Message);
			list = new List<References.Broken>();
		}
		Log.Write("Reference check: " + References.Stats);
		foreach (References.Broken item3 in list)
		{
			List<Feature> source = item3.UsedIn.Select(OwnerOfMethod).ToList();
			foreach (Feature item4 in source.OfType<Feature>().Distinct())
			{
				item4._missing.Add("uses " + item3.Member + ", which changed in this game build (rebuild the plugin for it)");
			}
			if (item3.UsedIn.Count == 0 || source.Any((Feature o) => o == null))
			{
				Unattributed.Add(item3.Member + " (used in " + string.Join(", ", item3.UsedIn.Select((MethodBase m) => m.DeclaringType?.Name + "." + m.Name).Distinct()) + ")");
			}
		}
	}

	private static Feature? OwnerOfMethod(MethodBase m)
	{
		foreach (Feature item in Defined)
		{
			if (item.RegisteredMethods().Any((MethodBase r) => SameMethod(r, m)))
			{
				return item;
			}
		}
		Type type = Outermost(m.DeclaringType);
		List<Feature> list = Defined.Where((Feature f) => f.RegisteredMethods().Any((MethodBase r) => Outermost(r.DeclaringType) == type)).ToList();
		if (list.Count != 1)
		{
			return null;
		}
		return list[0];
	}

	private IEnumerable<MethodBase> RegisteredMethods()
	{
		yield return _declare.Method;
		foreach (PatchSpec spec in _specs)
		{
			if (spec.PatchMethod != null)
			{
				yield return spec.PatchMethod;
			}
		}
	}

	private static bool SameMethod(MethodBase a, MethodBase b)
	{
		if (a.Module == b.Module)
		{
			return a.MetadataToken == b.MetadataToken;
		}
		return false;
	}

	private static Type? Outermost(Type? t)
	{
		while (t?.DeclaringType != null)
		{
			t = t.DeclaringType;
		}
		return t;
	}

	private void Apply()
	{
		if (Offline || _harmony == null)
		{
			return;
		}
		try
		{
			foreach (PatchSpec spec in _specs)
			{
				HarmonyMethod harmonyMethod = new HarmonyMethod(spec.PatchMethod);
				foreach (MethodBase target in spec.Targets)
				{
					_harmony.Patch(target, (spec.Kind == PatchKind.Prefix) ? harmonyMethod : null, (spec.Kind == PatchKind.Postfix) ? harmonyMethod : null);
					_applied.Add((target, spec.PatchMethod));
					AddGuard(target);
				}
				lock (PatchOwners)
				{
					PatchOwners[(spec.PatchMethod.Module, spec.PatchMethod.MetadataToken)] = (this, spec.Kind == PatchKind.Prefix);
				}
			}
			On = true;
		}
		catch (Exception ex)
		{
			OffReason = "patching failed: " + Describe(ex);
			Unpatch();
		}
	}

	private static void AddGuard(MethodBase target)
	{
		lock (Guarded)
		{
			if (!Guarded.Add(target))
			{
				return;
			}
		}
		MethodInfo method = typeof(Feature).GetMethod("Guard", BindingFlags.Static | BindingFlags.NonPublic);
		_harmony.Patch(target, null, null, null, new HarmonyMethod(method));
	}

	private static Exception? Guard(Exception? __exception)
	{
		if (__exception == null)
		{
			return null;
		}
		(Feature, bool)? tuple = OwnerOf(__exception);
		if (!tuple.HasValue)
		{
			return __exception;
		}
		tuple.Value.Item1.Trip(__exception, tuple.Value.Item2);
		return null;
	}

	private static (Feature Owner, bool IsPrefix)? OwnerOf(Exception ex)
	{
		StackFrame[] frames = new StackTrace(ex, fNeedFileInfo: false).GetFrames();
		lock (PatchOwners)
		{
			StackFrame[] array = frames;
			for (int i = 0; i < array.Length; i++)
			{
				MethodBase method = array[i].GetMethod();
				if (method != null && PatchOwners.TryGetValue((method.Module, method.MetadataToken), out (Feature, bool) value))
				{
					return value;
				}
			}
		}
		return null;
	}

	private void Trip(Exception ex, bool immediate)
	{
		int num = Interlocked.Increment(ref _errors);
		if (num == 1)
		{
			Log.Write($"Feature \"{Name}\" error: {ex}");
		}
		if (On && (immediate || num >= 5))
		{
			TurnOff(immediate ? "a hook that runs before the game's code failed" : $"{num} errors");
		}
	}

	private void TurnOff(string why)
	{
		On = false;
		OffReason = why;
		Log.Write($"Feature \"{Name}\" switched OFF: {why}. The rest of the plugin keeps running.");
		RaiseNotice(Log.Short + ": \"" + Name + "\" switched off after an error. See the plugin log.");
		if (ManualSingleton<VRageCore>.HasValue)
		{
			Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(Unpatch);
		}
	}

	private void Unpatch()
	{
		if (_harmony == null)
		{
			return;
		}
		foreach (var (methodBase, patch) in _applied)
		{
			try
			{
				_harmony.Unpatch(methodBase, patch);
			}
			catch (Exception ex)
			{
				Log.Write("Unpatch " + methodBase.Name + " failed: " + ex.Message);
			}
		}
		_applied.Clear();
	}

	private static void RaiseNotice(string message)
	{
		Log.Write("NOTICE: " + message);
		try
		{
			Notice?.Invoke(message);
		}
		catch (Exception ex)
		{
			Log.Write("Notice handler failed: " + ex.Message);
		}
	}

	private bool DepsOn()
	{
		return _dependsOn.All((Feature d) => d._missing.Count == 0 && d.DepsOn());
	}

	private string DepReason()
	{
		return "needs " + string.Join(", ", from d in _dependsOn
			where !d.On
			select "\"" + d.Name + "\"");
	}

	private string OfflineDepReason()
	{
		return "needs " + string.Join(", ", from d in _dependsOn
			where d._missing.Count > 0 || !d.DepsOn()
			select "\"" + d.Name + "\"");
	}

	internal string Report()
	{
		if (_missing.Count != 0 || !DepsOn())
		{
			if (_missing.Count <= 0)
			{
				return OfflineDepReason();
			}
			return string.Join("; ", _missing);
		}
		return "OK";
	}

	internal static string Describe(Exception ex)
	{
		Exception ex2;
		if (ex is TargetInvocationException)
		{
			Exception innerException = ex.InnerException;
			if (innerException != null)
			{
				ex2 = innerException;
				goto IL_0016;
			}
		}
		ex2 = ex;
		goto IL_0016;
		IL_0016:
		ex = ex2;
		if (!(ex is TypeLoadException ex3))
		{
			if (!(ex is MissingMemberException ex4))
			{
				if (ex is FileNotFoundException ex5)
				{
					return "game assembly missing (" + ex5.FileName + ")";
				}
				return ex.GetType().Name + ": " + ex.Message;
			}
			return "game member missing (" + ex4.Message + ")";
		}
		return "game type " + ex3.TypeName + " is gone";
	}

	private void Add(Type? target, string? targetTypeName, string method, Type hooks, string patch, PatchKind kind, Type[]? args, Func<MethodBase, bool>? pick, bool allOverloads)
	{
		_specs.Add(new PatchSpec(target, targetTypeName, method, hooks, patch, kind, args, pick, allOverloads));
	}
}
